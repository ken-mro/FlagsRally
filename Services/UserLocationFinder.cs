namespace FlagsRally.Services;

/// <summary>
/// Finds where the user is, to show it on the map. Stamping asks for a location of its own, which has to be exact.
/// </summary>
public class UserLocationFinder(IGeolocation geolocation, TimeProvider clock)
{
    // The device keeps the last location for as long as it takes: one from yesterday's town is not "here"
    static readonly TimeSpan RecentAge = TimeSpan.FromMinutes(2);
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>The last location the device knows, however old; null when it knows none (as after a restart).</summary>
    public Task<Location?> GetLastKnownAsync() => geolocation.GetLastKnownLocationAsync();

    /// <summary>
    /// The user's location now: the last known one if it is recent, otherwise a new one. If none is found,
    /// the last known one after all, or null. Throws when the location may not or cannot be used.
    /// </summary>
    public async Task<Location?> FindAsync()
    {
        var lastKnown = await geolocation.GetLastKnownLocationAsync();
        if (lastKnown is not null && clock.GetUtcNow() - lastKnown.Timestamp <= RecentAge) return lastKnown;

        return await geolocation.GetLocationAsync(new GeolocationRequest(GeolocationAccuracy.Medium, Timeout)) ?? lastKnown;
    }
}
