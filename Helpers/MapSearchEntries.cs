using FlagsRally.Models;
using FlagsRally.Models.CustomBoard;
using FlagsRally.Resources;

namespace FlagsRally.Helpers;

/// <summary>What the map's search looks through: the stamp trails' places, then the arrivals, newest first.</summary>
public static class MapSearchEntries
{
    public static IReadOnlyList<PlaceSearchEntry> Build(IEnumerable<CustomLocation> places, IEnumerable<ArrivalLocation> arrivals) =>
        // A place whose board is gone has no pin on the map
        [.. places.Where(p => p.Board.Name.Length > 0).Select(Of), .. arrivals.OrderByDescending(a => a.ArrivalDate).Select(Of)];

    static PlaceSearchEntry Of(CustomLocation place) =>
        new(place.Title, Join(place.Board.Name, place.Group, place.Subtitle), [place.Subtitle, place.Group, place.Board.Name])
        {
            CustomLocationKey = place.CompositeKey,
        };

    static PlaceSearchEntry Of(ArrivalLocation arrival)
    {
        var names = new[] { arrival.LocalityName, arrival.AdminAreaName, arrival.CountryName }.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList();
        return new(string.Join(", ", names), Join(AppResources.ArrivalLocation, StampDate.Format(arrival.ArrivalDate)), names)
        {
            ArrivalLocationId = arrival.Id,
        };
    }

    static string Join(params string[] texts) => string.Join(" · ", texts.Where(t => !string.IsNullOrWhiteSpace(t)));
}
