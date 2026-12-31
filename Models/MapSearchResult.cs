using FlagsRally.Helpers;

namespace FlagsRally.Models;

/// <summary>A row of the map's search: one of the app's places.</summary>
public class MapSearchResult
{
    public MapSearchResult(PlaceSearchEntry entry)
    {
        Entry = entry;
        Title = entry.Title;
        Detail = entry.Detail;
    }

    public string Title { get; }
    public string Detail { get; }
    public PlaceSearchEntry Entry { get; }
}
