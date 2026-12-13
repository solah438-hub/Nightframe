using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Security.Credentials;

namespace Nightframe;

public sealed partial class MainWindow
{
    private sealed class NightframeSettings
    {
        public bool AutoFailover { get; set; } = true;
        public bool HorizontalPosterWheel { get; set; } = true;
        public bool IncludeJellyfinInSearch { get; set; }
        public bool AutoTrailer { get; set; }
        public bool Motion { get; set; } = true;
        public int MotionLevel { get; set; }
        public int JellyfinMovieView { get; set; }
        public int JellyfinSeriesView { get; set; }
        public int Theme { get; set; }
        public bool ThemePromptSeen { get; set; }
        public string BackgroundName { get; set; } = "";
        public bool RotateHero { get; set; } = true;
        public int DefaultProvider { get; set; } = VidRiftProvider;
        public bool PlaybackDefaultMigrated { get; set; }
        public int MarkerSource { get; set; }
        public int CaptionSize { get; set; } = 21;
        public int EpisodeLayout { get; set; }
        public string Ffmpeg { get; set; } = "";
        public string YtDlp { get; set; } = "";
        public string DownloadFolder { get; set; } = "";
        public string Ffsubsync { get; set; } = "";
        public HashSet<string> HiddenShelves { get; set; } = [];
    }

    private NightframeSettings settings = new();
    private bool MotionEnabled => settings.Motion && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
    private bool FullMotion => MotionEnabled && settings.MotionLevel == 0;
    private string SettingsFile => Path.Combine(stateDirectory, "settings.json");
    private string settingsReturn = Home;
    private FrameworkElement? activeSettingsPanel;

    private void LoadSettings()
    {
        try { settings = JsonSerializer.Deserialize<NightframeSettings>(File.ReadAllText(SettingsFile)) ?? new(); }
        catch (IOException) { }
        catch (JsonException) { }
        if (!settings.PlaybackDefaultMigrated)
        {
            settings.DefaultProvider = VidRiftProvider;
            settings.PlaybackDefaultMigrated = true;
            SaveSettings();
        }
        SkipSource.SelectedIndex = Math.Clamp(settings.MarkerSource, 0, 3);
        SubtitleText.FontSize = Math.Clamp(settings.CaptionSize, 16, 32);
        EpisodeLayoutPicker.SelectedIndex = Math.Clamp(settings.EpisodeLayout, 0, 1);
        ControlMotion.AllowMotion = settings.Motion;
    }

    private void SaveSettings()
    {
        try
        {
            File.WriteAllText(SettingsFile + ".tmp", JsonSerializer.Serialize(settings));
            File.Move(SettingsFile + ".tmp", SettingsFile, true);
        }
        catch (IOException) { }
    }

    private void SettingsClicked(object sender, RoutedEventArgs args)
    {
        if (SettingsPage.Visibility == Visibility.Visible) return;
        searchTransition++;
        searchExit?.Stop();
        settingsReturn = loadedPages.ContainsKey(destination) || destination is Library or PersonalPage or JellyfinPage ? destination : Home;
        RememberLoadedPage();
        ClosePlayer();
        CloseDetails();
        CloseTrailer();
        BeginCatalogRequest();
        SelectDestination("Settings");
        CatalogView.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Visible;
        activeSettingsPanel = null;
        SettingsCategories.Items.Clear();
        SettingsSections.Children.Clear();
        var catalogPanel = SettingsGroup("TMDB and cache", "TMDB & cache", "Folder");
        var key = new PasswordBox { Header = "TMDB API key or read access token", Password = catalog.Credential, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var save = new Button { Content = "Save TMDB credential" };
        save.Click += async (_, _) =>
        {
            var credential = TmdbConnection.Normalize(key.Password);
            save.IsEnabled = key.IsEnabled = false;
            try
            {
                if (credential.Length > 0)
                {
                    status.Text = "Verifying with TMDB…";
                    var error = await TmdbConnection.VerifyAsync(credential);
                    if (error.Length > 0) { status.Text = error; return; }
                }
                TmdbConnection.Save(credential);
                RemoveLegacyTmdbCredential();
                catalog.Credential = key.Password = credential;
                loadedPages.Clear();
                savedCatalogPages.Clear();
                status.Text = catalog.IsConnected ? "TMDB credential saved." : "TMDB disconnected.";
            }
            catch (System.ComponentModel.Win32Exception) { status.Text = "Windows Credential Manager could not save this change."; }
            finally { save.IsEnabled = key.IsEnabled = true; }
        };
        var cache = new Button { Content = "Reload Cache" };
        cache.Click += async (_, _) =>
        {
            cache.IsEnabled = false;
            try
            {
                await NightframeCache.ReloadAsync();
                loadedPages.Clear();
                savedCatalogPages.Clear();
                status.Text = "Catalog data and artwork will refresh as you browse.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status.Text = "Cache refresh failed."; }
            finally { cache.IsEnabled = true; }
        };
        catalogPanel.Children.Add(key);
        catalogPanel.Children.Add(save);
        catalogPanel.Children.Add(cache);
        catalogPanel.Children.Add(status);
        catalogPanel.Children.Add(new HyperlinkButton { Content = "TMDB API settings", NavigateUri = new Uri("https://www.themoviedb.org/settings/api") });
        catalogPanel.Children.Add(new TextBlock { Text = "This product uses the TMDB API but is not endorsed or certified by TMDB.", TextWrapping = TextWrapping.Wrap });

        var playback = SettingsGroup("Playback", "Playback", "Play");
        AddSettingToggle(playback, "Automatic provider failover", settings.AutoFailover, value => settings.AutoFailover = value);
        AddSettingToggle(playback, "Play muted previews in title details", settings.AutoTrailer, value => settings.AutoTrailer = value);
        AddSettingChoice(playback, "Default provider", ProviderNames, settings.DefaultProvider, value => settings.DefaultProvider = value);
        AddSettingChoice(playback, "Default skip marker source", ["Auto", "SkipDB", "TheIntroDB", "Off"], settings.MarkerSource,
            value => { settings.MarkerSource = value; SkipSource.SelectedIndex = value; });
        playback.Children.Add(new TextBlock { Text = "Shortcuts   Space Play/pause   ←/→ Seek   R Replay with captions   F Fullscreen   M Mini player   C Subtitles",
            TextWrapping = TextWrapping.Wrap });
        var captions = SettingsGroup("Appearance and captions", "Appearance", "Palette");
        AddSettingChoice(captions, "Theme", NightframeThemes.Select(theme => theme.Name).ToArray(), settings.Theme, ApplyTheme);
        AddBackgroundSettings(captions);
        AddSettingChoice(captions, "Interface animations", ["Full", "Subtle", "Off"], settings.Motion ? settings.MotionLevel : 2, value =>
        {
            settings.MotionLevel = value;
            settings.Motion = value != 2;
            ControlMotion.AllowMotion = MotionEnabled;
            RefreshHomeMotion();
        });
        AddSettingToggle(captions, "Rotate the Home banner", settings.RotateHero, value => settings.RotateHero = value);
        AddSettingToggle(captions, "Scroll poster rows with the mouse wheel", settings.HorizontalPosterWheel,
            value => settings.HorizontalPosterWheel = value);
        AddSettingChoice(captions, "Local caption size", ["Small", "Standard", "Large", "Extra large"],
            Math.Max(0, Array.IndexOf(new[] { 17, 21, 26, 32 }, settings.CaptionSize)),
            value => SubtitleText.FontSize = settings.CaptionSize = new[] { 17, 21, 26, 32 }[value]);
        AddSettingChoice(captions, "Episode layout", ["List view", "Grid view"], settings.EpisodeLayout,
            value => { settings.EpisodeLayout = value; EpisodeLayoutPicker.SelectedIndex = value; });
        var categories = SettingsGroup("Films and Series shelves", "Catalog shelves", "LayoutDashboard");
        foreach (var (name, label) in OptionalShelves)
            AddSettingToggle(categories, label, !settings.HiddenShelves.Contains(name), value =>
            {
                if (value) settings.HiddenShelves.Remove(name);
                else settings.HiddenShelves.Add(name);
                loadedPages.Remove("Series");
                loadedPages.Remove("Films");
            });
        AddUpdateSettings();
        AddPersonalMediaSettings();
        UpdateSettingsLayout(SettingsPage.ActualWidth);
        SettingsCategories.SelectedIndex = 0;
        FadeIn(SettingsPage, .65);
    }

    private static void RemoveLegacyTmdbCredential()
    {
        try
        {
            var vault = new PasswordVault();
            vault.Remove(vault.Retrieve("Nightframe", "TMDB"));
        }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x80070490)) { }
    }

    private async void SettingsBackClicked(object sender, RoutedEventArgs args) => await ReturnFromSettingsAsync();

    private Task ReturnFromSettingsAsync() => BrowseAsync(settingsReturn);

    private void SettingsSizeChanged(object sender, SizeChangedEventArgs args) => UpdateSettingsLayout(args.NewSize.Width);

    private void UpdateSettingsLayout(double width)
    {
        var compact = width is > 0 and < 670;
        SettingsCategoryColumn.Width = new GridLength(compact ? 73 : 232);
        SettingsPage.Padding = compact ? new Thickness(10, 14, 10, 14) : new Thickness(24, 20, 24, 20);
        SettingsPage.ColumnSpacing = compact ? 10 : 18;
        SettingsSections.Padding = compact ? new Thickness(16, 20, 16, 26) : new Thickness(30, 26, 30, 36);
        SettingsHeading.Visibility = SettingsBackLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        foreach (var item in SettingsCategories.Items.OfType<ListViewItem>())
        {
            if (item.Content is not StackPanel row) continue;
            row.Children[1].Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void SettingsCategoryChanged(object sender, SelectionChangedEventArgs args)
    {
        if (SettingsCategories.SelectedItem is not ListViewItem { Tag: FrameworkElement panel }) return;
        if (activeSettingsPanel is not null) activeSettingsPanel.Visibility = Visibility.Collapsed;
        activeSettingsPanel = panel;
        panel.Visibility = Visibility.Visible;
        SettingsScroll.UpdateLayout();
        SettingsScroll.ChangeView(null, 0, null, true);
        FadeIn(panel, .35);
    }

    private StackPanel SettingsGroup(string title, string navigationLabel, string iconName)
    {
        var heading = new TextBlock { Text = title, FontSize = 31, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontFamily = (FontFamily)Application.Current.Resources["DisplayFont"], TextWrapping = TextWrapping.Wrap };
        heading.Margin = new Thickness(0, 0, 0, 8);
        var group = new StackPanel { Spacing = 10, Visibility = Visibility.Collapsed, Children = { heading } };
        SettingsSections.Children.Add(group);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10,
            Children =
            {
                LucideMotion.Create(iconName),
                new TextBlock { Text = navigationLabel, FontSize = 14, VerticalAlignment = VerticalAlignment.Center }
            } };
        var item = new ListViewItem { Tag = group, Content = row, Margin = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(10, 10, 8, 10), MinHeight = 44 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, navigationLabel);
        ToolTipService.SetToolTip(item, navigationLabel);
        SettingsCategories.Items.Add(item);
        return group;
    }

    private void AddSettingToggle(StackPanel group, string label, bool current, Action<bool> update)
    {
        var toggle = new ToggleSwitch { IsOn = current, OnContent = null, OffContent = null, MinWidth = 0 };
        toggle.Toggled += (_, _) => { update(toggle.IsOn); SaveSettings(); };
        AddSettingRow(group, label, toggle);
    }

    private void AddSettingChoice(StackPanel group, string label, string[] choices, int current, Action<int> update)
    {
        var field = new ComboBox { MinWidth = 116, ItemsSource = choices, SelectedIndex = Math.Clamp(current, 0, choices.Length - 1) };
        field.SelectionChanged += (_, _) => { if (field.SelectedIndex >= 0) { update(field.SelectedIndex); SaveSettings(); } };
        AddSettingRow(group, label, field);
    }

    private static void AddSettingRow(StackPanel group, string label, Control control)
    {
        var row = new Grid { ColumnSpacing = 16 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center });
        control.VerticalAlignment = VerticalAlignment.Center;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control, label);
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        group.Children.Add(new Border { Child = row, Padding = new Thickness(16, 9, 16, 9), MinHeight = 53,
            Background = new SolidColorBrush(ColorOf(0x111112)),
            CornerRadius = new CornerRadius(8) });
    }
}
