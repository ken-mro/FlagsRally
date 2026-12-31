using CoreLocation;
using FlagsRally.Services;
using Foundation;
using MapKit;

namespace FlagsRally.Platforms.iOS;

/// <summary>Searches with Apple's own map search, which knows shops as well as addresses.</summary>
public class LocalSearchPlaceFinder : IPlaceFinder
{
    const string MKErrorDomain = "MKErrorDomain";
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public async Task<IReadOnlyList<FoundPlace>> FindAsync(string text, Location near, double radiusKm)
    {
        var meters = radiusKm * 2 * 1000;
        using var request = new MKLocalSearchRequest
        {
            NaturalLanguageQuery = text,
            Region = MKCoordinateRegion.FromDistance(new CLLocationCoordinate2D(near.Latitude, near.Longitude), meters, meters),
        };
        using var search = new MKLocalSearch(request);
        try
        {
            var response = await search.StartAsync().WaitAsync(Timeout);
            return response.MapItems.Select(item => ToPlace(item, text)).ToList();
        }
        catch (NSErrorException ex) when (ex.Error.Domain == MKErrorDomain && ex.Error.Code == (nint)(long)MKErrorCode.PlacemarkNotFound)
        {
            return [];
        }
        catch (NSErrorException ex)
        {
            throw new HttpRequestException(ex.Error.LocalizedDescription, ex);
        }
    }

    static FoundPlace ToPlace(MKMapItem item, string text)
    {
        if (OperatingSystem.IsIOSVersionAtLeast(26))
        {
            var coordinate = item.Location.Coordinate;
            return new FoundPlace(item.Name ?? text, item.Address?.FullAddress ?? string.Empty, new Location(coordinate.Latitude, coordinate.Longitude));
        }
        var position = item.Placemark.Coordinate;
        return new FoundPlace(item.Name ?? text, item.Placemark.Title ?? string.Empty, new Location(position.Latitude, position.Longitude));
    }
}
