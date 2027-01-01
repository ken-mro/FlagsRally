using FlagsRally.Helpers;
using FlagsRally.Models;
using FlagsRally.Resources;
using FlagsRally.Services;
using Maui.GoogleMaps;

namespace FlagsRally.ViewModels;

// The one mark for a place that is not the app's own: shared from another app, found with the search or tapped on the map.
public partial class LocationPageViewModel
{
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

    // Marks a place and moves the map there.
    private async Task MarkPlaceAsync(SharedPlace place, string caption)
    {
        if (ArrivalMap is null) return;

        var pin = new SharedPlacePin(place, caption);
        ReplaceSharedPlacePin(pin);
        await MoveCameraSafelyAsync(CameraUpdateFactory.NewPositionZoom(pin.Position, DEFAULT_ZOOM_LEVEL), animate: true);
        // Not simply this one: it may have been removed or replaced while the map moved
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
        var place = new SharedPlace(new Location(latitude, longitude), PlaceSearch.FirstLineOf(name));
        ReplaceSharedPlacePin(new SharedPlacePin(place, AppResources.PlaceOnMap) { IsTapped = true });
        ArrivalMap.SelectedPin = _sharedPlacePin;
    }

    private void ReplaceSharedPlacePin(SharedPlacePin pin)
    {
        RemoveSharedPlacePin();
        _sharedPlacePin = pin;
        ArrivalMap?.Pins.Add(pin);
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

    // A marked place is stamped where it is, so all that can fail is being too far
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
}
