namespace FlagsRally.Services;

/// <summary>A place found on the map: a shop, a station, an address.</summary>
public record FoundPlace(string Name, string Address, Location Location);

/// <summary>
/// Finds places that are not the app's own, such as shops, with the device's free search (no API key).
/// </summary>
public interface IPlaceFinder
{
    /// <summary>
    /// The places found, those around <paramref name="near"/> preferred; empty when there are none.
    /// Throws when the connection fails (see <see cref="Helpers.ConnectionFailure"/>).
    /// </summary>
    Task<IReadOnlyList<FoundPlace>> FindAsync(string text, Location near, double radiusKm);
}
