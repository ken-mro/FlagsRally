using System.Text;

namespace FlagsRally.Helpers;

/// <summary>
/// A place of the app's own that the map's search can find: a stamp trail's place
/// (<see cref="CustomLocationKey"/>) or an arrival (<see cref="ArrivalLocationId"/>).
/// </summary>
public class PlaceSearchEntry
{
    public PlaceSearchEntry(string title, string detail, IEnumerable<string> searchedTexts)
    {
        Title = title;
        Detail = detail;
        NormalizedTitle = PlaceSearch.Normalize(title);
        // Joined with a line break, which no search word contains, so a word never matches across two texts
        NormalizedTexts = string.Join('\n', searchedTexts.Prepend(title).Select(PlaceSearch.Normalize));
    }

    public string Title { get; }
    public string Detail { get; }
    public string? CustomLocationKey { get; init; }
    public int? ArrivalLocationId { get; init; }

    internal string NormalizedTitle { get; }
    internal string NormalizedTexts { get; }
}

/// <summary>Finds the app's own places by name, without a connection.</summary>
public static class PlaceSearch
{
    /// <summary>
    /// The entries with every word of the text, those whose title starts with it first, then those whose
    /// title has it, then the rest; in their own order within each.
    /// </summary>
    public static IReadOnlyList<PlaceSearchEntry> Find(IEnumerable<PlaceSearchEntry> entries, string? text, int limit)
    {
        var query = Normalize(text);
        if (query.Length == 0) return [];

        var words = query.Split(' ');
        return entries
            .Where(e => words.All(w => e.NormalizedTexts.Contains(w, StringComparison.Ordinal)))
            .OrderBy(e => Rank(e, query))
            .Take(limit)
            .ToList();
    }

    static int Rank(PlaceSearchEntry entry, string query) =>
        entry.NormalizedTitle.StartsWith(query, StringComparison.Ordinal) ? 0
        : entry.NormalizedTitle.Contains(query, StringComparison.Ordinal) ? 1
        : 2;

    /// <summary>
    /// The text as it is compared: upper and lower case, full and half width, and hiragana and katakana
    /// are the same, and any run of spaces is one space.
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;

        var result = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormKC).ToLowerInvariant())
        {
            if (char.IsWhiteSpace(c))
            {
                if (result.Length > 0 && result[^1] != ' ') result.Append(' ');
            }
            else
            {
                // Katakana ァ-ヶ sit 0x60 above the same hiragana
                result.Append(c is >= 'ァ' and <= 'ヶ' ? (char)(c - 0x60) : c);
            }
        }
        return result.ToString().TrimEnd();
    }
}
