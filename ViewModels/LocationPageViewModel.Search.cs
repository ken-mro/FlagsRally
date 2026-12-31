using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlagsRally.Helpers;
using FlagsRally.Models;
using FlagsRally.Resources;
using FlagsRally.Services;

namespace FlagsRally.ViewModels;

// The map's search: the app's own places as you type, and other places (shops, addresses) when asked.
public partial class LocationPageViewModel
{
    const int MaxSearchResults = 30;

    readonly IPlaceFinder _placeFinder;
    IReadOnlyList<PlaceSearchEntry> _searchEntries = [];

    // Counts the changes of the text, so that a late answer for an earlier text is dropped.
    int _searchVersion;

    // The results are the app's own places, not yet the map's answer (nor being asked for).
    bool _showsOwnPlaces = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchText))]
    [NotifyPropertyChangedFor(nameof(HasNoSearchText))]
    [NotifyPropertyChangedFor(nameof(SearchOnMapText))]
    string _searchText = string.Empty;

    [ObservableProperty]
    IReadOnlyList<MapSearchResult> _searchResults = [];

    /// <summary>Why there are no results, or empty.</summary>
    [ObservableProperty]
    string _searchMessage = string.Empty;

    [ObservableProperty]
    bool _isSearchingMap;

    // Offered until the map has been searched for this text
    [ObservableProperty]
    bool _offersMapSearch;

    public bool HasNoSearchText => string.IsNullOrEmpty(SearchText);
    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);
    public string SearchOnMapText => string.Format(AppResources.SearchOnMap, SearchText?.Trim());

    /// <summary>Typing is over (the map is searched, a result picked or the text cleared): the page puts the keyboard away.</summary>
    public event EventHandler? TypingEnded;

    partial void OnSearchTextChanged(string value) => ShowOwnPlaces();

    private void ShowOwnPlaces()
    {
        _searchVersion++;
        _showsOwnPlaces = true;
        IsSearchingMap = false;
        OffersMapSearch = HasSearchText;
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
        // Typed while they were being read. The map's answer stays.
        if (HasSearchText && _showsOwnPlaces) ShowOwnPlaces();
    }

    [RelayCommand]
    async Task SearchMapAsync()
    {
        if (!HasSearchText || IsSearchingMap) return;

        TypingEnded?.Invoke(this, EventArgs.Empty);
        var version = _searchVersion;
        IsSearchingMap = true;
        _showsOwnPlaces = false;
        SearchMessage = string.Empty;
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
        OffersMapSearch = false;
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
