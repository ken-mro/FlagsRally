using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlagsRally.Helpers;
using FlagsRally.Models;
using FlagsRally.Resources;

namespace FlagsRally.ViewModels;

// The map's search: the app's own places as you type.
public partial class LocationPageViewModel
{
    const int MaxSearchResults = 30;

    IReadOnlyList<PlaceSearchEntry> _searchEntries = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchText))]
    [NotifyPropertyChangedFor(nameof(HasNoSearchText))]
    string _searchText = string.Empty;

    [ObservableProperty]
    IReadOnlyList<MapSearchResult> _searchResults = [];

    /// <summary>Why there are no results, or empty.</summary>
    [ObservableProperty]
    string _searchMessage = string.Empty;

    public bool HasNoSearchText => string.IsNullOrEmpty(SearchText);
    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);

    /// <summary>Typing is over (a result picked or the text cleared): the page puts the keyboard away.</summary>
    public event EventHandler? TypingEnded;

    partial void OnSearchTextChanged(string value) => ShowOwnPlaces();

    private void ShowOwnPlaces()
    {
        SearchResults = PlaceSearch.Find(_searchEntries, SearchText, MaxSearchResults).Select(e => new MapSearchResult(e)).ToList();
        SearchMessage = HasSearchText && SearchResults.Count == 0 ? AppResources.SearchNoStampPlaces : string.Empty;
    }

    /// <summary>Reads the places to search; called when the search box is entered, so new ones are found too.</summary>
    public async Task LoadSearchEntriesAsync()
    {
        try
        {
            var places = await _customLocationDataRepository.GetAllCustomLocations();
            var arrivals = await _arrivalLocationRepository.GetAllArrivalLocations();
            _searchEntries = await Task.Run(() => MapSearchEntries.Build(places, arrivals));
        }
        catch (Exception ex)
        {
            await ShowErrorAsync($"{ex.Message}\n{AppResources.PleaseTryAgain}");
            return;
        }
        // Typed while they were being read
        if (HasSearchText) ShowOwnPlaces();
    }

    [RelayCommand]
    async Task PickSearchResultAsync(MapSearchResult result)
    {
        ClearSearch();
        _hasCenteredOnUser = true;
        if (result.Entry.CustomLocationKey is string key)
        {
            await ShowCustomLocationAsync(key);
        }
        else if (result.Entry.ArrivalLocationId is int id)
        {
            await ShowArrivalLocationAsync(id);
        }
    }

    [RelayCommand]
    void ClearSearch()
    {
        SearchText = string.Empty;
        TypingEnded?.Invoke(this, EventArgs.Empty);
    }
}
