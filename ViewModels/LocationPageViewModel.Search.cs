using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlagsRally.Helpers;
using FlagsRally.Models;
using FlagsRally.Resources;
using FlagsRally.Services;

namespace FlagsRally.ViewModels;

// The map's search, as you type: the app's own places, or with the switch on Map other places (shops, addresses).
public partial class LocationPageViewModel
{
    const int MaxSearchResults = 30;

    // The map is asked once typing pauses this long, not for every letter
    static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(600);

    readonly IPlaceFinder _placeFinder;
    IReadOnlyList<PlaceSearchEntry> _searchEntries = [];

    // Counts the searches, so that a late answer for an earlier text or the other side is dropped.
    int _searchVersion;

    // The search the map has been asked for; an earlier one while typing has not paused yet.
    int _askedVersion;

    /// <summary>The switch under the search box: the map (shops, addresses), or the app's own places. Kept for the next time.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SearchesOwnPlaces))]
    bool _searchesMap;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchText))]
    [NotifyPropertyChangedFor(nameof(HasNoSearchText))]
    [NotifyPropertyChangedFor(nameof(IsSearchOpen))]
    string _searchText = string.Empty;

    /// <summary>The search box has the focus. Set by the page.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearchOpen))]
    bool _isSearchFocused;

    [ObservableProperty]
    IReadOnlyList<MapSearchResult> _searchResults = [];

    /// <summary>Why there are no results, or empty.</summary>
    [ObservableProperty]
    string _searchMessage = string.Empty;

    [ObservableProperty]
    bool _isSearchingMap;

    public bool HasNoSearchText => string.IsNullOrEmpty(SearchText);
    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);
    public bool SearchesOwnPlaces => !SearchesMap;

    /// <summary>The switch and the results are shown: from entering the search box until it is left empty.</summary>
    public bool IsSearchOpen => IsSearchFocused || HasSearchText;

    /// <summary>Typing is over (the search key is pressed, a result picked or the text cleared): the page puts the keyboard away.</summary>
    public event EventHandler? TypingEnded;

    partial void OnSearchTextChanged(string value) => StartSearch(TypingPause);

    partial void OnSearchesMapChanged(bool value)
    {
        _settingsPreferences.SetSearchesMap(value);
        StartSearch(TimeSpan.Zero);
    }

    private void StartSearch(TimeSpan pause)
    {
        _searchVersion++;
        IsSearchingMap = false;
        if (HasSearchText && SearchesOwnPlaces)
        {
            ShowOwnPlaces();
            return;
        }

        SearchResults = [];
        SearchMessage = string.Empty;
        if (HasSearchText) _ = SearchMapAsync(pause);
    }

    private void ShowOwnPlaces()
    {
        SearchResults = PlaceSearch.Find(_searchEntries, SearchText, MaxSearchResults).Select(e => new MapSearchResult(e)).ToList();
        SearchMessage = SearchResults.Count == 0 ? AppResources.SearchNoStampPlaces : string.Empty;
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
        if (HasSearchText && SearchesOwnPlaces) ShowOwnPlaces();
    }

    [RelayCommand]
    void SwitchSearch(string side) => SearchesMap = side == "Map";

    // The keyboard's search key: the map is asked without waiting for the pause, or again after it failed.
    [RelayCommand]
    void SubmitSearch()
    {
        TypingEnded?.Invoke(this, EventArgs.Empty);
        var isAsked = _askedVersion == _searchVersion && (IsSearchingMap || SearchResults.Count > 0);
        if (SearchesMap && !isAsked) StartSearch(TimeSpan.Zero);
    }

    private async Task SearchMapAsync(TimeSpan pause)
    {
        var version = _searchVersion;
        IsSearchingMap = true;
        await Task.Delay(pause);
        if (version != _searchVersion) return;

        _askedVersion = version;
        IReadOnlyList<FoundPlace> found = [];
        var message = AppResources.SearchPlaceNotFound;
        try
        {
            if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
                throw new HttpRequestException(AppResources.SearchPlaceNoConnection);

            var zoom = ArrivalMap?.CameraPosition?.Zoom ?? DEFAULT_ZOOM_LEVEL;
            found = await _placeFinder.FindAsync(SearchText.Trim(), GetCurrentCameraLocation(), PlaceSearch.RadiusKm(zoom));
        }
        catch (Exception ex)
        {
            message = ConnectionFailure.IsConnectionProblem(ex)
                ? AppResources.SearchPlaceNoConnection
                : $"{ex.Message}\n{AppResources.PleaseTryAgain}";
        }
        if (version != _searchVersion) return;

        IsSearchingMap = false;
        if (found.Count == 0)
        {
            SearchMessage = message;
            return;
        }
        SearchResults = found.Select(p => new MapSearchResult(p)).ToList();
    }

    [RelayCommand]
    async Task PickSearchResultAsync(MapSearchResult result)
    {
        ClearSearch();
        _hasCenteredOnUser = true;
        if (result.Place is FoundPlace place)
        {
            await MarkPlaceAsync(new SharedPlace(place.Location, place.Name), AppResources.SearchedPlace);
        }
        else if (result.Entry?.CustomLocationKey is string key)
        {
            await ShowCustomLocationAsync(key);
        }
        else if (result.Entry?.ArrivalLocationId is int id)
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
