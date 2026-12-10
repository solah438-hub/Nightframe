using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Security.Credentials;

namespace Nightframe;

public sealed partial class MainWindow : Window
{
    private static readonly Movie[] Demo = [Movie.Bunny, Movie.Night];
    private readonly Catalog catalog = new();
    private readonly string stateDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nightframe");
    private CancellationTokenSource? catalogRequest;
    private List<Movie> watchlist = [];
    private Movie? selected;
    private Movie? featured;


    public MainWindow()
    {
        InitializeComponent();
        var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = Math.Min(1240, workArea.Width);
        var height = Math.Min(850, workArea.Height);
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
            workArea.X + (workArea.Width - width) / 2, workArea.Y + (workArea.Height - height) / 2,
            width, height));
        Root.SizeChanged += (_, args) =>
        {
            Hero.Height = Math.Clamp(args.NewSize.Height * .52, 270, 465);
            Search.Width = args.NewSize.Width < 950 ? 144 : 192;
            Navigation.MaxWidth = Math.Max(125, args.NewSize.Width - (args.NewSize.Width < 950 ? 300 : 355));
        };
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Nightframe.ico"));
        ConfigureWindowFrame();
        Directory.CreateDirectory(stateDirectory);
        catalog.Credential = new[] { Environment.GetEnvironmentVariable("TMDB_READ_TOKEN"),
            Environment.GetEnvironmentVariable("TMDB_API_KEY") }
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? ReadCredential();
        try { watchlist = JsonSerializer.Deserialize<List<Movie>>(File.ReadAllText(WatchlistFile)) ?? []; }
        catch (IOException) { }
        catch (JsonException) { }
        LoadHistory();
        LoadPreferences();
        LoadSettings();
        var initialized = false;
        Root.Loaded += async (_, _) =>
        {
            if (initialized) return;
            initialized = true;
            var args = Environment.GetCommandLineArgs();
            if (args.Length > 2 && args[1] == "--trailer-probe")
            {
                diagnosticFile = Path.GetFullPath(args[2]);
                Splash.Visibility = Visibility.Collapsed;
                await ShowMovieAsync(new Movie(671, "Harry Potter and the Philosopher’s Stone", null, null, null, "2001-11-16"));
                if (detailTrailer is null) LogProbe("TMDB did not return an embeddable trailer.");
                else
                {
                    LogProbe("Opening the TMDB trailer in WebView2.");
                    await OpenTrailerAsync(true);
                }
            }
            else if (args.Length > 2 && args[1] is "--playback-probe" or "--skip-probe" or "--failover-probe")
            {
                diagnosticFile = Path.GetFullPath(args[2]);
                if (args[1] == "--failover-probe")
                    failoverProbe = args.Length > 4 && args[4] is "different" or "extras" ? args[4] : "same";
                if (args[1] == "--skip-probe" && args.Length > 4 &&
                    Enum.TryParse<MarkerSource>(args[4], true, out var fixture) &&
                    fixture is MarkerSource.SkipDb or MarkerSource.TheIntroDb)
                {
                    probeMarkerSource = fixture;
                    SkipSource.SelectedIndex = (int)fixture;
                }
                Splash.Visibility = Visibility.Collapsed;
                await OpenPlayerAsync(args[1] == "--playback-probe" && args.Length > 4 && args[4] == "night"
                    ? Movie.Night : Movie.Bunny);
            }
            else
            {
                await RefreshCatalogCacheIfDueAsync();
                var browse = BrowseAsync();
                await Task.WhenAny(Task.WhenAll(browse, Task.Delay(800)), Task.Delay(1800));
                var animation = new DoubleAnimation { To = 0, Duration = TimeSpan.FromMilliseconds(260) };
                Storyboard.SetTarget(animation, Splash);
                Storyboard.SetTargetProperty(animation, "Opacity");
                var fade = new Storyboard { Children = { animation } };
                fade.Completed += (_, _) => Splash.Visibility = Visibility.Collapsed;
                fade.Begin();
                await browse;
                _ = CheckForUpdatesAsync();
            }
        };
        var heroTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
        heroTimer.Tick += (_, _) =>
        {
            if (settings.RotateHero && destination == Home && DetailOverlay.Visibility != Visibility.Visible &&
                CatalogView.Visibility == Visibility.Visible && CatalogView.VerticalOffset < 100 &&
                new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
                MoveHero(1);
        };
        heroTimer.Start();
        var updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(4) };
        updateTimer.Tick += async (_, _) => await CheckForUpdatesAsync();
        updateTimer.Start();
        var cacheTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        cacheTimer.Tick += async (_, _) => await RefreshCatalogCacheIfDueAsync();
        cacheTimer.Start();
        Closed += (_, _) =>
        {
            heroTimer.Stop();
            updateTimer.Stop();
            cacheTimer.Stop();
            PersistCurrentPosition();
            player?.Close();
        };
    }

    private string WatchlistFile => Path.Combine(stateDirectory, "watchlist.json");

    private static string ReadCredential()
    {
        var saved = TmdbConnection.Read();
        if (saved.Length > 0) return saved;
        try
        {
            var credential = new PasswordVault().Retrieve("Nightframe", "TMDB");
            credential.RetrievePassword();
            return credential.Password;
        }
        catch (Exception) { return ""; }
    }

    private void SetStatus(string message)
    {
        Status.Text = message;
        Status.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private CancellationToken BeginCatalogRequest()
    {
        catalogRequest?.Cancel();
        catalogRequest?.Dispose();
        catalogRequest = new CancellationTokenSource();
        return catalogRequest.Token;
    }

    private static BitmapImage Bitmap(string uri) => new(new Uri(uri));

    private void AnimateCard(Button card, double offset)
    {
        if (!MotionEnabled) return;
        var animation = new DoubleAnimation
        {
            To = offset, Duration = TimeSpan.FromMilliseconds(150),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, (TranslateTransform)card.RenderTransform);
        Storyboard.SetTargetProperty(animation, "Y");
        new Storyboard { Children = { animation } }.Begin();
    }


}
