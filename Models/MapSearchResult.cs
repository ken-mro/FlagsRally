using FlagsRally.Helpers;
using FlagsRally.Services;

namespace FlagsRally.Models;

/// <summary>A row of the map's search: one of the app's places, or a place found on the map.</summary>
public class MapSearchResult
{
    public MapSearchResult(PlaceSearchEntry entry)
    {
        Entry = entry;
        Title = entry.Title;
        Detail = entry.Detail;
    }

    public MapSearchResult(FoundPlace place)
    {
        Place = place;
        Title = place.Name;
        Detail = place.Address;
    }

    public string Title { get; }
    public string Detail { get; }
    public PlaceSearchEntry? Entry { get; }
    public FoundPlace? Place { get; }
}
