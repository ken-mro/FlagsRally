using Android.Locations;
using FlagsRally.Helpers;
using FlagsRally.Services;
using Location = Microsoft.Maui.Devices.Sensors.Location;

// The geocoder's calls that wait are obsolete; those with a listener gain nothing off the main thread
#pragma warning disable CA1422

namespace FlagsRally.Platforms.Android;

/// <summary>
/// Searches with Android's own geocoder: addresses and well-known places, and shops only when it knows them.
/// </summary>
public class GeocoderPlaceFinder : IPlaceFinder
{
    const int MaxResults = 10;
    const double KmPerDegree = 111;

    public Task<IReadOnlyList<FoundPlace>> FindAsync(string text, Location near, double radiusKm) =>
        Task.Run<IReadOnlyList<FoundPlace>>(() =>
        {
            try
            {
                using var geocoder = new Geocoder(global::Android.App.Application.Context);
                // The area is a limit, not a preference, so look everywhere when it has nothing
                var found = FindWithin(geocoder, text, near, radiusKm);
                if (found is null || found.Count == 0) found = geocoder.GetFromLocationName(text, MaxResults);
                return (found ?? []).Where(a => a.HasLatitude && a.HasLongitude).Select(a => ToPlace(a, text)).ToList();
            }
            catch (Java.IO.IOException ex)
            {
                // The geocoder's way of saying that its service cannot be reached
                throw new IOException(ex.Message, ex);
            }
        });

    static IList<Address>? FindWithin(Geocoder geocoder, string text, Location near, double radiusKm)
    {
        var latitudes = radiusKm / KmPerDegree;
        var longitudes = latitudes / Math.Max(0.1, Math.Cos(near.Latitude * Math.PI / 180));
        return geocoder.GetFromLocationName(text, MaxResults,
            Math.Max(-90, near.Latitude - latitudes), Math.Max(-180, near.Longitude - longitudes),
            Math.Min(90, near.Latitude + latitudes), Math.Min(180, near.Longitude + longitudes));
    }

    static FoundPlace ToPlace(Address address, string text) =>
        new(PlaceSearch.NameOf(address.FeatureName, text), address.GetAddressLine(0) ?? string.Empty, new Location(address.Latitude, address.Longitude));
}
