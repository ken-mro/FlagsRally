using FlagsRally.Services;
using Maui.GoogleMaps;

namespace FlagsRally.Models;

/// <summary>
/// A place shared from another map app, found with the map's search or tapped on the map, to see what is around it or
/// stamp there. Only on the map until it is removed or another place takes its place; it has no tag, so the filter never hides it.
/// </summary>
public class SharedPlacePin : AppPin
{
    /// <param name="caption">Where the place came from: shared, searched or tapped.</param>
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

    /// <summary>Marked with just a tap, so a tap elsewhere on the map takes the mark away again.</summary>
    public bool IsTapped { get; init; }

    // Without a name the label already says the caption
    public bool HasName { get; }
}
