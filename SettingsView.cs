using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Security.Credentials;

namespace Nightframe;

public sealed partial class MainWindow
{
    private sealed class NightframeSettings
    {
        public bool AutoFailover { get; set; } = true;
        public bool PauseCast { get; set; } = true;
        public bool AutoTrailer { get; set; }
        public bool Motion { get; set; } = true;
        public bool RotateHero { get; set; } = true;
        public int DefaultProvider { get; set; }
        public int MarkerSource { get; set; }
        public int CaptionSize { get; set; } = 21;
        public int EpisodeLayout { get; set; }
        public HashSet<string> HiddenShelves { get; set; } = [];
    }

    private NightframeSettings settings = new();
    private bool MotionEnabled => settings.Motion && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
    private string SettingsFile => Path.Combine(stateDirectory, "settings.json");
    private string settingsReturn = Home;
    private bool settingsNeedReload;

    private void LoadSettings()
    {
        try { settings = JsonSerializer.Deserialize<NightframeSettings>(File.ReadAllText(SettingsFile)) ?? new(); }
        catch (IOException) { }
        catch (JsonException) { }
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
        settingsReturn = loadedPages.ContainsKey(destination) || destination == Library ? destination : Home;
        RememberLoadedPage();
        ClosePlayer();
        CloseDetails();
        CloseTrailer();
        BeginCatalogRequest();
        SelectDestination("Settings");
        CatalogView.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Visible;
        SettingsPage.ChangeView(null, 0, null, true);
        SettingsSections.Children.Clear();
        var close = new Button { Content = "← Back to browsing" };
        close.Click += async (_, _) => await ReturnFromSettingsAsync();
        SettingsSections.Children.Add(close);
        SettingsSections.Children.Add(new TextBlock { Text = "Settings", FontSize = 38 });
        var catalogPanel = SettingsGroup("TMDB and cache");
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
                settingsNeedReload = true;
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
                settingsNeedReload = true;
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
        catalogPanel.Children.Add(new TextBlock { Text = "Nightframe uses TMDB and is not endorsed or certified by TMDB.", TextWrapping = TextWrapping.Wrap });

        var playback = SettingsGroup("Playback");
        AddSettingToggle(playback, "Automatic provider failover", settings.AutoFailover, value => settings.AutoFailover = value);
        AddSettingToggle(playback, "Show cast when playback is paused", settings.PauseCast, value => settings.PauseCast = value);
        AddSettingToggle(playback, "Play muted previews in title details", settings.AutoTrailer, value => settings.AutoTrailer = value);
        AddSettingChoice(playback, "Default provider", ProviderNames, settings.DefaultProvider, value => settings.DefaultProvider = value);
        AddSettingChoice(playback, "Default skip marker source", ["Auto", "SkipDB", "TheIntroDB", "Off"], settings.MarkerSource,
            value => { settings.MarkerSource = value; SkipSource.SelectedIndex = value; });
        playback.Children.Add(new TextBlock { Text = "Shortcuts   Space Play/pause   ←/→ Seek   R Replay with captions   F Fullscreen   M Mini player   C Subtitles",
            TextWrapping = TextWrapping.Wrap });
        var captions = SettingsGroup("Appearance and captions");
        AddSettingToggle(captions, "Interface animations", settings.Motion, value => ControlMotion.AllowMotion = settings.Motion = value);
        AddSettingToggle(captions, "Rotate the Home banner", settings.RotateHero, value => settings.RotateHero = value);
        AddSettingChoice(captions, "Local caption size", ["Small", "Standard", "Large", "Extra large"],
            Math.Max(0, Array.IndexOf(new[] { 17, 21, 26, 32 }, settings.CaptionSize)),
            value => SubtitleText.FontSize = settings.CaptionSize = new[] { 17, 21, 26, 32 }[value]);
        AddSettingChoice(captions, "Episode layout", ["List view", "Grid view"], settings.EpisodeLayout,
            value => { settings.EpisodeLayout = value; EpisodeLayoutPicker.SelectedIndex = value; });
        var categories = SettingsGroup("Films and Series shelves");
        foreach (var (name, label) in OptionalShelves)
            AddSettingToggle(categories, label, !settings.HiddenShelves.Contains(name), value =>
            {
                if (value) settings.HiddenShelves.Remove(name);
                else settings.HiddenShelves.Add(name);
                loadedPages.Remove("Series");
                loadedPages.Remove("Films");
                settingsNeedReload = true;
            });
        AddUpdateSettings();
        FadeIn(SettingsSections, .55);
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

    private async Task ReturnFromSettingsAsync()
    {
        var destination = settingsReturn;
        if (settingsNeedReload) settingsNeedReload = false;
        await BrowseAsync(destination);
    }

    private StackPanel SettingsGroup(string title)
    {
        var group = new StackPanel { Spacing = 10, Padding = new Thickness(20), Children = { Heading(title) } };
        SettingsSections.Children.Add(new Border { CornerRadius = new CornerRadius(13), Background = ArtworkPlaceholder, Child = group });
        return group;
    }

    private void AddSettingToggle(StackPanel group, string label, bool current, Action<bool> update)
    {
        var toggle = new ToggleSwitch { Header = label, IsOn = current };
        toggle.Toggled += (_, _) => { update(toggle.IsOn); SaveSettings(); };
        group.Children.Add(toggle);
    }

    private void AddSettingChoice(StackPanel group, string label, string[] choices, int current, Action<int> update)
    {
        var field = new ComboBox { Header = label, ItemsSource = choices, SelectedIndex = Math.Clamp(current, 0, choices.Length - 1) };
        field.SelectionChanged += (_, _) => { if (field.SelectedIndex >= 0) { update(field.SelectedIndex); SaveSettings(); } };
        group.Children.Add(field);
    }
}
