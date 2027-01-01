using CommunityToolkit.Maui.Extensions;
using CommunityToolkit.Maui.Views;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using FlagsRally.Exceptions;
using FlagsRally.Helpers;
using FlagsRally.Messages;
using FlagsRally.Models;
using FlagsRally.Models.CustomBoard;
using FlagsRally.Repository;
using FlagsRally.Resources;
using FlagsRally.Services;
using FlagsRally.Views;
using Maui.GoogleMaps;
using Maui.RevenueCat.InAppBilling.Services;
using System.Collections.ObjectModel;
using System.Globalization;
using Map = Maui.GoogleMaps.Map;

namespace FlagsRally.ViewModels;

public partial class LocationPageViewModel : BaseViewModel, IVisitFilterable
{
    private const double DEFAULT_LATITUDE = 46.22667333333333;
    private const double DEFAULT_LONGITUDE = 6.140291666666666;
    private const double DEFAULT_ZOOM_LEVEL = 14d;
    private const double CLOSE_ZOOM_LEVEL = 18d;
    private const int MAP_UPDATE_DELAY_MS = 100;
    private readonly IArrivalLocationDataRepository _arrivalLocationRepository;
    private readonly IPendingArrivalRepository _pendingArrivalRepository;
    private readonly StampImageLoader _stampImageLoader;
    private readonly StampViewer _stampViewer;

    /// <summary>A check-in is downloading its stamp; the busy indicator says so.</summary>
    [ObservableProperty]
    private bool _isLoadingStamp;
    private readonly ICustomBoardRepository _customBoardRepository;
    private readonly ICustomLocationDataRepository _customLocationDataRepository;
    private readonly CustomGeolocation _customGeolocation;
    private bool _isCheckingLocation;
    private IRevenueCatBilling _revenueCat;
    private SettingsPreferences _settingsPreferences;
    private Map? _arrivalMap;
    private CustomBoardService _customBoardService;
    private ArrivalLocationService _arrivalLocationService;
    private readonly MapFocusRequest _mapFocusRequest;
    private readonly RegionalFlagsService _regionalFlagsService;
    private readonly SharedPlaceResolver _sharedPlaceResolver;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectsCustomLocationPin))]
    [NotifyPropertyChangedFor(nameof(HasPinDetails))]
    [NotifyPropertyChangedFor(nameof(HasNoPinDetails))]
    [NotifyPropertyChangedFor(nameof(SelectedPinTitle))]
    [NotifyPropertyChangedFor(nameof(SelectedPinSubtitle))]
    [NotifyPropertyChangedFor(nameof(CanCheckIn))]
    [NotifyPropertyChangedFor(nameof(CanRemoveSelectedPin))]
    [NotifyPropertyChangedFor(nameof(RemoveSelectedPinText))]
    [NotifyPropertyChangedFor(nameof(CanViewStamp))]
    [NotifyPropertyChangedFor(nameof(CanViewDetails))]
    [NotifyPropertyChangedFor(nameof(CanStampHere))]
    [NotifyPropertyChangedFor(nameof(CanLookUpPending))]
    [NotifyPropertyChangedFor(nameof(ShowsCheckInSpotGuide))]
    [NotifyPropertyChangedFor(nameof(ShowsGetLocationButton))]
    [NotifyPropertyChangedFor(nameof(ShowsMapActions))]
    Pin? _selectedPin;


    // The check-in spot: dropped with a long press (or at your location by Get Location) and
    // dragged to where you want to record, as long as it stays within CheckInRange of you.
    SelectedLocationPin? _tappedPointPin;
    bool _isDraggingPin;

    // Where you were when the spot was placed, and the circle showing the range around it.
    Location? _checkInOrigin;
    Circle? _checkInRangeCircle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsCheckInSpotGuide))]
    [NotifyPropertyChangedFor(nameof(ShowsGetLocationButton))]
    [NotifyPropertyChangedFor(nameof(ShowsMapActions))]
    bool _hasCheckInSpot;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CheckInSpotIsInRange))]
    [NotifyPropertyChangedFor(nameof(CheckInSpotIsOutOfRange))]
    [NotifyPropertyChangedFor(nameof(CheckInSpotDistanceText))]
    double? _checkInSpotDistanceKm;

    public bool ShowsCheckInSpotGuide => HasCheckInSpot && HasNoPinDetails;
    public bool ShowsGetLocationButton => !HasCheckInSpot && HasNoPinDetails;

    // Directions and open-in-Maps float over the map, like Google's own toolbar, while a card shows a place.
    public bool ShowsMapActions => HasPinDetails || ShowsCheckInSpotGuide;

    public string CheckInSpotHint => string.Format(AppResources.CheckInSpotHint, CheckInRange.LimitText);
    public bool CheckInSpotIsInRange => CheckInSpotDistanceKm is double d && CheckInRange.IsWithin(d);
    public bool CheckInSpotIsOutOfRange => CheckInSpotDistanceKm is double d && !CheckInRange.IsWithin(d);
    public string CheckInSpotDistanceText => CheckInSpotDistanceKm switch
    {
        double d when CheckInRange.IsWithin(d) => string.Format(AppResources.CheckInSpotInRange, CheckInRange.FormatDistance(d)),
        double d => string.Format(AppResources.CheckInSpotOutOfRange, CheckInRange.FormatDistance(d)),
        _ => string.Empty,
    };
    public string CheckInSpotIcon => $"{PinIcons.FileName(PinKind.CheckInSpot, PinIcons.Style)}.png";

    [RelayCommand]
    void CancelCheckInSpot() => RemoveCheckInSpot();

    // A long press on the map puts a stamp spot; until someone has done it once, the map says so.
    [ObservableProperty]
    bool _showsLongPressHint;

    [RelayCommand]
    void DismissLongPressHint()
    {
        ShowsLongPressHint = false;
        _settingsPreferences.SetHasSeenLongPressHint();
    }

    private void PlaceCheckInSpot(Position position, Location? here)
    {
        RemoveCheckInSpot();
        _tappedPointPin = new SelectedLocationPin(position);
        ArrivalMap?.Pins.Add(_tappedPointPin);
        HasCheckInSpot = true;
        _ = ShowCheckInRangeAsync(here);
    }

    private void RemoveCheckInSpot()
    {
        if (_tappedPointPin is not null)
        {
            RemovePinFromMap(_tappedPointPin);
            _tappedPointPin = null;
        }
        if (_checkInRangeCircle is not null)
        {
            ArrivalMap?.Circles.Remove(_checkInRangeCircle);
            _checkInRangeCircle = null;
        }
        _checkInOrigin = null;
        HasCheckInSpot = false;
        CheckInSpotDistanceKm = null;
    }

    // Circles the area around you where the spot can be put. Without a known location there is
    // no circle yet; Get Location then fixes the location and draws it.
    private async Task ShowCheckInRangeAsync(Location? here)
    {
        try
        {
            here ??= await Geolocation.Default.GetLastKnownLocationAsync();
        }
        catch (Exception)
        {
            // The hint still explains the range; the circle appears once Get Location finds you.
        }
        if (here is null || _tappedPointPin is null || ArrivalMap is null) return;

        _checkInOrigin = here;
        if (_checkInRangeCircle is not null)
        {
            ArrivalMap.Circles.Remove(_checkInRangeCircle);
        }
        _checkInRangeCircle = new Circle
        {
            Center = here.ToPosition(),
            Radius = Distance.FromKilometers(CheckInRange.LimitKm),
            StrokeColor = AppColors.Get("Navy", "#182A52"),
            StrokeWidth = 2f,
            FillColor = AppColors.Get("Navy", "#182A52").WithAlpha(0x33 / 255f),
        };
        ArrivalMap.Circles.Add(_checkInRangeCircle);
        UpdateCheckInSpotDistance();
    }

    private static Task ShowCheckInSpotTooFarAsync(double distanceKm)
    {
        var message = string.Format(AppResources.CheckInSpotTooFar, CheckInRange.FormatDistance(distanceKm), CheckInRange.LimitText);
        return ShowErrorAsync(message);
    }

    private void UpdateCheckInSpotDistance()
    {
        if (_tappedPointPin is null || _checkInOrigin is null) return;

        CheckInSpotDistanceKm = CheckInRange.DistanceKm(_tappedPointPin.Position, _checkInOrigin);
    }

    public bool SelectsCustomLocationPin => (SelectedPin?.Tag as MapPinTag)?.IsCustomLocation ?? false;

    // The details panel is shown for saved pins (arrival locations and custom board locations),
    // not for the temporary pin dropped by a long press.
    public bool HasPinDetails => SelectedPin is CustomLocationPin or ArrivalLocationPin or PendingArrivalPin or SharedPlacePin;
    public bool HasNoPinDetails => !HasPinDetails;

    public string SelectedPinTitle => SelectedPin?.Label ?? string.Empty;

    public string SelectedPinSubtitle => SelectedPin switch
    {
        CustomLocationPin pin => $"{((MapPinTag)pin.Tag).BoardName} · {(pin.IsVisited ? pin.Address : AppResources.NotVisited)}",
        ArrivalLocationPin pin => $"{AppResources.ArrivalLocation} · {pin.Address}",
        PendingArrivalPin pin => $"{pin.Address} · {AppResources.PendingStampDetail}",
        SharedPlacePin pin => pin.HasName ? $"{pin.Caption} · {pin.Address}" : pin.Address,
        _ => string.Empty,
    };

    // Only a place not checked in yet: checking in again would replace the date of the first visit.
    public bool CanCheckIn => SelectedPin is CustomLocationPin { IsVisited: false };

    // A shared or searched place can be stamped like a check-in spot, when you are within its range.
    public bool CanStampHere => SelectedPin is SharedPlacePin;

    // An arrival's country, region, locality and coordinates, as in the passport.
    public bool CanViewDetails => SelectedPin is ArrivalLocationPin;

    [RelayCommand]
    async Task ViewDetailsAsync()
    {
        if (SelectedPin is not ArrivalLocationPin pin) return;

        var arrival = await _arrivalLocationRepository.GetArrivalLocationAsync(pin.Id);
        if (arrival is null)
        {
            await ShowErrorAsync(AppResources.PleaseTryAgain);
            return;
        }

        var viewModel = new ArrivalInfoPopupViewModel(arrival, offersMap: false);
        await Shell.Current.CurrentPage.ShowPopupAsync(new ArrivalInfoPopupView(viewModel));
        if (viewModel.Choice == ArrivalInfoChoice.Delete)
        {
            await DeleteOrResetPinAsync(pin);
        }
    }

    public bool CanRemoveSelectedPin => SelectedPin is ArrivalLocationPin or PendingArrivalPin or SharedPlacePin or CustomLocationPin { IsVisited: true };

    // A pending stamp can be looked up straight away, besides when the map opens or the connection returns.
    public bool CanLookUpPending => SelectedPin is PendingArrivalPin;

    [RelayCommand]
    Task LookUpPendingAsync() => SelectedPin is PendingArrivalPin pin ? LookUpPendingArrivalsAsync(asked: true, pin.Id) : Task.CompletedTask;

    // Arrivals and checked-in places have a stamp, which can be looked at again from the pin.
    public bool CanViewStamp => SelectedPin is ArrivalLocationPin or CustomLocationPin { IsVisited: true };

    [RelayCommand]
    async Task ViewStampAsync()
    {
        switch (SelectedPin)
        {
            case ArrivalLocationPin pin:
                await ShowArrivalStampPopup(pin.Id);
                break;
            case CustomLocationPin { IsVisited: true } pin:
                await ViewCustomLocationStampAsync(pin.CustomLocationKey);
                break;
        }
    }

    public string RemoveSelectedPinText => SelectedPin switch
    {
        ArrivalLocationPin or PendingArrivalPin => AppResources.Delete,
        SharedPlacePin => AppResources.RemoveMarker,
        _ => AppResources.ResetCheckIn,
    };

    [RelayCommand]
    async Task RemoveSelectedPinAsync()
    {
        if (SelectedPin is not null)
        {
            await DeleteOrResetPinAsync(SelectedPin);
        }
    }

    // Driving directions to the selected pin (or the check-in spot) in the device's maps app.
    [RelayCommand]
    Task OpenDirectionsAsync() => OpenInMapsAppAsync(NavigationMode.Driving);

    // The selected pin (or the check-in spot) shown in the device's maps app.
    [RelayCommand]
    Task OpenInMapsAsync() => OpenInMapsAppAsync(NavigationMode.None);

    private async Task OpenInMapsAppAsync(NavigationMode mode)
    {
        var pin = SelectedPin ?? _tappedPointPin;
        if (pin is null) return;

        try
        {
            var options = new MapLaunchOptions { Name = pin.Label, NavigationMode = mode };
            await Microsoft.Maui.ApplicationModel.Map.Default.OpenAsync(pin.Position.Latitude, pin.Position.Longitude, options);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(ex.Message);
        }
    }

    [RelayCommand]
    void ClosePinDetails()
    {
        if (ArrivalMap is not null)
        {
            ArrivalMap.SelectedPin = null;
        }
    }

    // App pins compare by reference (AppPin), so Remove takes out this pin and no other.
    private void RemovePinFromMap(AppPin pin)
    {
        if (ArrivalMap?.Pins.Remove(pin) == true)
        {
            FanOutOverlappingPins();
        }
    }

    // Pins at (nearly) the same spot hide each other even zoomed all the way in; tilt them apart.
    private void FanOutOverlappingPins()
    {
        if (ArrivalMap is null) return;
        PinFanHelper.Apply(ArrivalMap.Pins);
    }

    public Map? ArrivalMap
    {
        get => _arrivalMap;
        set
        {
            SetProperty(ref _arrivalMap, value);
            // The blue dot is turned on once the location may be used (ShowMyLocationLayerIfAllowedAsync):
            // turning it on without the permission makes Google Maps throw and the app close.
            _arrivalMap!.MyLocationEnabled = false;
            // The page draws its own my-location button in the app's style, with the other map buttons.
            _arrivalMap.UiSettings.MyLocationButtonEnabled = false;
            _arrivalMap.UiSettings.CompassEnabled = true;
            _arrivalMap.UiSettings.ScrollGesturesEnabled = true;
            // Google's directions / open-in-Maps buttons would also be hidden under the panels; the
            // pin details and check-in spot cards carry the same two actions instead.
            _arrivalMap.UiSettings.MapToolbarEnabled = false;
            // The built-in zoom buttons would be hidden by the panels that float over the map; the page
            // has its own, which move up above whichever panel is showing.
            _arrivalMap.UiSettings.ZoomControlsEnabled = false;
            _arrivalMap.InfoWindowLongClicked += async (sender, e) => await DeleteOrResetPinAsync(e.Pin);
            _arrivalMap.MapClicked += (sender, e) => ClearTappedPointPin(sender, e);
            _arrivalMap.MapLongClicked += (sender, e) => ShowPinOnTappedPoint(sender, e);
            _arrivalMap.PinDragStart += (sender, e) => _isDraggingPin = true;
            _arrivalMap.PinDragEnd += (sender, e) => _arrivalMap_PinDragEnd(sender, e);
            _arrivalMap.PinClicked += OnPinClicked;

            _ = Init();
        }
    }

    private void _arrivalMap_PinDragEnd(object? sender, PinDragEventArgs e)
    {
        _isDraggingPin = false;
        var position = e.Pin.Position;

        var selectedLocationPin = e.Pin as SelectedLocationPin;
        selectedLocationPin?.UpdateLocation(position);
        UpdateCheckInSpotDistance();

        if (ArrivalMap is not null)
        {
            ArrivalMap.SelectedPin = null;
            ArrivalMap.SelectedPin = e.Pin;
        }
    }

    // Only the top marker of pins at the same coordinates can be tapped, so let the user choose among them.
    private void OnPinClicked(object? sender, PinClickedEventArgs e)
    {
        if (ArrivalMap is null) return;

        var overlappingPins = PinOverlapHelper.FindOverlapping(e.Pin, ArrivalMap.Pins);
        if (overlappingPins.Count < 2) return;

        e.Handled = true;
        MainThread.BeginInvokeOnMainThread(async () => await ChooseOverlappingPinAsync(overlappingPins));
    }

    private async Task ChooseOverlappingPinAsync(IReadOnlyList<Pin> overlappingPins)
    {
        var labels = PinOverlapHelper.GetChoiceLabels(overlappingPins);
        var picked = await AppDialogs.PickOneAsync(AppResources.ChooseLocation, [.. labels]);
        if (picked is not int index || ArrivalMap is null) return;

        ArrivalMap.SelectedPin = overlappingPins[index];
    }

    private void ShowPinOnTappedPoint(object? sender, MapLongClickedEventArgs e)
    {
        // On iOS the long press that starts dragging a pin is also reported as a map long press.
        // Replacing the spot then would take the pin being dragged off the map.
        if (_isDraggingPin) return;

        if (ShowsLongPressHint) DismissLongPressHint();
        PlaceCheckInSpot(e.Point, here: null);
        if (ArrivalMap is not null)
        {
            ArrivalMap.SelectedPin = _tappedPointPin;
        }
    }

    private void ClearTappedPointPin(object? sender, MapClickedEventArgs e)
    {
        if (_sharedPlacePin is { IsTapped: true }) RemoveSharedPlacePin();
        if (_tappedPointPin is null) return;

        RemoveCheckInSpot();
    }

    private async Task DeleteOrResetPinAsync(Pin pin)
    {
        // Only a mark, nothing saved: gone without asking
        if (pin is SharedPlacePin)
        {
            RemoveSharedPlacePin();
            return;
        }

        if (pin is ArrivalLocationPin arrivalLocationPin)
        {
            var deletes = await ConfirmAsync(AppResources.Confirmation, $"{AppResources.ConfirmDelete}\n\n");
            if (!deletes) return;

            //update database
            var affectedRow = await _arrivalLocationRepository.DeleteAsync(arrivalLocationPin.Id);
            var deleteIsFailed = affectedRow != 1;

            if (deleteIsFailed)
            {
                await ShowErrorAsync($"{AppResources.PleaseTryAgain}\n\n");
                return;
            }

            //update pin on map
            if (ArrivalMap is not null && ReferenceEquals(ArrivalMap.SelectedPin, pin))
            {
                ArrivalMap.SelectedPin = null;
            }
            RemovePinFromMap(arrivalLocationPin);
        }
        else if (pin is PendingArrivalPin pendingArrivalPin)
        {
            var deletes = await ConfirmAsync(AppResources.Confirmation, $"{AppResources.ConfirmDelete}\n\n");
            if (!deletes) return;

            if (await _pendingArrivalRepository.DeleteAsync(pendingArrivalPin.Id) != 1)
            {
                await ShowErrorAsync($"{AppResources.PleaseTryAgain}\n\n");
                return;
            }
            RemovePendingPin(pendingArrivalPin);
        }
        else if (pin is CustomLocationPin customLocationPin)
        {
            if (!customLocationPin.IsVisited) return;

            var clears = await ConfirmAsync(AppResources.Confirmation, $"{AppResources.ConfirmReset}\n\n");
            if (!clears) return;

            //update database
            var affectedRow = await _customLocationDataRepository.UpdateCustomLocation(customLocationPin.CustomLocationKey, null);
            var clearIsFailed = affectedRow != 1;

            if (clearIsFailed)
            {
                await ShowErrorAsync($"{AppResources.PleaseTryAgain}\n\n");
                return;
            }

            //update pin on map
            customLocationPin.UpdateVisitStatus(null);
            RefreshVisitCounts();

            if (ArrivalMap is null) return;
            ArrivalMap.SelectedPin = null;
            ArrivalMap.SelectedPin = customLocationPin;
        }
    }

    private static double GetCloseDistanceThresholdKMFrom(double zoomLevel)
    {
        return -99.999 / 20 * (zoomLevel - 2) + 100;
    }

    [RelayCommand]
    private Task ShowMyLocationAsync() => LocateAsync(async () =>
    {
        var userLocation = await _userLocationFinder.FindAsync() ?? throw new Exception(AppResources.UnableToGetLocation);
        await ShowMyLocationLayerIfAllowedAsync();
        var currentCameraLocation = GetCurrentCameraLocation();
        var distance = userLocation.CalculateDistance(currentCameraLocation, DistanceUnits.Kilometers);

        var currentZoomLevel = ArrivalMap?.CameraPosition.Zoom ?? DEFAULT_ZOOM_LEVEL;
        var closeDistanceThresholdKM = GetCloseDistanceThresholdKMFrom(currentZoomLevel);
        var targetZoomLevel = distance > closeDistanceThresholdKM ? currentZoomLevel : Math.Max(currentZoomLevel, CLOSE_ZOOM_LEVEL);

        await AnimateCameraToAsync(userLocation, targetZoomLevel);
    });

    // After a short delay, so the map has caught up with what changed before.
    private async Task AnimateCameraToAsync(Location location, double zoom)
    {
        await Task.Delay(MAP_UPDATE_DELAY_MS);
        await MoveCameraSafelyAsync(CameraUpdateFactory.NewPositionZoom(location.ToPosition(), zoom), animate: true);
    }


    // The map's camera tasks sometimes never complete (e.g. while the map is still being laid out),
    // which would leave IsBusy set and block Get Location. Wait a short time at most.
    // While the ring controller is held: the camera it has asked for so far, and whether that is still to be sent.
    // Moves are sent one at a time; a thumb faster than the map keeps up with skips to the newest camera.
    Position _padTarget;
    double _padZoom;
    double _padBearing;
    double _padTilt;
    bool _padRequested;
    bool _padMoving;
    static readonly TimeSpan PadMoveTimeout = TimeSpan.FromMilliseconds(150);

    /// <summary>The zoom the map starts at, where the ring controller's scale is ×1.</summary>
    public static double HomeZoom => DEFAULT_ZOOM_LEVEL;

    // Where the map was first centred: the ring controller's double tap goes back here.
    Position _homePosition = new(DEFAULT_LATITUDE, DEFAULT_LONGITUDE);

    private Task MoveToHomeAsync(Position position)
    {
        _homePosition = position;
        return MoveCameraSafelyAsync(CameraUpdateFactory.NewPositionZoom(position, DEFAULT_ZOOM_LEVEL), animate: false);
    }

    /// <summary>Whether the ring controller, opening now, shows how its ring zooms (the first few times).</summary>
    public bool TakeRingDemo() => _settingsPreferences.TakeMapRingDemo();

    /// <summary>The ring has zoomed the map: its use no longer needs showing.</summary>
    public void NoteRingZoomed() => _settingsPreferences.SetHasZoomedWithMapRing();

    /// <summary>Back to where the map started and its starting zoom, facing north.</summary>
    public Task ResetCameraAsync() =>
        MoveCameraSafelyAsync(CameraUpdateFactory.NewCameraPosition(new CameraPosition(_homePosition, DEFAULT_ZOOM_LEVEL, 0, 0)), animate: true);

    public void BeginPadMove()
    {
        NoteMapUsed();
        if (ArrivalMap is null) return;
        var camera = ArrivalMap.CameraPosition;
        _padTarget = camera.Target;
        _padZoom = camera.Zoom;
        _padBearing = camera.Bearing;
        _padTilt = camera.Tilt;
    }

    /// <summary>The map's view moves (<paramref name="panX"/>, <paramref name="panY"/>) on screen and zooms by <paramref name="zoomChange"/> levels.</summary>
    public void PadMove(double panX, double panY, double zoomChange)
    {
        if (ArrivalMap is null) return;
        _padZoom = MapZoom.Clamp(_padZoom + zoomChange);
        var (latitude, longitude) = MapRing.MoveTarget(_padTarget.Latitude, _padTarget.Longitude, _padZoom, _padBearing, panX, panY);
        _padTarget = new Position(latitude, longitude);
        _padRequested = true;
        if (!_padMoving) _ = SendPadMovesAsync();
    }

    private async Task SendPadMovesAsync()
    {
        _padMoving = true;
        try
        {
            while (_padRequested && ArrivalMap is not null)
            {
                _padRequested = false;
                try
                {
                    var camera = new CameraPosition(_padTarget, _padZoom, _padBearing, _padTilt);
                    await ArrivalMap.MoveCamera(CameraUpdateFactory.NewCameraPosition(camera)).WaitAsync(PadMoveTimeout);
                }
                catch (TimeoutException)
                {
                    // The camera task sometimes never completes; the next move goes ahead anyway.
                }
            }
        }
        finally
        {
            _padMoving = false;
        }
    }

    private Task MoveCameraSafelyAsync(CameraUpdate update, bool animate) =>
        ArrivalMap?.MoveCameraSafelyAsync(update, animate) ?? Task.CompletedTask;

    private async Task MoveAndZoomToAsync(Location location)
    {
        var currentZoom = ArrivalMap?.CameraPosition.Zoom ?? DEFAULT_ZOOM_LEVEL;
        await AnimateCameraToAsync(location, Math.Max(currentZoom, CLOSE_ZOOM_LEVEL));
    }

    private Location GetCurrentCameraLocation()
    {
        var cameraTarget = ArrivalMap?.CameraPosition.Target;
        return new Location(
            cameraTarget?.Latitude ?? DEFAULT_LATITUDE,
            cameraTarget?.Longitude ?? DEFAULT_LONGITUDE
        );
    }

    private async Task<Location> GetCurrentLocation()
    {
        GeolocationRequest request = new(GeolocationAccuracy.Best, TimeSpan.FromSeconds(10));
#if IOS
            request.RequestFullAccuracy = true;
#endif

        var location = await Geolocation.Default.GetLocationAsync(request);
        // Asking for the location may have just been allowed.
        await ShowMyLocationLayerIfAllowedAsync();
        if (location is null)
            throw new Exception($"{AppResources.UnableToGetLocation}");

        if (location.IsFromMockProvider && !AllowsSimulatedLocation)
        {
            throw new FakeLocationException($"{AppResources.FakeLocationDetected}");
        }

        return location;
    }

    // A simulator's location is always a simulated one, so a debug build running on one accepts it;
    // otherwise stamping and check-ins could never be tried there. Release builds never do.
#if DEBUG
    private static bool AllowsSimulatedLocation => DeviceInfo.Current.DeviceType == DeviceType.Virtual;
#else
    private const bool AllowsSimulatedLocation = false;
#endif

    public LocationPageViewModel(IArrivalLocationDataRepository arrivalLocationRepository, IPendingArrivalRepository pendingArrivalRepository, CustomGeolocation customGeolocation, IRevenueCatBilling revenueCat, SettingsPreferences settingsPreferences, CustomBoardService customBoardService, ICustomBoardRepository customBoardRepository, ICustomLocationDataRepository customLocationDataRepository, ArrivalLocationService arrivalLocationService, MapFocusRequest mapFocusRequest, RegionalFlagsService regionalFlagsService, SharedPlaceResolver sharedPlaceResolver, StampImageLoader stampImageLoader, StampViewer stampViewer, IPlaceFinder placeFinder, UserLocationFinder userLocationFinder)
    {
        _userLocationFinder = userLocationFinder;
        _placeFinder = placeFinder;
        _stampViewer = stampViewer;
        _arrivalLocationRepository = arrivalLocationRepository;
        _pendingArrivalRepository = pendingArrivalRepository;
        _stampImageLoader = stampImageLoader;
        _customBoardRepository = customBoardRepository;
        _customLocationDataRepository = customLocationDataRepository;
        _customGeolocation = customGeolocation;
        _revenueCat = revenueCat;
        _settingsPreferences = settingsPreferences;
        _searchesMap = settingsPreferences.GetSearchesMap();
        _showsLongPressHint = !settingsPreferences.GetHasSeenLongPressHint();
        _customBoardService = customBoardService;
        _arrivalLocationService = arrivalLocationService;
        _mapFocusRequest = mapFocusRequest;
        _regionalFlagsService = regionalFlagsService;
        _sharedPlaceResolver = sharedPlaceResolver;
        PinIcons.Style = settingsPreferences.GetPinStyle();

        WeakReferenceMessenger.Default.Register<CustomBoardsChangedMessage>(this, (recipient, message) =>
            MainThread.BeginInvokeOnMainThread(async () => await ((LocationPageViewModel)recipient).OnCustomBoardsChanged(message)));
        WeakReferenceMessenger.Default.Register<PinStyleChangedMessage>(this, (recipient, message) =>
            MainThread.BeginInvokeOnMainThread(((LocationPageViewModel)recipient).RedrawPins));
        // A place shared while the map is already on screen (otherwise it is shown when the map appears)
        WeakReferenceMessenger.Default.Register<SharedPlaceReceivedMessage>(this, (recipient, message) =>
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                if (Shell.Current?.CurrentPage is LocationPage) await ((LocationPageViewModel)recipient).ShowRequestedLocationAsync();
            }));

        // Back online: look up the stamps kept as pending, if the map is what is on screen
        Connectivity.Current.ConnectivityChanged += (_, e) =>
        {
            if (e.NetworkAccess == NetworkAccess.Internet)
                MainThread.BeginInvokeOnMainThread(async () => await LookUpPendingArrivalsAsync(asked: false));
        };
    }

    // Gives every pin already on the map the icon of the newly chosen style.
    private void RedrawPins()
    {
        if (ArrivalMap is null) return;

        foreach (var pin in ArrivalMap.Pins)
        {
            if (PinIcons.ForPin(pin) is BitmapDescriptor icon)
            {
                pin.Icon = icon;
            }
        }
        OnPropertyChanged(nameof(CheckInSpotIcon));
    }

    bool _pinsLoaded;

    /// <summary>
    /// Selects the location another page asked to show (see <see cref="MapFocusRequest"/>).
    /// Called when the page appears and again once the pins have loaded.
    /// </summary>
    public async Task ShowRequestedLocationAsync()
    {
        if (!_pinsLoaded || ArrivalMap is null) return;

        await ShowMyLocationLayerIfAllowedAsync();

        var key = _mapFocusRequest.Take();
        var arrivalId = _mapFocusRequest.TakeArrival();
        if (_mapFocusRequest.TakeSharedPlace() is string sharedText)
        {
            _hasCenteredOnUser = true;
            await ShowSharedPlaceAsync(sharedText);
        }
        else if (key is not null)
        {
            await ShowCustomLocationAsync(key);
        }
        else if (arrivalId is int id)
        {
            _hasCenteredOnUser = true;
            await ShowArrivalLocationAsync(id);
        }
        else if (!_hasCenteredOnUser && await IsLocationAllowedAsync())
        {
            // Allowed since the map was made (on the how-to pages): show where the user is.
            await CenterOnUserAsync();
        }
    }

    // Starts the map where the user is: straight away if the device knows it, otherwise once it is found.
    private async Task CenterOnUserAsync()
    {
        _hasCenteredOnUser = true;
        Location? lastKnown = null;
        try
        {
            lastKnown = await _userLocationFinder.GetLastKnownAsync();
        }
        catch (Exception ex)
        {
            LogNotCentered(ex);
        }
        await MoveToHomeAsync(lastKnown?.ToPosition() ?? _homePosition);
        if (lastKnown is null) _ = CenterOnUserOnceFoundAsync();
    }

    // Finding it takes some seconds: by then the map may be in use, and is left alone.
    private async Task CenterOnUserOnceFoundAsync()
    {
        try
        {
            if (await _userLocationFinder.FindAsync() is not Location location) return;

            _homePosition = location.ToPosition();
            if (!_isMapUsed && SelectedPin is null && !HasSearchText) await MoveToHomeAsync(_homePosition);
        }
        catch (Exception ex)
        {
            LogNotCentered(ex);
        }
    }

    // Whether the user has moved the map or asked for something on it since the app started.
    bool _isMapUsed;

    /// <summary>The user has moved the map: it no longer moves to them by itself.</summary>
    public void NoteMapUsed() => _isMapUsed = true;

    // Nobody asked for the map to be centred, so no message: the my-location button says what is wrong.
    [System.Diagnostics.Conditional("DEBUG")]
    private static void LogNotCentered(Exception ex) => Console.WriteLine($"The map is not centred on the user: {ex.Message}");

    // Whether the map has been moved to the user's location yet.
    bool _hasCenteredOnUser;

    private static async Task<bool> IsLocationAllowedAsync() =>
        await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>() == PermissionStatus.Granted;

    private async Task ShowMyLocationLayerIfAllowedAsync()
    {
        if (ArrivalMap is not null && !ArrivalMap.MyLocationEnabled && await IsLocationAllowedAsync())
        {
            ArrivalMap.MyLocationEnabled = true;
        }
    }

    readonly UserLocationFinder _userLocationFinder;
    SharedPlacePin? _sharedPlacePin;

    /// <summary>
    /// Marks a place shared from another map app and moves the map there, to see the stamp trail places
    /// and arrivals around it. Nothing is saved; the mark replaces the one before.
    /// </summary>
    private async Task ShowSharedPlaceAsync(string sharedText)
    {
        if (ArrivalMap is null) return;

        SharedPlace? place;
        try
        {
            IsBusy = true;
            place = await _sharedPlaceResolver.ResolveAsync(sharedText);
        }
        catch (Exception ex)
        {
            IsBusy = false;
            var message = ConnectionFailure.IsConnectionProblem(ex) ? AppResources.SharedPlaceNoConnection : AppResources.SharedPlaceNotFound;
            await ShowErrorAsync(message);
            return;
        }
        finally
        {
            IsBusy = false;
        }

        if (place is null)
        {
            await ShowErrorAsync(AppResources.SharedPlaceNotFound);
            return;
        }

        await MarkPlaceAsync(place, AppResources.SharedPlace);
    }

    // The one mark for a place that is not the app's own, shared, searched or tapped; replaces the one before.
    private async Task MarkPlaceAsync(SharedPlace place, string caption)
    {
        if (ArrivalMap is null) return;

        RemoveSharedPlacePin();
        _sharedPlacePin = new SharedPlacePin(place, caption);
        ArrivalMap.Pins.Add(_sharedPlacePin);
        await MoveCameraSafelyAsync(CameraUpdateFactory.NewPositionZoom(_sharedPlacePin.Position, DEFAULT_ZOOM_LEVEL), animate: true);
        ArrivalMap.SelectedPin = _sharedPlacePin;
    }

    /// <summary>
    /// A place drawn on the map itself (a shop, a station) was tapped: marks it like a searched one. The
    /// map stays where it is, as the place is already in view.
    /// </summary>
    public void SelectTappedPlace(string? name, double latitude, double longitude)
    {
        if (ArrivalMap is null) return;

        NoteMapUsed();
        RemoveCheckInSpot();
        RemoveSharedPlacePin();
        var place = new SharedPlace(new Location(latitude, longitude), PlaceSearch.FirstLineOf(name));
        _sharedPlacePin = new SharedPlacePin(place, AppResources.PlaceOnMap) { IsTapped = true };
        ArrivalMap.Pins.Add(_sharedPlacePin);
        ArrivalMap.SelectedPin = _sharedPlacePin;
    }

    private void RemoveSharedPlacePin()
    {
        if (_sharedPlacePin is null || ArrivalMap is null) return;
        if (ReferenceEquals(ArrivalMap.SelectedPin, _sharedPlacePin))
        {
            ArrivalMap.SelectedPin = null;
        }
        RemovePinFromMap(_sharedPlacePin);
        _sharedPlacePin = null;
    }

    // A passport stamp asked to be shown: select its arrival pin, showing the arrivals again if they are filtered out.
    private async Task ShowArrivalLocationAsync(int arrivalLocationId)
    {
        if (ArrivalMap is null) return;

        var pin = ArrivalMap.Pins.OfType<ArrivalLocationPin>().FirstOrDefault(p => (p.Tag as MapPinTag)?.ArrivalLocationId == arrivalLocationId);
        if (pin is null) return;

        if (!pin.IsVisible && pin.Tag is MapPinTag tag)
        {
            SetHiddenPinKeys(PinFilterRules.SetShown(_hiddenPinKeys, [tag.PinKey], shown: true));
        }

        await MoveCameraSafelyAsync(CameraUpdateFactory.NewPositionZoom(pin.Position, DEFAULT_ZOOM_LEVEL), animate: true);
        ArrivalMap.SelectedPin = pin;
    }

    private async Task ShowCustomLocationAsync(string compositeKey)
    {
        if (ArrivalMap is null) return;

        var pin = ArrivalMap.Pins.OfType<CustomLocationPin>().FirstOrDefault(p => p.CustomLocationKey == compositeKey);
        if (pin is null) return;

        // Make sure a filter does not hide the requested pin: show its board again, and all places
        // when the visit filter leaves it out.
        if (!pin.IsVisible && pin.Tag is MapPinTag tag)
        {
            if (!SelectedVisitFilter.Matches(tag.IsVisited))
            {
                SelectedVisitFilter = VisitFilter.All;
            }
            SetHiddenPinKeys(PinFilterRules.SetShown(_hiddenPinKeys, [tag.PinKey], shown: true));
        }

        await MoveCameraSafelyAsync(CameraUpdateFactory.NewPositionZoom(pin.Position, DEFAULT_ZOOM_LEVEL), animate: true);
        ArrivalMap.SelectedPin = pin;
    }

    private async Task OnCustomBoardsChanged(CustomBoardsChangedMessage message)
    {
        try
        {
            // Boards just added are not among the hidden keys, so they are shown even while filtering.
            if (message.PlacesChanged)
            {
                await ReloadCustomLocationPinsAsync();
            }
            await RebuildPinFilterList();
        }
        catch (Exception ex)
        {
#if DEBUG
            Console.WriteLine($"Failed to refresh pin filters: {ex.Message}");
#endif
        }
    }

    private async Task Init()
    {
        try
        {
            IsBusy = true;
            _isCheckingLocation = true;

            await InitializeMapPins();

            // The map is made at start-up, under the how-to pages: asking for the location here would
            // put the system's prompt over them. Use it only if it was already allowed.
            if (await IsLocationAllowedAsync())
            {
                await CenterOnUserAsync();
            }
            else
            {
                await MoveToHomeAsync(_homePosition);
            }
        }
        catch (Exception ex)
        {
            // Unable to get location
#if DEBUG
            Console.WriteLine(ex.Message);
#endif
            await MoveToHomeAsync(_homePosition);
        }
        finally
        {
            IsBusy = false;
            _isCheckingLocation = false;
        }

        _pinsLoaded = true;
        await ShowRequestedLocationAsync();
        await LookUpPendingArrivalsAsync(asked: false);
    }

    [RelayCommand]
    public Task GetCurrentLocationAsync() => LocateAsync(async () =>
    {
        if (SelectsCustomLocationPin)
        {
            await CheckInCustomLocation();
        }
        else if (SelectedPin is SharedPlacePin markedPlace)
        {
            await StampMarkedPlaceAsync(markedPlace);
        }
        else if (_tappedPointPin is null)
        {
            await PlaceCheckInSpotHereAsync();
        }
        else
        {
            await StampCheckInSpotAsync(_tappedPointPin);
        }
    });

    // Does something that needs the user's location, one at a time, and says why when it cannot.
    private async Task LocateAsync(Func<Task> action)
    {
        if (IsBusy || _isCheckingLocation)
            return;
        try
        {
            IsBusy = true;
            _isCheckingLocation = true;
            NoteMapUsed();

            await action();
        }
        catch (FeatureNotSupportedException)
        {
            await ShowErrorAsync(AppResources.LocationNotSupported);
        }
        catch (FeatureNotEnabledException)
        {
            await ShowErrorAsync(AppResources.LocationTurnedOff);
        }
        catch (PermissionException)
        {
            await ShowErrorAsync(AppResources.LocationNotAllowed);
        }
        catch(FakeLocationException ex)
        {
            // Handle fake location exception
            await ShowErrorAsync($"{ex.Message}");
        }
        catch (Exception ex)
        {
            // Unable to get location
            // Todo:add logger
            await ShowErrorAsync($"{ex.Message}\n{AppResources.PleaseTryAgain}");
        }
        finally
        {
            IsBusy = false;
            _isCheckingLocation = false;
        }
    }

    // Get Location does what a long press does, at where you are: it puts the check-in spot
    // there and shows its card. Recording is then always "Check in here" on that card.
    private async Task PlaceCheckInSpotHereAsync()
    {
        var here = await GetCurrentLocation();
        await MoveAndZoomToAsync(here);
        PlaceCheckInSpot(here.ToPosition(), here);
        if (ArrivalMap is not null)
        {
            ArrivalMap.SelectedPin = _tappedPointPin;
        }
    }

    private async Task StampCheckInSpotAsync(Pin spot)
    {
        // A spot already shown outside the circle cannot be recorded; say so before anything else.
        if (CheckInSpotDistanceKm is double spotDistance && !CheckInRange.IsWithin(spotDistance))
        {
            await ShowCheckInSpotTooFarAsync(spotDistance);
            return;
        }

        if (!await CanAddArrivalAsync()) return;

        var here = await GetCurrentLocation();
        await ShowCheckInRangeAsync(here);

        var distance = CheckInRange.DistanceKm(spot.Position, here);
        if (!CheckInRange.IsWithin(distance))
        {
            await ShowCheckInSpotTooFarAsync(distance);
            return;
        }

        await StampAsync(spot.Position.ToLocation(), RemoveCheckInSpot);
    }

    // A shared or searched place is stamped where it is, so all that can fail is being too far
    // from it: say so first, before anything about the subscription.
    private async Task StampMarkedPlaceAsync(SharedPlacePin place)
    {
        var distance = CheckInRange.DistanceKm(place.Position, await GetCurrentLocation());
        if (!CheckInRange.IsWithin(distance))
        {
            await OfferDirectionsAsync(distance);
            return;
        }

        if (!await CanAddArrivalAsync()) return;

        await StampAsync(place.Position.ToLocation(), () =>
        {
            // Another place may have been shared meanwhile: its mark stays
            if (ReferenceEquals(place, _sharedPlacePin)) RemoveSharedPlacePin();
        });
    }

    // Whether one more arrival may be recorded; offers the subscription once the free ones are used up.
    private async Task<bool> CanAddArrivalAsync()
    {
        // Stamps kept as pending become arrivals later, so they count towards the free ones
        var arrivalLocationCount = (await _arrivalLocationRepository.GetAllArrivalLocations()).Count + await _pendingArrivalRepository.CountAsync();
        if (arrivalLocationCount < 5 || _settingsPreferences.IsApiKeySet()) return true;

        await TryToOfferSubscription();
        return _settingsPreferences.GetIsSubscribed();
    }

    // Records an arrival at a spot that has passed every check. Its own pin then replaces what marked
    // the spot (removeMark).
    private async Task StampAsync(Location location, Action removeMark)
    {
        var arrivalDate = DateTime.Now;

        // Only the country and region need the internet. Without a connection the spot is kept as it is
        // and looked up later.
        ArrivalLocationData rawArrivalLocationData;
        try
        {
            rawArrivalLocationData = await LookUpArrivalAsync(arrivalDate, location);
        }
        catch (Exception ex) when (ConnectionFailure.IsConnectionProblem(ex))
        {
            await KeepAsPendingAsync(arrivalDate, location, removeMark);
            return;
        }

        if (await ConfirmPlaceAsync(AppResources.IsTheFollowingYourLocatoin, rawArrivalLocationData))
        {
            await RecordArrivalAsync(rawArrivalLocationData);
            removeMark();
        }
    }

    // Lookups that fail for want of a connection are thrown with no waiting: an offline device
    // would otherwise sit through the request's timeout.
    private async Task<ArrivalLocationData> LookUpArrivalAsync(DateTime arrivalDate, Location location)
    {
        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
            throw new HttpRequestException(AppResources.StillNoConnection);

        string languageCode = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return await _customGeolocation.GetArrivalLocationAsync(arrivalDate, location, languageCode);
    }

    // Saves a confirmed arrival, puts its pin on the map and presses its stamps down.
    private async Task RecordArrivalAsync(ArrivalLocationData rawArrivalLocationData)
    {
        // Check if this is the first time visiting this country before saving
        var isFirstTimeCountry = !await _arrivalLocationService.HasVisitedCountryBefore(rawArrivalLocationData.CountryCode);

        SubRegionCode? subRegionCode = null;
        bool isFirstTimeSupportedSubRegion = false;
        if (Constants.SupportedSubRegionCountryCodeList.Any(c => c.Equals(rawArrivalLocationData.CountryCode.ToLower())))
        {
            subRegionCode = new SubRegionCode(rawArrivalLocationData.CountryCode, rawArrivalLocationData.AdminAreaCode);
            isFirstTimeSupportedSubRegion = !await _arrivalLocationService.HasVisitedSubRegionBefore(subRegionCode);
        }

        var arrivalLocation = await _arrivalLocationRepository.Save(rawArrivalLocationData);
        _settingsPreferences.SetLatestCountry(arrivalLocation.CountryCode);
        ArrivalLocationPin arrivalLocationPin = new(arrivalLocation);
        ArrivalMap?.Pins.Add(arrivalLocationPin);
        FanOutOverlappingPins();

        // Every stamp is pressed down (the region's too where there are regional flags); only a first
        // country or region gets confetti and "New"
        await ShowStampAcquiredPopup(arrivalLocation, isFirstTimeCountry, subRegionCode is not null, isFirstTimeSupportedSubRegion);

        // A new region's flag also joins the country's regional flags in Collections
        if (isFirstTimeSupportedSubRegion && subRegionCode is not null)
        {
            await ShowCollectionAddedPopup(subRegionCode);
        }
    }

    // The checked spot and time, kept until the country and region can be looked up.
    private async Task KeepAsPendingAsync(DateTime arrivalDate, Location location, Action removeMark)
    {
        var pending = await _pendingArrivalRepository.Save(new PendingArrivalData(arrivalDate, location));
        removeMark();
        ArrivalMap?.Pins.Add(new PendingArrivalPin(pending));
        FanOutOverlappingPins();
        await RebuildPinFilterList();
        await ShowAlertAsync(AppResources.SavedAsPendingTitle, AppResources.SavedAsPending);
    }

    bool _isLookingUpPending;

    // Pending stamps answered No since the app started: kept, but not asked about again by themselves
    // each time the map opens; Look up now on the pin still asks.
    readonly HashSet<int> _declinedPendingIds = [];

    /// <summary>
    /// Looks up the country and region of the stamps kept as pending, oldest first, and records each
    /// one confirmed as it would have been at the time: its own spot and date, nothing from now.
    /// Runs by itself when the map opens or the connection returns (quietly stopping while still
    /// offline), and when asked from a pending pin for that one (then saying why it could not).
    /// </summary>
    public async Task LookUpPendingArrivalsAsync(bool asked, int? onlyId = null)
    {
        if (_isLookingUpPending || IsBusy || _isCheckingLocation || ArrivalMap is null || !_pinsLoaded) return;
        // Not over another page: the questions it asks belong to the map
        if (!asked && Shell.Current?.CurrentPage is not LocationPage) return;

        try
        {
            _isLookingUpPending = true;
            var pendingArrivals = (await _pendingArrivalRepository.GetAllAsync())
                .Where(p => onlyId is null ? !_declinedPendingIds.Contains(p.Id) : p.Id == onlyId);
            foreach (var pending in pendingArrivals)
            {
                ArrivalLocationData rawArrivalLocationData;
                try
                {
                    rawArrivalLocationData = await LookUpArrivalAsync(pending.ArrivalDate, pending.Location);
                }
                catch (Exception ex) when (ConnectionFailure.IsConnectionProblem(ex))
                {
                    if (asked) await ShowErrorAsync(AppResources.StillNoConnection);
                    return;
                }

                // The map goes to the stamp first, so the question is asked with the place in view
                var pin = ArrivalMap.Pins.OfType<PendingArrivalPin>().FirstOrDefault(p => p.Id == pending.Id);
                await MoveCameraSafelyAsync(CameraUpdateFactory.NewPositionZoom(new Position(pending.Latitude, pending.Longitude), DEFAULT_ZOOM_LEVEL), animate: true);

                var found = string.Format(AppResources.PendingFound, pending.ArrivalDate.ToString("g", CultureInfo.CurrentCulture));
                var confirms = await ConfirmPlaceAsync($"{found}\n{AppResources.PendingIsThisWhere}", rawArrivalLocationData);

                // Yes records it (before it is let go, so a failure keeps it); No keeps it pending, to be
                // looked up again or deleted from its pin.
                if (!confirms)
                {
                    _declinedPendingIds.Add(pending.Id);
                    continue;
                }
                await RecordArrivalAsync(rawArrivalLocationData);
                await _pendingArrivalRepository.DeleteAsync(pending.Id);
                _declinedPendingIds.Remove(pending.Id);
                if (pin is not null) RemovePendingPin(pin);
            }
        }
        catch (Exception ex)
        {
            if (asked) await ShowErrorAsync($"{ex.Message}\n{AppResources.PleaseTryAgain}");
        }
        finally
        {
            _isLookingUpPending = false;
        }
    }

    private void RemovePendingPin(PendingArrivalPin pin)
    {
        if (ArrivalMap is not null && ReferenceEquals(ArrivalMap.SelectedPin, pin))
        {
            ArrivalMap.SelectedPin = null;
        }
        RemovePinFromMap(pin);
        _ = RebuildPinFilterList();
    }

    // Too far from the selected pin: say how far away it is and offer directions to it.
    private async Task OfferDirectionsAsync(double distanceKm)
    {
        var message = $"{AppResources.YouAreNotNearTheLocation}\n{string.Format(AppResources.DistanceFromHere, CheckInRange.FormatDistance(distanceKm))}";
        if (await AppDialogs.ConfirmAsync(AppResources.Error, message, AppResources.Directions, AppResources.OK))
        {
            await OpenDirectionsAsync();
        }
    }

    private async Task CheckInCustomLocation()
    {
        var selectedCustomLocationPin = SelectedPin as CustomLocationPin;
        var pinPosition = selectedCustomLocationPin!.Position;

        var currentLocation = await GetCurrentLocation();
        await MoveAndZoomToAsync(currentLocation);

        var distance = CheckInRange.DistanceKm(pinPosition, currentLocation);
        if (!CheckInRange.IsWithin(distance))
        {
            await OfferDirectionsAsync(distance);
            return;
        }

        // The stamp is fetched before the check-in is recorded, while the map's busy indicator turns,
        // so the stamp pressed down afterwards is never an empty frame. Without it (no signal at a
        // mountain shrine, say) the check-in is still recorded, since the place may be hard to come
        // back to, and the stamp is pressed down the first time it is looked at with a connection.
        var customLocation = await _customLocationDataRepository.GetCustomLocationByCompositeKey(selectedCustomLocationPin.CustomLocationKey);
        var hasStampImage = !string.IsNullOrEmpty(customLocation?.ImageUrl);
        var stampImage = hasStampImage ? await LoadStampImageAsync(customLocation!.ImageUrl) : null;
        var stampUnseen = hasStampImage && stampImage is null;

        var now = DateTime.Now;
        var affectedRow = await _customLocationDataRepository.UpdateCustomLocation(selectedCustomLocationPin.CustomLocationKey, now, stampUnseen);

        if (affectedRow != 1)
        {
            throw new Exception($"{AppResources.FailedToCheckIn}");
        }

        selectedCustomLocationPin.UpdateVisitStatus(now);
        RefreshVisitCounts();

        if (ArrivalMap is null) return;
        ArrivalMap.SelectedPin = null;
        ArrivalMap.SelectedPin = selectedCustomLocationPin;

        // Show the image popup for successful check-in
        await ShowCustomLocationImagePopup(selectedCustomLocationPin.CustomLocationKey, celebrates: !stampUnseen, stampImage, stampUnseen);
    }

    async Task<byte[]?> LoadStampImageAsync(string url)
    {
        IsLoadingStamp = true;
        try
        {
            return await _stampImageLoader.LoadAsync(url);
        }
        finally
        {
            IsLoadingStamp = false;
        }
    }

    // A stamp checked in without its image is pressed down, with confetti, the first time it can be shown.
    private Task ViewCustomLocationStampAsync(string customLocationKey) =>
        _stampViewer.ShowAsync(customLocationKey, loading => IsBusy = IsLoadingStamp = loading);

    // The board's stamp for the place: with confetti just after checking in, without when looked at again.
    // stampUnseen: just checked in, but the stamp could not be downloaded, so the popup says where to see it later.
    private async Task ShowCustomLocationImagePopup(string customLocationKey, bool celebrates, byte[]? downloadedImage = null, bool stampUnseen = false)
    {
        try
        {
            // Get the custom location data to create the popup
            var customLocation = await _customLocationDataRepository.GetCustomLocationByCompositeKey(customLocationKey);
            if (customLocation is null) return;

            await StampViewer.ShowPopupAsync(customLocation, celebrates, downloadedImage, stampUnseen);

        }
        catch (Exception ex)
        {
            // If popup fails, don't block the check-in process
#if DEBUG
            Console.WriteLine($"Failed to show image popup: {ex.Message}");
#endif
        }
    }

    private async Task ShowArrivalStampPopup(int arrivalLocationId)
    {
        try
        {
            var arrival = await _arrivalLocationRepository.GetArrivalLocationAsync(arrivalLocationId);
            if (arrival is null)
            {
                await ShowErrorAsync(AppResources.PleaseTryAgain);
                return;
            }

            var popup = new ArrivalStampPopupView(new ArrivalStampPopupViewModel(arrival, _settingsPreferences.GetPassportStampStyle()));
            await Shell.Current.CurrentPage.ShowPopupAsync(popup);
        }
        catch (Exception ex)
        {
#if DEBUG
            Console.WriteLine($"Failed to show the arrival stamp: {ex.Message}");
#endif
        }
    }

    // After the stamp of a new region: its flag joining the country's card in Collections
    private async Task ShowCollectionAddedPopup(SubRegionCode subRegionCode)
    {
        try
        {
            var country = _regionalFlagsService.GetCountry(subRegionCode.CountryCode);
            var regions = await _regionalFlagsService.GetRegionsAsync(country);
            var region = regions.FirstOrDefault(r => r.Code == subRegionCode && r.HasBeenVisited);
            if (region is null) return;

            var viewModel = new CollectionAddedPopupViewModel(
                region, country.CountryName, regions.Count(r => r.HasBeenVisited), regions.Count);
            await Shell.Current.CurrentPage.ShowPopupAsync(new CollectionAddedPopupView(viewModel));
        }
        catch (Exception ex)
        {
            // If popup fails, don't block the location saving process
#if DEBUG
            Console.WriteLine($"Failed to show the collection: {ex.Message}");
#endif
        }
    }

    // After every stamp (or, as set in Settings, only a new one), in the passport's design: the
    // country's stamp and, where the country has regional flags, the region's, one page after the other
    private async Task ShowStampAcquiredPopup(ArrivalLocation arrivalLocation, bool newCountry, bool hasRegions, bool newRegion)
    {
        try
        {
            var slides = StampAcquiredPopupViewModel.SlidesFor(arrivalLocation, _settingsPreferences.GetPassportStampStyle(), newCountry, hasRegions, newRegion,
                _settingsPreferences.GetShowsEveryStamp());
            if (slides.Count == 0) return;

            var popup = new StampAcquiredPopupView(new StampAcquiredPopupViewModel(slides));
            await Shell.Current.CurrentPage.ShowPopupAsync(popup);
        }
        catch (Exception ex)
        {
            // If popup fails, don't block the location saving process
#if DEBUG
            Console.WriteLine($"Failed to show the new stamp: {ex.Message}");
#endif
        }
    }

    [ObservableProperty]
    ObservableCollection<PinFilterChip> _filterChips = [];

    // Pin keys (board names / arrival location) hidden from the map. Empty means all pins are shown.
    readonly HashSet<string> _hiddenPinKeys = [];

    // Narrows the shown boards' places to visited or unvisited ones; arrivals are not affected.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsAll))]
    [NotifyPropertyChangedFor(nameof(ShowsVisited))]
    [NotifyPropertyChangedFor(nameof(ShowsUnvisited))]
    VisitFilter _selectedVisitFilter = VisitFilter.All;

    public bool ShowsAll => SelectedVisitFilter == VisitFilter.All;
    public bool ShowsVisited => SelectedVisitFilter == VisitFilter.Visited;
    public bool ShowsUnvisited => SelectedVisitFilter == VisitFilter.Unvisited;

    // Names of every board on the map, to tell whether any of their pins are shown.
    readonly List<string> _boardNames = [];

    // The visit filter is offered only while some board's places are shown: not for arrivals alone,
    // nor when nothing is shown.
    public bool ShowsVisitFilter => PinFilterRules.AnyShown(_boardNames, _hiddenPinKeys);

    // Places of the shown boards, for the counts beside All / Visited / Not visited.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnvisitedCount))]
    int _totalCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnvisitedCount))]
    int _visitedCount;

    public int UnvisitedCount => TotalCount - VisitedCount;

    private void RefreshVisitCounts()
    {
        var tags = ArrivalMap?.Pins.Select(p => p.Tag).OfType<MapPinTag>() ?? [];
        (VisitedCount, TotalCount) = PinFilterRules.CountPlaces(tags, _hiddenPinKeys);
    }

    [RelayCommand]
    void SetVisitFilter(string filter) => SelectedVisitFilter = Enum.Parse<VisitFilter>(filter);

    partial void OnSelectedVisitFilterChanged(VisitFilter value) => UpdatePinsVisibility();

    [RelayCommand]
    async Task ToggleFilterChipAsync(PinFilterChip chip)
    {
        if (chip.IsGroup)
        {
            await ChooseSeriesBoardsAsync(chip);
            return;
        }

        SetHiddenPinKeys(PinFilterRules.Toggle(FilterChips, chip, _hiddenPinKeys));
    }

    // One button for Select all and Clear all. While every pin is shown it looks like a selected
    // chip (two white ticks on navy) and a tap clears them all; otherwise it shows a box with a dash
    // (some shown) or an empty box (none shown), and a tap shows them all.
    [RelayCommand]
    void ToggleAllPins() => SetHiddenPinKeys(PinFilterRules.ToggleAll(FilterChips, _hiddenPinKeys));

    public bool AllPinsShown => PinFilterRules.Shown(FilterChips, _hiddenPinKeys) == PinsShown.All;

    public bool SomePinsShown => PinFilterRules.Shown(FilterChips, _hiddenPinKeys) == PinsShown.Some;

    // Says what a tap does, for screen readers.
    public string ToggleAllPinsDescription => AllPinsShown ? AppResources.ClearBoardSelection : AppResources.SelectAllBoards;

    // The filter list's rows: the arrival location, boards, and series of boards in groups.
    List<PinFilterNode> _filterTree = [];

    // A series chip (such as マンホールカード) opens its boards to show all of them or some.
    private Task ChooseSeriesBoardsAsync(PinFilterChip chip)
    {
        var series = _filterTree.FirstOrDefault(r => r.Name == chip.Name && r.IsGroup);
        return series is null ? Task.CompletedTask : ChoosePinKeysAsync(chip.Name, PinFilterTree.Rebase(series.Children));
    }

    // Every board and the arrival location in one list, the boards of a series in a group that opens,
    // with Select all and Clear selection, so that hiding all of them or all but a few takes a few taps
    // however many boards there are.
    [RelayCommand]
    Task ChooseShownPinsAsync() => ChoosePinKeysAsync(AppResources.PinsToShow, PinFilterTree.Rebase(_filterTree));

    // A list of pin keys, ticked when their pins are shown; each change applies to the map at once.
    private async Task ChoosePinKeysAsync(string title, IReadOnlyList<PinFilterNode> rows)
    {
        var viewModel = new BoardSeriesFilterViewModel(title, rows, _hiddenPinKeys, (keys, shown) =>
        {
            SetHiddenPinKeys(PinFilterRules.SetShown(_hiddenPinKeys, keys, shown));
            return _hiddenPinKeys;
        });
        await Shell.Current.CurrentPage.ShowPopupAsync(new BoardSeriesFilterPopupView(viewModel));
    }

    private void OnToggleAllPinsChanged()
    {
        OnPropertyChanged(nameof(AllPinsShown));
        OnPropertyChanged(nameof(SomePinsShown));
        OnPropertyChanged(nameof(ToggleAllPinsDescription));
    }

    private void SetHiddenPinKeys(IReadOnlyCollection<string> keys)
    {
        _hiddenPinKeys.Clear();
        _hiddenPinKeys.UnionWith(keys);
        OnPinFilterChanged();
    }

    private void OnPinFilterChanged()
    {
        PinFilterRules.Refresh(FilterChips, _hiddenPinKeys);
        OnToggleAllPinsChanged();
        OnPropertyChanged(nameof(ShowsVisitFilter));
        UpdatePinsVisibility();
    }

    private void UpdatePinsVisibility()
    {
        if (ArrivalMap?.Pins is null) return;
        foreach (var pin in ArrivalMap.Pins)
        {
            // Pins without a tag (e.g. the tapped point) are never filtered out.
            pin.IsVisible = PinFilterRules.IsPinShown(pin.Tag as MapPinTag, _hiddenPinKeys, SelectedVisitFilter);
        }
        RefreshVisitCounts();
        FanOutOverlappingPins();
    }

    // Whether the place found for a stamp is right, asked in a popup laid out like a passport stamp's details
    private static async Task<bool> ConfirmPlaceAsync(string message, ArrivalLocationData place)
    {
        var viewModel = new LocationConfirmPopupViewModel(message, place);
        await Shell.Current.CurrentPage.ShowPopupAsync(new LocationConfirmPopupView(viewModel));
        return viewModel.Confirmed;
    }

    private async Task TryToOfferSubscription()
    {
        // Without an answer from RevenueCat (offline, for one), the last known status stands
        if (await SubscriptionStatus.RefreshAsync(_revenueCat, _settingsPreferences)) return;
        await Shell.Current.CurrentPage.ShowPopupAsync(new PayWallView(new PayWallViewModel(_revenueCat, _settingsPreferences)));
    }

    private async Task InitializeMapPins()
    {
        var arrivalLocationPins = await _arrivalLocationRepository.GetArrivalLocationPinsAsync();
        AddPinsToMap(arrivalLocationPins);
        AddPinsToMap((await _pendingArrivalRepository.GetAllAsync()).Select(p => new PendingArrivalPin(p)));

        var customLocationList = await _customLocationDataRepository.GetAllCustomLocationPins();
        AddPinsToMap(customLocationList);
        FanOutOverlappingPins();

        await RebuildPinFilterList();
    }

    private async Task ReloadCustomLocationPinsAsync()
    {
        if (ArrivalMap is null) return;

        if (SelectedPin is CustomLocationPin)
        {
            ArrivalMap.SelectedPin = null;
        }

        // Every stamp-trail pin goes; they are added again from the boards below.
        for (int i = ArrivalMap.Pins.Count - 1; i >= 0; i--)
        {
            if (ArrivalMap.Pins[i] is CustomLocationPin)
            {
                ArrivalMap.Pins.RemoveAt(i);
            }
        }

        AddPinsToMap(await _customLocationDataRepository.GetAllCustomLocationPins());
        UpdatePinsVisibility();
    }

    private async Task RebuildPinFilterList()
    {
        var entries = new List<PinFilterEntry>();

        var hasArrivalPins = ArrivalMap?.Pins.Any(p => p.Tag is MapPinTag { IsArrivalLocation: true } or MapPinTag { IsPendingArrival: true }) ?? false;
        if (hasArrivalPins)
        {
            entries.Add(new PinFilterEntry(AppResources.ArrivalLocation, null));
        }

        // Boards of one series (the outermost shared folder they came from, or the same name but for the
        // issue number) share a chip, in the place of the series' first board, and a group in the list.
        var boardList = await _customBoardRepository.GetAllCustomBoards();
        _boardNames.Clear();
        _boardNames.AddRange(boardList.Select(b => b.Name));
        entries.AddRange(boardList.Select(b => new PinFilterEntry(b.Name, BoardSeries.Of(b.Name, b.Folder))));
        _filterTree = PinFilterTree.Build(entries);

        var filterList = _filterTree
            .Select(r => r.IsGroup ? new CustomBoardPinFilterItem(r.Name, r.Keys) : new CustomBoardPinFilterItem(r.Key!))
            .ToList();

        // Drop keys of filters that no longer exist (e.g. deleted boards).
        var removed = _hiddenPinKeys.RemoveWhere(key => !filterList.Any(f => f.Members.Contains(key))) > 0;

        FilterChips = new ObservableCollection<PinFilterChip>(PinFilterRules.Build(filterList, _hiddenPinKeys));
        OnToggleAllPinsChanged();
        OnPropertyChanged(nameof(ShowsVisitFilter));
        RefreshVisitCounts();

        if (removed)
        {
            UpdatePinsVisibility();
        }
    }

    private void AddPinsToMap(IEnumerable<Pin> customLocationList)
    {
        foreach (var pin in customLocationList)
        {
            ArrivalMap?.Pins.Add(pin);
        }
    }
}