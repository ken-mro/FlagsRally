using FlagsRally.Services;
using Maui.GoogleMaps;

namespace FlagsRally.Models;

/// <summary>
/// A place shared from another map app or found with the map's search, to see what is around it or
/// stamp there. Only on the map until it is removed or another place takes its place; it has no tag, so the filter never hides it.
/// </summary>
public class SharedPlacePin : AppPin
{
    /// <param name="caption">Where the place came from: shared or searched.</param>
    public SharedPlacePin(SharedPlace place, string caption)
    {
        Caption = caption;
        Label = place.Name ?? caption;
        HasName = place.Name is not null;
        Address = $"{Math.Round(place.Location.Latitude, 6)}, {Math.Round(place.Location.Longitude, 6)}";
        Position = new Position(place.Location.Latitude, place.Location.Longitude);
        Anchor = new Point(0.5, 1);
        Icon = PinIcons.For(PinKind.SharedPlace);
    }

    public string Caption { get; }

    // Without a name the label already says the caption
    public bool HasName { get; }
}
