using FlagsRally.Helpers;
using FlagsRally.Models;
using FlagsRally.Models.CustomBoard;

namespace FlagsRallyTests.Helpers;

public class PlaceSearchTests
{
    static PlaceSearchEntry Entry(string title, params string[] texts) => new(title, "", texts);

    static string[] Titles(string? text, params PlaceSearchEntry[] entries) =>
        [.. PlaceSearch.Find(entries, text, 30).Select(e => e.Title)];

    [Theory]
    [InlineData("KINKAKU", "Kinkaku-ji")]
    [InlineData("ｋｉｎｋａｋｕ", "Kinkaku-ji")]
    [InlineData("たわー", "東京タワー")]
    [InlineData("ﾀﾜｰ", "東京タワー")]
    [InlineData("ガンダム", "がんだむ像")]
    [InlineData("ｶﾞﾝﾀﾞﾑ", "がんだむ像")]
    public void Case_width_and_kana_do_not_matter(string text, string title)
    {
        Assert.Equal([title], Titles(text, Entry("Kinkaku-ji"), Entry("東京タワー"), Entry("がんだむ像")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" 　 ")]
    public void A_blank_text_finds_nothing(string? text)
    {
        Assert.Empty(Titles(text, Entry("Kinkaku-ji")));
    }

    [Fact]
    public void Titles_starting_with_the_text_come_first_then_titles_with_it_then_other_texts()
    {
        Assert.Equal(["香取神宮", "下総香取", "鹿島神宮"],
            Titles("香取", Entry("鹿島神宮", "香取の近く"), Entry("下総香取"), Entry("香取神宮")));
    }

    [Fact]
    public void Every_word_has_to_match_in_any_of_the_texts()
    {
        var entries = new[] { Entry("氷川神社", "埼玉"), Entry("氷川神社", "東京"), Entry("浅間大社", "静岡") };

        Assert.Single(Titles("氷川　東京", entries));
        Assert.Empty(Titles("氷川 静岡", entries));
    }

    [Fact]
    public void No_more_than_the_limit()
    {
        Assert.Equal(2, PlaceSearch.Find(Enumerable.Repeat(Entry("a"), 5), "a", 2).Count);
    }

    [Theory]
    [InlineData(2, 2000)]
    [InlineData(21, 1)]
    public void The_searched_area_has_limits(double zoom, double radiusKm)
    {
        Assert.Equal(radiusKm, PlaceSearch.RadiusKm(zoom));
    }

    [Theory]
    [InlineData("Tokyo Station", "Tokyo Station")]
    [InlineData("東京駅", "東京駅")]
    [InlineData("B2F", "tullys")]
    [InlineData("１Ｆ", "tullys")]
    [InlineData("6−1", "tullys")]
    [InlineData(null, "tullys")]
    public void A_house_number_or_floor_is_not_a_name(string? feature, string name)
    {
        Assert.Equal(name, PlaceSearch.NameOf(feature, "tullys"));
    }

    [Theory]
    [InlineData("熱田神宮\n神聖な剣をご神体\nとする有名な神社", "熱田神宮")]
    [InlineData("Otemachi Sta.\n大手町", "Otemachi Sta.")]
    [InlineData("清水社(末社)", "清水社(末社)")]
    [InlineData(" \r\n  Starbucks   Coffee \r\nOpen late", "Starbucks Coffee")]
    [InlineData(" \n", null)]
    [InlineData(null, null)]
    public void The_name_on_the_map_is_its_first_line(string? name, string? expected)
    {
        Assert.Equal(expected, PlaceSearch.FirstLineOf(name));
    }

    static CustomLocation Place(string board, string code, string title) =>
        new(new CustomBoard { Name = board }, code, title, "かとりじんぐう", "千葉県", new Location(35, 140), null);

    [Fact]
    public void A_place_on_two_boards_is_found_on_each()
    {
        var entries = MapSearchEntries.Build([Place("一の宮", "1", "香取神宮"), Place("神宮", "9", "香取神宮")], []);

        Assert.Equal(["一の宮-1", "神宮-9"], PlaceSearch.Find(entries, "香取", 30).Select(e => e.CustomLocationKey));
        Assert.Equal(2, PlaceSearch.Find(entries, "カトリジングウ 千葉", 30).Count);
        Assert.Equal("一の宮-1", Assert.Single(PlaceSearch.Find(entries, "一の宮", 30)).CustomLocationKey);
    }

    [Fact]
    public void A_place_without_its_board_is_left_out()
    {
        Assert.Empty(MapSearchEntries.Build([Place("", "1", "香取神宮")], []));
    }

    [Fact]
    public void Arrivals_are_found_by_country_region_and_locality_newest_first()
    {
        var entries = MapSearchEntries.Build([],
        [
            new ArrivalLocation { Id = 1, CountryName = "Japan", AdminAreaName = "Tokyo", LocalityName = "Minato", ArrivalDate = new(2024, 1, 1) },
            new ArrivalLocation { Id = 2, CountryName = "Japan", AdminAreaName = "Kyoto", LocalityName = "", ArrivalDate = new(2025, 1, 1) },
        ]);

        Assert.Equal([2, 1], PlaceSearch.Find(entries, "japan", 30).Select(e => e.ArrivalLocationId!.Value));
        Assert.Equal("Minato, Tokyo, Japan", Assert.Single(PlaceSearch.Find(entries, "minato", 30)).Title);
    }
}
