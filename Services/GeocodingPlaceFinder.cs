namespace FlagsRally.Services;

/// <summary>For platforms without a search of their own here: the position of an address, named as typed.</summary>
public class GeocodingPlaceFinder(IGeocoding geocoding) : IPlaceFinder
{
    public async Task<IReadOnlyList<FoundPlace>> FindAsync(string text, Location near, double radiusKm) =>
        (await geocoding.GetLocationsAsync(text) ?? []).Select(l => new FoundPlace(text, string.Empty, l)).ToList();
}
