using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;

namespace Nightframe;

public sealed partial class MainWindow
{
    private void ConfigureContextMenus()
    {
        CatalogView.ContextFlyout = CatalogSurfaceMenu();
        Root.ContextRequested += ShowContextMenu;
    }

    private MenuFlyout CatalogSurfaceMenu()
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            PopulatePageMenu(menu, InSearchView);
        };
        return menu;
    }

    private void ShowContextMenu(UIElement sender, ContextRequestedEventArgs args)
    {
        if (args.OriginalSource is not DependencyObject source) return;
        MenuFlyout? menu = null;
        for (DependencyObject? current = source; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            // Title cards and text fields own their more specific menus.
            if (current is FrameworkElement { ContextFlyout: not null } or TextBox or PasswordBox) return;
            if (ReferenceEquals(current, PlayerView)) { menu = PlayerContextMenu(); break; }
            if (ReferenceEquals(current, DetailOverlay) && selected is { } title) { menu = TitleContextMenu(title, detailResume); break; }
            if (ReferenceEquals(current, SettingsPage)) { menu = SettingsContextMenu(); break; }
            if (ReferenceEquals(current, Search)) { menu = PageContextMenu(search: true); break; }
        }
        menu ??= PageContextMenu(InSearchView);
        args.Handled = true;
        if (args.TryGetPosition(Root, out var position))
            menu.ShowAt(Root, new FlyoutShowOptions { Position = position });
        else if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot) is FrameworkElement focused)
            menu.ShowAt(focused);
        else menu.ShowAt(Root);
    }

    private MenuFlyout TitleContextMenu(Movie title, WatchProgress? progress)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            menu.Items.Add(ContextItem("View details", "Info", async () => await ShowMovieAsync(title, progress)));
            if (!title.IsSeries || progress is not null)
                menu.Items.Add(ContextItem(progress is null ? "Play film" : "Resume", "Play",
                    async () => await OpenPlayerAsync(progress?.Title ?? title, progress)));
            var saved = watchlist.Any(entry => entry.TitleKey == title.TitleKey);
            menu.Items.Add(ContextItem(saved ? "Remove from My List" : "Add to My List",
                saved ? "X" : "Plus", () => ToggleWatchlist(title)));
            menu.Items.Add(ContextItem("Add to a custom list", "Plus", async () => await AddTitleToListAsync(title)));
            menu.Items.Add(ContextItem("Copy title", "Copy", () => CopyText(title.Title)));
            if (progress is not null)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                AddHistoryActions(menu, progress);
            }
            if (DetailOverlay.Visibility != Visibility.Visible) AddRefreshPage(menu);
        };
        return menu;
    }

    private MenuFlyout PageContextMenu(bool search)
    {
        var menu = new MenuFlyout();
        PopulatePageMenu(menu, search);
        return menu;
    }

    private void PopulatePageMenu(MenuFlyout menu, bool search)
    {
        AddRefreshPage(menu);
        if (destination == JellyfinPage)
        {
            if (search && Search.Text.Length != 0)
                menu.Items.Add(ContextItem("Clear search", "X", async () =>
                {
                    Search.Text = "";
                    await SubmitHeaderSearchAsync("");
                }));
            menu.Items.Add(ContextItem("Search Jellyfin", "Search", () => Search.Focus(FocusState.Programmatic)));
            menu.Items.Add(ContextItem("Open Settings", "Settings", () => SettingsClicked(SettingsButton, new RoutedEventArgs())));
            return;
        }
        if (search)
        {
            if (!string.IsNullOrWhiteSpace(Search.Text))
                menu.Items.Add(ContextItem("Clear search", "X", () => { Search.Text = ""; OpenSearchLanding(); }));
            menu.Items.Add(ContextItem("Explore collections", "LayoutDashboard", OpenSearchLanding));
            menu.Items.Add(ContextItem("Back to Home", "ArrowLeft", async () => await BrowseAsync()));
            return;
        }
        menu.Items.Add(ContextItem("Search films and series", "Search", OpenSearchLanding));
        if (destination != Library) menu.Items.Add(ContextItem("Open My Nightframe", "Folder", async () => await BrowseAsync(Library)));
        else menu.Items.Add(ContextItem("Reload cache", "RefreshCw", () => ReloadCacheClicked(ReloadCacheButton, new RoutedEventArgs())));
        menu.Items.Add(ContextItem("Open Settings", "Settings", () => SettingsClicked(SettingsButton, new RoutedEventArgs())));
    }

    private bool refreshingPage;

    private void AddRefreshPage(MenuFlyout menu)
    {
        if (refreshPage is not null)
            menu.Items.Add(ContextItem("Refresh Page", "RefreshCw", async () => await RefreshCurrentPageAsync()));
    }

    private async Task RefreshCurrentPageAsync()
    {
        if (refreshPage is not { } reload || refreshingPage) return;
        refreshingPage = true;
        try { await reload(); }
        finally { refreshingPage = false; }
    }

    private MenuFlyout SettingsContextMenu()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(ContextItem("TMDB and cache", "Folder", () => SettingsCategories.SelectedIndex = 0));
        menu.Items.Add(ContextItem("Check for updates", "RefreshCw", async () =>
        {
            SettingsCategories.SelectedIndex = SettingsCategories.Items.Count - 2;
            await CheckForUpdatesAsync();
        }));
        menu.Items.Add(ContextItem("Back to browsing", "ArrowLeft", async () => await ReturnFromSettingsAsync()));
        return menu;
    }

    private MenuFlyout PlayerContextMenu()
    {
        var menu = new MenuFlyout();
        var fullscreen = AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen;
        menu.Items.Add(ContextItem(mediaPaused ? "Play" : "Pause", mediaPaused ? "Play" : "Pause",
            () => PlayPauseClicked(PlayerView, new RoutedEventArgs())));
        menu.Items.Add(ContextItem("Back 10 seconds", "Rewind", () => SeekRelative(-10)));
        menu.Items.Add(ContextItem("Forward 10 seconds", "FastForward", () => SeekRelative(10)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(ContextItem(fullscreen ? "Exit fullscreen" : "Fullscreen", fullscreen ? "Shrink" : "Expand", ToggleFullscreen));
        menu.Items.Add(ContextItem("Playback diagnostics", "Info", () => DiagnosticsClicked(PlayerView, new RoutedEventArgs())));
        return menu;
    }

    private static void SetWebViewContextMenu(WebView2 view, CoreWebView2 core, Func<MenuFlyout> create)
    {
        core.ContextMenuRequested += (_, args) =>
        {
            args.Handled = true;
            var point = args.Location;
            view.DispatcherQueue.TryEnqueue(() =>
            {
                if (!view.IsLoaded || view.XamlRoot is not { } root) return;
                var scale = root.RasterizationScale;
                create().ShowAt(view, new FlyoutShowOptions
                {
                    Position = new Windows.Foundation.Point(point.X / scale, point.Y / scale)
                });
            });
        };
        core.Settings.AreDefaultContextMenusEnabled = true;
    }

    internal static MenuFlyoutItem ContextItem(string label, string icon, Action action)
    {
        var item = new MenuFlyoutItem { Text = label, Icon = LucideMotion.Create(icon) };
        item.Click += (_, _) => action();
        return item;
    }

    internal static void ConfigureTextContextMenu(Control input)
    {
        if (input.ContextFlyout is not null and not TextCommandBarFlyout) return;
        var menu = new MenuFlyout();
        if (input is TextBox text)
        {
            var cut = ContextItem("Cut", "X", text.CutSelectionToClipboard);
            var copy = ContextItem("Copy", "Copy", text.CopySelectionToClipboard);
            var paste = ContextItem("Paste", "Download", text.PasteFromClipboard);
            menu.Opening += (_, _) =>
            {
                cut.IsEnabled = text.SelectionLength > 0 && !text.IsReadOnly;
                copy.IsEnabled = text.SelectionLength > 0;
                paste.IsEnabled = !text.IsReadOnly;
            };
            menu.Items.Add(cut);
            menu.Items.Add(copy);
            menu.Items.Add(paste);
            menu.Items.Add(ContextItem("Select all", "Check", text.SelectAll));
            text.SelectionFlyout = menu;
        }
        else if (input is PasswordBox password)
        {
            menu.Items.Add(ContextItem("Paste", "Download", async () =>
            {
                try
                {
                    var data = Clipboard.GetContent();
                    if (data.Contains(StandardDataFormats.Text)) password.Password = await data.GetTextAsync();
                }
                catch (System.Runtime.InteropServices.COMException) { }
            }));
            menu.Items.Add(ContextItem("Select all", "Check", password.SelectAll));
        }
        input.ContextFlyout = menu;
    }

    private static void CopyText(string value)
    {
        var data = new DataPackage();
        data.SetText(value);
        try { Clipboard.SetContent(data); }
        catch (System.Runtime.InteropServices.COMException) { }
    }
}
