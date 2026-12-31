using FlagsRally.Services;
using Moq;

namespace FlagsRallyTests.Services;

public class UserLocationFinderTests
{
    static readonly DateTimeOffset Now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    readonly Mock<IGeolocation> _geolocation = new();

    class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    UserLocationFinder Create(Location? lastKnown, Location? found)
    {
        _geolocation.Setup(g => g.GetLastKnownLocationAsync()).ReturnsAsync(lastKnown);
        _geolocation.Setup(g => g.GetLocationAsync(It.IsAny<GeolocationRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(found);
        return new UserLocationFinder(_geolocation.Object, new FixedClock());
    }

    static Location At(double latitude, int minutesAgo) => new(latitude, 139) { Timestamp = Now.AddMinutes(-minutesAgo) };

    void VerifyAsked(Times times) =>
        _geolocation.Verify(g => g.GetLocationAsync(It.IsAny<GeolocationRequest>(), It.IsAny<CancellationToken>()), times);

    [Fact]
    public async Task A_recent_last_known_location_is_used_without_asking_again()
    {
        var recent = At(35, minutesAgo: 1);

        Assert.Same(recent, await Create(recent, At(36, 0)).FindAsync());
        VerifyAsked(Times.Never());
    }

    [Fact]
    public async Task Without_a_last_known_location_a_new_one_is_found()
    {
        var found = At(36, minutesAgo: 0);

        Assert.Same(found, await Create(null, found).FindAsync());
        VerifyAsked(Times.Once());
    }

    [Fact]
    public async Task An_old_last_known_location_gives_way_to_a_new_one()
    {
        var found = At(36, minutesAgo: 0);

        Assert.Same(found, await Create(At(35, minutesAgo: 60), found).FindAsync());
    }

    [Fact]
    public async Task An_old_last_known_location_is_better_than_none()
    {
        var old = At(35, minutesAgo: 60);

        Assert.Same(old, await Create(old, null).FindAsync());
    }

    [Fact]
    public async Task There_is_no_location_when_none_is_known_or_found()
    {
        Assert.Null(await Create(null, null).FindAsync());
    }
}
