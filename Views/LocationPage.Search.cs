using FlagsRally.ViewModels;

namespace FlagsRally.Views;

// The search box over the map and the panel its results drop down in.
public partial class LocationPage
{
    const double SearchPanelMaxHeight = 320;

    // Between the search box and the panel
    const double SearchPanelGap = 4;

    void SetUpSearch(LocationPageViewModel vm)
    {
        // On Android a scroll view keeps the greatest height it is allowed, however little is in it.
        searchContent.SizeChanged += (_, _) => searchScroll.HeightRequest = Math.Min(SearchPanelMaxHeight, searchContent.Height);
        searchBox.SizeChanged += (_, _) =>
            searchPanel.Margin = new Thickness(8, filterChips.Margin.Top + searchBox.Height + SearchPanelGap, 8, 0);
        searchEntry.Loaded += (_, _) => LetGoOfSearchFocus();
        searchEntry.HandlerChanged += (_, _) => RemoveSearchEntryFrame();
        vm.TypingEnded += (_, _) => EndTyping();
    }

    // The search box has its own frame: the system's (a border on iOS, a line under the text on Android) goes.
    void RemoveSearchEntryFrame()
    {
#if ANDROID
        if (searchEntry.Handler?.PlatformView is Android.Views.View nativeEntry) nativeEntry.Background = null;
#elif IOS
        if (searchEntry.Handler?.PlatformView is UIKit.UITextField nativeEntry) nativeEntry.BorderStyle = UIKit.UITextBorderStyle.None;
#endif
    }

    // Android gives the focus of a view that lets go of it to the first view that takes it: the search
    // entry again, opening the keyboard. The box around it takes it instead.
    void LetGoOfSearchFocus()
    {
#if ANDROID
        if ((searchEntry.Handler?.PlatformView as Android.Views.View)?.Parent is Android.Views.View box)
        {
            box.Focusable = true;
            box.FocusableInTouchMode = true;
        }
#endif
    }

    void EndTyping()
    {
        // Letting go of the focus alone leaves Android's keyboard open
        if (searchEntry.IsSoftInputShowing()) _ = searchEntry.HideSoftInputAsync(CancellationToken.None);
        searchEntry.Unfocus();
    }

    void OnSearchUnfocused(object? sender, FocusEventArgs e) => _viewModel.IsSearchFocused = false;

    async void OnSearchFocused(object? sender, FocusEventArgs e)
    {
        CloseRingController();
        _viewModel.IsSearchFocused = true;
        await _viewModel.LoadSearchEntriesAsync();
    }
}
