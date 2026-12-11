using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;

namespace Nightframe;

public sealed partial class MainWindow
{
    private static readonly Uri CharcoalBackground = new("ms-appx:///Assets/CharcoalPlaster.png");
    private string CustomBackgroundFile => Path.Combine(stateDirectory, "background.image");
    private ImageSource? customBackground;
    private bool choosingBackground;
    private ImageSource BackgroundImage => customBackground ?? new BitmapImage(CharcoalBackground);

    private async Task RestoreBackgroundAsync()
    {
        if (settings.BackgroundName.Length == 0) return;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(CustomBackgroundFile);
            var image = await ReadLocalImageAsync(file);
            if (settings.BackgroundName.Length > 0 && !choosingBackground) SetBackground(image);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
    }

    private static async Task<BitmapImage> ReadLocalImageAsync(StorageFile file)
    {
        var bitmap = new BitmapImage { DecodePixelWidth = 1920 };
        using var stream = await file.OpenReadAsync();
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }

    private void SetBackground(ImageSource? image)
    {
        customBackground = image;
        CatalogWall.Source = DetailsWall.Source = BackgroundImage;
        CatalogWall.Opacity = image is null ? .88 : .47;
        DetailsWall.Opacity = image is null ? .36 : .23;
    }

    private void AddBackgroundSettings(StackPanel panel)
    {
        panel.Children.Add(Heading("Background"));
        var preview = new Image { Source = BackgroundImage, Stretch = Stretch.UniformToFill };
        var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var choose = new Button();
        LucideMotion.SetButton(choose, "Folder", "Choose background");
        var reset = new Button { Content = "Restore charcoal plaster" };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { choose, reset } };
        panel.Children.Add(new Border
        {
            Height = 116, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(ColorOf(ActiveTheme.Canvas)),
            Child = preview
        });
        panel.Children.Add(label);
        panel.Children.Add(new ScrollViewer
        {
            Content = buttons, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled
        });

        void RefreshPreview()
        {
            preview.Source = BackgroundImage;
            label.Text = customBackground is null ? "Charcoal plaster · Home, Search and title details" : settings.BackgroundName;
            reset.IsEnabled = customBackground is not null;
        }
        RefreshPreview();
        choose.Click += async (_, _) =>
        {
            if (choosingBackground) return;
            choosingBackground = true;
            choose.IsEnabled = reset.IsEnabled = false;
            var temporary = CustomBackgroundFile + ".tmp";
            try
            {
                var file = await PickFileAsync([".png", ".jpg", ".jpeg", ".webp", ".bmp"]);
                if (file is null) return;
                // Decode the copy first so a malformed file cannot replace a working background.
                File.Copy(file.Path, temporary, true);
                var candidate = await StorageFile.GetFileFromPathAsync(temporary);
                var image = await ReadLocalImageAsync(candidate);
                File.Move(temporary, CustomBackgroundFile, true);
                settings.BackgroundName = file.Name;
                SetBackground(image);
                SaveSettings();
                RefreshPreview();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            { label.Text = "Nightframe couldn’t load that image. Choose another background."; }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                choosingBackground = false;
                choose.IsEnabled = true;
                reset.IsEnabled = customBackground is not null;
            }
        };
        reset.Click += (_, _) =>
        {
            settings.BackgroundName = "";
            SetBackground(null);
            SaveSettings();
            RefreshPreview();
        };
    }
}
