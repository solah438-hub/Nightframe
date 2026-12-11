using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics.Imaging;
using Windows.UI;

namespace Nightframe;

public sealed partial class MainWindow
{
    private sealed record ThemePalette(string Name, uint Canvas, uint Panel, uint Accent, uint Ink);
    private static readonly ThemePalette[] NightframeThemes =
    [
        new("Nightframe Gold", 0x030304, 0x090909, 0xE8BC78, 0x142022),
        new("Midnight Blue", 0x030305, 0x090A0D, 0xAFC7FF, 0x14213B),
        new("Oxblood", 0x050304, 0x0C080A, 0xE7AD97, 0x321D23)
    ];

    private static Color ColorOf(uint hex) => Color.FromArgb(255, (byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);
    private ThemePalette ActiveTheme => NightframeThemes[Math.Clamp(settings.Theme, 0, NightframeThemes.Length - 1)];
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageSource, ArtworkTone> ArtworkTones = new();
    private sealed record ArtworkTone(Color Color);
    private Storyboard? ambientTransition;
    private Storyboard? ambientDrift;

    private void RefreshHomeMotion()
    {
        var active = MotionEnabled && (destination == Home || InSearchView) && Splash.Visibility != Visibility.Visible &&
            settings.ThemePromptSeen && DetailOverlay.Visibility != Visibility.Visible && playing is null;
        if (!active)
        {
            ambientDrift?.Stop();
            ambientDrift = null;
            return;
        }
        if (ambientDrift is not null) return;
        var drift = new DoubleAnimation
        {
            From = .12, To = .28, Duration = TimeSpan.FromSeconds(16),
            AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(drift, HomeLightDrift);
        Storyboard.SetTargetProperty(drift, "Opacity");
        ambientDrift = new Storyboard { Children = { drift } };
        ambientDrift.Begin();
    }

    private void ApplyTheme(int index)
    {
        settings.Theme = Math.Clamp(index, 0, NightframeThemes.Length - 1);
        var palette = ActiveTheme;
        var panel = new SolidColorBrush(ColorOf(palette.Panel));
        var accent = new SolidColorBrush(ColorOf(palette.Accent));
        Root.Background = new SolidColorBrush(ColorOf(palette.Canvas));
        var canvas = ColorOf(palette.Canvas);
        var surface = ColorOf(palette.Panel);
        HomeLightEnd.Color = HomeDriftEnd.Color = Color.FromArgb(0, canvas.R, canvas.G, canvas.B);
        DetailsLightEnd.Color = Color.FromArgb(0, surface.R, surface.G, surface.B);
        CaptionStrip.Background = NavigationStrip.Background = panel;
        SettingsRailSurface.Background = SettingsContentSurface.Background = DetailSheet.Background = panel;
        ((LinearGradientBrush)Root.Resources["DetailGradient"]).GradientStops[1].Color = ColorOf(palette.Panel);
        HeroMeta.Foreground = DetailMeta.Foreground = accent;
        SearchGlyph.Foreground = accent;
        PlaybackOptionsGlyph.Foreground = accent;
        SkipSegment.Background = accent;
        SkipSegment.Foreground = new SolidColorBrush(ColorOf(palette.Ink));
        ((SolidColorBrush)Search.Resources["TextControlBorderBrushFocused"]).Color = ColorOf(palette.Accent);
        HeroAction.Background = DetailPlay.Background = accent;
        HeroAction.Foreground = DetailPlay.Foreground = new SolidColorBrush(ColorOf(palette.Ink));
        UpdateNavigationTint();
        SetHeroAtmosphere(HeroImage.Source, animate: false);
        SetDetailAtmosphere(DetailBackdrop.Source);
    }

    private async Task OfferThemeAsync()
    {
        if (settings.ThemePromptSeen)
        {
            RefreshHomeMotion();
            return;
        }
        var choices = new RadioButtons { ItemsSource = NightframeThemes.Select(theme => theme.Name).ToArray(),
            SelectedIndex = settings.Theme };
        var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        void Preview()
        {
            swatches.Children.Clear();
            var theme = NightframeThemes[Math.Max(0, choices.SelectedIndex)];
            foreach (var color in new[] { theme.Canvas, theme.Panel, theme.Accent })
                swatches.Children.Add(new Border { Width = 70, Height = 22, CornerRadius = new CornerRadius(5),
                    Background = new SolidColorBrush(ColorOf(color)) });
        }
        choices.SelectionChanged += (_, _) => Preview();
        Preview();
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "Choose your Nightframe theme",
            Background = new SolidColorBrush(ColorOf(ActiveTheme.Panel)),
            PrimaryButtonText = "Use theme", CloseButtonText = "Skip", DefaultButton = ContentDialogButton.Primary,
            Content = new StackPanel { Spacing = 14, Children = { choices, swatches } }
        };
        var choice = await dialog.ShowAsync();
        if (catalogLifetime.IsCancellationRequested) return;
        ApplyTheme(choice == ContentDialogResult.Primary ? choices.SelectedIndex : 0);
        settings.ThemePromptSeen = true;
        SaveSettings();
        RefreshHomeMotion();
    }

    private Color AmbientFor(ImageSource? artwork, byte opacity)
    {
        var palette = ActiveTheme;
        var tone = ColorOf(palette.Accent);
        var artworkWeight = artwork is not null && ArtworkTones.TryGetValue(artwork, out var value)
            ? (value.Color.R + value.Color.G + value.Color.B) / 765d : .45;
        var strength = .032 + artworkWeight * .025;
        var canvas = ColorOf(palette.Canvas);
        return Color.FromArgb(opacity, Shade(tone.R, canvas.R), Shade(tone.G, canvas.G), Shade(tone.B, canvas.B));
        byte Shade(byte source, byte background) => (byte)(source * strength + background * (1 - strength));
    }

    private void SetHeroAtmosphere(ImageSource? artwork, bool animate)
    {
        ambientTransition?.Stop();
        var from = HomeLight.Color;
        var to = AmbientFor(artwork, 255);
        HomeLight.Color = to;
        HomeDriftColor.Color = to;
        if (!animate || !MotionEnabled || from == to) return;
        var fade = new ColorAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(820),
            EnableDependentAnimation = true, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
        Storyboard.SetTarget(fade, HomeLight);
        Storyboard.SetTargetProperty(fade, "Color");
        ambientTransition = new Storyboard { Children = { fade } };
        ambientTransition.Begin();
    }

    private void SetDetailAtmosphere(ImageSource? artwork) => DetailsLight.Color = AmbientFor(artwork, 148);

    private static async Task CacheArtworkToneAsync(ImageSource image, Windows.Storage.Streams.IRandomAccessStream stream)
    {
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            new BitmapTransform { ScaledWidth = 16, ScaledHeight = 9 }, ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.ColorManageToSRgb)).DetachPixelData();
        var red = 0;
        var green = 0;
        var blue = 0;
        var weight = 0;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var light = (pixels[i] + pixels[i + 1] + pixels[i + 2]) / 3;
            if (light is < 24 or > 228) continue;
            var saturation = 1 + Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) -
                Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2]));
            blue += pixels[i] * saturation;
            green += pixels[i + 1] * saturation;
            red += pixels[i + 2] * saturation;
            weight += saturation;
        }
        if (weight > 0)
            ArtworkTones.Add(image, new ArtworkTone(Color.FromArgb(255, (byte)(red / weight),
                (byte)(green / weight), (byte)(blue / weight))));
    }
}
