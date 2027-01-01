using FlagsRally.Helpers;
using FlagsRally.Resources;
using FlagsRally.ViewModels;

namespace FlagsRally.Views;

public partial class LocationPage : ContentPage
{
    // Space between the map buttons and the panel below them.
    const double MapButtonsGap = 12;
    const uint MapButtonsMoveMs = 150;

    readonly LocationPageViewModel _viewModel;

    // Where the map was last left, to put it back if Android rebuilds the map view (the app's screen
    // can be recreated while it is in the background, e.g. after opening directions in Maps).
    Maui.GoogleMaps.CameraPosition? _lastCamera;

	public LocationPage(LocationPageViewModel vm)
	{
		InitializeComponent();
		vm.ArrivalMap = map;
        ringController.Button = ringButton;
        BindingContext = _viewModel = vm;

        map.CameraIdled += (_, e) =>
        {
            _lastCamera = e.Position;
            ShowZoom(e.Position.Zoom);
        };
        map.CameraMoving += (_, e) => ShowZoom(e.Position.Zoom);
        map.CameraMoveStarted += (_, e) =>
        {
            if (!e.IsGesture) return;
            CloseRingController();
            vm.NoteMapUsed();
        };
        map.MapClicked += (_, _) => OnMapTapped();
        map.MapLongClicked += (_, _) => CloseRingController();
        map.PinClicked += (_, _) => OnMapTapped();
        map.HandlerChanged += (_, _) =>
        {
            RestoreCamera();
            PadMapBelowChips();
            ListenForPlaceTaps();
        };

        SetUpSearch(vm);
        filterChips.SizeChanged += (_, _) => PadMapBelowChips();

        foreach (var panel in new View[] { getLocationPanel, checkInSpotPanel, pinDetailsPanel })
        {
            panel.SizeChanged += (_, _) => PlaceMapButtons();
            panel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(IsVisible)) PlaceMapButtons();
            };
        }
    }

    void OnRingStarted(object? sender, EventArgs e)
    {
        ringHint.IsVisible = false;
        _viewModel.BeginPadMove();
    }

    void OnRingMoved(object? sender, Controls.MapRingController.MoveEventArgs e) =>
        _viewModel.PadMove(e.PanX, e.PanY, e.ZoomChange);

    async void OnRingResetRequested(object? sender, EventArgs e) => await _viewModel.ResetCameraAsync();

    void OnRingOpenChanged(object? sender, bool open)
    {
        if (!open)
        {
            ringHint.IsVisible = false;
            return;
        }
        ShowZoom(map.CameraPosition?.Zoom ?? LocationPageViewModel.HomeZoom);
        if (_viewModel.TakeRingDemo()) ringController.PlayDemo();
    }

    // How long the hint stays after the ring was only tapped.
    static readonly TimeSpan RingHintTime = TimeSpan.FromMilliseconds(2200);
    int _ringHints;

    void OnRingTapped(object? sender, EventArgs e)
    {
        ringHint.IsVisible = true;
        var hint = ++_ringHints;
        Dispatcher.DispatchDelayed(RingHintTime, () =>
        {
            if (hint == _ringHints) ringHint.IsVisible = false;
        });
    }

    void OnRingZoomed(object? sender, EventArgs e) => _viewModel.NoteRingZoomed();

    // The map was touched outside the controller (a tap, a long press, a pin, or a drag or pinch,
    // which the map still does): the controller closes, unless a thumb is on it.
    void CloseRingController() => ringController.Close();

    // The ring's ticks turn with the zoom.
    void ShowZoom(double zoom) => ringController.ShowZoom(zoom, LocationPageViewModel.HomeZoom);

    void OnMapButtonPressed(object? sender, EventArgs e) => ringController.Close();

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        // Leaving the tab closes the controller, even with a thumb on it.
        ringController.Close(evenWhileHeld: true);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.ShowRequestedLocationAsync();
        await _viewModel.LookUpPendingArrivalsAsync(asked: false);
    }

    // A rebuilt map view starts at the map's default camera; move it back to where the user left it.
    void RestoreCamera()
    {
        if (map.Handler is null || _lastCamera is not Maui.GoogleMaps.CameraPosition camera) return;
        Dispatcher.Dispatch(() => _ = map.MoveCameraSafelyAsync(Maui.GoogleMaps.CameraUpdateFactory.NewCameraPosition(camera), animate: false));
    }

    // Google draws its compass in the map's top corner (left on Android, right on iOS), where the
    // filter chips are. Padding the map's top edge by the chips' height moves the compass below them.
    // The library applies Map.Padding only when the map is created, so the native map is padded too.
    void PadMapBelowChips()
    {
        if (filterChips.Height <= 0) return;
        var top = filterChips.Margin.Top + filterChips.Height + MapButtonsGap / 2;
        ringHint.Margin = new Thickness(ringHint.Margin.Left, top, ringHint.Margin.Right, 0);
        var padding = new Thickness(map.Padding.Left, top, map.Padding.Right, map.Padding.Bottom);
        map.Padding = padding;
#if ANDROID
        var density = DeviceDisplay.Current.MainDisplayInfo.Density;
        WithNativeMap(nativeMap => nativeMap.SetPadding(
            (int)(padding.Left * density), (int)(padding.Top * density),
            (int)(padding.Right * density), (int)(padding.Bottom * density)));
#elif IOS
        WithNativeMap(nativeMap => nativeMap.Padding = new UIKit.UIEdgeInsets(
            (nfloat)padding.Top, (nfloat)padding.Left, (nfloat)padding.Bottom, (nfloat)padding.Right));
#endif
    }

    // The library does not report taps on the places Google draws on the map (shops, stations), so
    // the native map is asked. It costs nothing: the map itself gives the name and the position.
    void ListenForPlaceTaps()
    {
#if ANDROID
        WithNativeMap(nativeMap => nativeMap.PoiClick += (_, e) =>
        {
            if (e.Poi is { LatLng: { } position } place) OnPlaceTapped(place.Name, position.Latitude, position.Longitude);
        });
#elif IOS
        WithNativeMap(nativeMap => nativeMap.PoiWithPlaceIdTapped += (_, e) =>
            OnPlaceTapped(e.Name, e.Location.Latitude, e.Location.Longitude));
#endif
    }

    // A tap anywhere on the map, on a pin or a place too.
    void OnMapTapped()
    {
        CloseRingController();
        EndTyping();
    }

    void OnPlaceTapped(string? name, double latitude, double longitude)
    {
        OnMapTapped();
        _viewModel.SelectTappedPlace(name, latitude, longitude);
    }

    // The map controls (the ring controller, directions, open in Maps, my location) sit at the bottom right like Google's own,
    // just above whichever panel is showing (the Get Location button, the check-in spot guide or
    // the pin details), so a taller panel never covers them. Only the buttons move; the map stays where it is.
    void PlaceMapButtons()
    {
        var panelHeight = new View[] { getLocationPanel, checkInSpotPanel, pinDetailsPanel }
            .Where(p => p.IsVisible && p.Height > 0)
            .Select(p => p.Height)
            .DefaultIfEmpty(0)
            .Max();

        mapButtons.CancelAnimations();
        _ = mapButtons.TranslateToAsync(0, -(panelHeight + MapButtonsGap), MapButtonsMoveMs, Easing.CubicOut);
    }

    // The map underneath the library's, for what the library does not offer; nothing when there is none yet.
#if ANDROID
    void WithNativeMap(Action<Android.Gms.Maps.GoogleMap> action) =>
        (map.Handler?.PlatformView as Android.Gms.Maps.MapView)?.GetMapAsync(new MapReadyCallback(action));

    sealed class MapReadyCallback(Action<Android.Gms.Maps.GoogleMap> onReady) : Java.Lang.Object, Android.Gms.Maps.IOnMapReadyCallback
    {
        public void OnMapReady(Android.Gms.Maps.GoogleMap googleMap) => onReady(googleMap);
    }
#elif IOS
    void WithNativeMap(Action<Google.Maps.MapView> action)
    {
        if (map.Handler?.PlatformView is Google.Maps.MapView nativeMap) action(nativeMap);
    }
#endif
}
