using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Nightframe;

[assembly: AssemblyTitle("Nightframe Setup")]
[assembly: AssemblyProduct("Nightframe")]

internal static class SetupProgram
{
    internal static string Version { get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }

    [STAThread]
    private static int Main(string[] args)
    {
        // The standalone .NET Framework executable otherwise inherits legacy TLS defaults.
        System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
        var uninstall = args.Length == 2 && args[0] == "--uninstall";
        int parent = 0;
        var update = args.Length == 3 && args[0] == "--update" && int.TryParse(args[2], out parent) && parent > 0;
        return new Application().Run(new SetupWindow(uninstall, uninstall || update ? args[1] : InstallEngine.DefaultPath(), update ? parent : 0));
    }
}

internal sealed class SetupWindow : Window
{
    private static readonly Brush BackgroundBrush = BrushOf("#101719");
    private static readonly Brush TextBrush = BrushOf("#ECF2F0");
    private static readonly Brush Subtle = BrushOf("#A5B8B6");
    private static readonly Brush Gold = BrushOf("#EBC282");
    private static readonly Brush Ink = BrushOf("#152022");
    private readonly bool uninstall;
    private readonly int updateParent;
    private readonly StackPanel destinationPage;
    private readonly StackPanel credentialPage;
    private readonly Button back;
    private readonly PasswordBox credentialBox;
    private readonly TextBox destination;
    private readonly Button browse;
    private readonly Button primary;
    private readonly Button close;
    private readonly Button runtime;
    private readonly TextBlock heading;
    private readonly TextBlock status;
    private readonly CheckBox startMenu;
    private readonly CheckBox desktop;
    private readonly ProgressBar progress;
    private bool busy;
    private bool finished;
    private string installedPath;
    private string verifiedCredential;

    public SetupWindow(bool uninstall, string path, int updateParent)
    {
        this.uninstall = uninstall;
        this.updateParent = updateParent;
        Title = uninstall ? "Nightframe Maintenance" : updateParent > 0 ? "Nightframe Updater" : "Nightframe Setup";
        Icon = EmbeddedImage("Nightframe.Icon");
        Width = 860;
        Height = 524;
        var area = SystemParameters.WorkArea;
        var scale = Math.Min(1, Math.Min((area.Width - 16) / Width, (area.Height - 16) / Height));
        Width *= scale;
        Height *= scale;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        Background = BackgroundBrush;
        FontFamily = new FontFamily("Segoe UI");
        Foreground = TextBrush;

        var layout = new Grid { LayoutTransform = new ScaleTransform(scale, scale) };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(315) });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        Content = new Border { BorderBrush = BrushOf("#39494A"), BorderThickness = new Thickness(1), Child = layout };

        var rail = BuildBrandPanel();
        layout.Children.Add(rail);
        var main = new Grid { Margin = new Thickness(32, 26, 28, 26) };
        Grid.SetColumn(main, 1);
        layout.Children.Add(main);
        var body = new StackPanel { Margin = new Thickness(0, 18, 0, 100) };
        main.Children.Add(body);

        body.Children.Add(Label(uninstall ? "MAINTENANCE" : "NIGHTFRAME  " + SetupProgram.Version + "  ·  x64", 12, Gold, false));
        heading = Label(uninstall ? "Remove Nightframe" : updateParent > 0 ? "Updating Nightframe" : "Connect to TMDB", 34, TextBrush, true);
        heading.Margin = new Thickness(0, 3, 0, 8);
        body.Children.Add(heading);
        destinationPage = new StackPanel { Visibility = uninstall ? Visibility.Visible : Visibility.Collapsed };
        body.Children.Add(destinationPage);
        var tagline = Label(uninstall ? "Remove the application and its shortcuts. Your library and settings are stored separately." :
            "Choose where to install Nightframe. Setup runs for your Windows account.", 14, Subtle, false);
        tagline.Margin = new Thickness(0, 0, 0, 24);
        destinationPage.Children.Add(tagline);
        destinationPage.Children.Add(Label("Installation folder", 13, TextBrush, true));
        var folder = new Grid { Margin = new Thickness(0, 7, 0, 14) };
        folder.ColumnDefinitions.Add(new ColumnDefinition());
        folder.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        destinationPage.Children.Add(folder);
        destination = new TextBox
        {
            Text = path, IsReadOnly = uninstall, Height = 37, VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(8,0,8,0), Foreground = TextBrush, Background = BrushOf("#1B292C"),
            BorderBrush = BrushOf("#526764"), CaretBrush = Gold, FontSize = 13
        };
        folder.Children.Add(destination);
        browse = MakeButton("Browse", false);
        browse.Margin = new Thickness(8, 0, 0, 0);
        browse.Visibility = uninstall ? Visibility.Collapsed : Visibility.Visible;
        browse.Click += Browse;
        Grid.SetColumn(browse, 1);
        folder.Children.Add(browse);
        startMenu = Option("Add Start menu shortcut", true);
        desktop = Option("Add desktop shortcut", false);
        if (!uninstall)
        {
            destinationPage.Children.Add(startMenu);
            destinationPage.Children.Add(desktop);
        }

        runtime = MakeButton("Get Microsoft WebView2", false);
        runtime.Margin = new Thickness(0, 10, 0, 0);
        runtime.HorizontalAlignment = HorizontalAlignment.Left;
        runtime.Click += delegate { Process.Start("https://developer.microsoft.com/microsoft-edge/webview2/"); };
        destinationPage.Children.Add(runtime);
        var runtimeMissing = !uninstall && updateParent == 0 && !InstallEngine.HasWebView();
        runtime.Visibility = runtimeMissing ? Visibility.Visible : Visibility.Collapsed;

        credentialPage = new StackPanel { Visibility = uninstall || updateParent > 0 ? Visibility.Collapsed : Visibility.Visible };
        body.Children.Add(credentialPage);
        credentialPage.Children.Add(Label("Nightframe uses The Movie Database for its catalog, artwork and search. Verify your credential to continue.", 14, Subtle, false));
        var keyLabel = Label("TMDB API key or read access token", 13, TextBrush, true);
        keyLabel.Margin = new Thickness(0, 22, 0, 7);
        credentialPage.Children.Add(keyLabel);
        credentialBox = new PasswordBox { Height = 39, Padding = new Thickness(9, 0, 9, 0),
            VerticalContentAlignment = VerticalAlignment.Center, Foreground = TextBrush, Background = BrushOf("#1B292C"),
            BorderBrush = BrushOf("#526764"), CaretBrush = Gold, FontSize = 14 };
        System.Windows.Automation.AutomationProperties.SetLabeledBy(credentialBox, keyLabel);
        if (credentialPage.Visibility == Visibility.Visible) credentialBox.Password = TmdbConnection.Read();
        credentialPage.Children.Add(credentialBox);
        var guide = MakeButton("TMDB key guide", false);
        guide.Margin = new Thickness(0, 15, 0, 0);
        guide.HorizontalAlignment = HorizontalAlignment.Left;
        guide.Click += delegate { ShowGuide(); };
        credentialPage.Children.Add(guide);
        if (updateParent > 0)
            body.Children.Add(Label("Nightframe will reopen when the update finishes. Your library and preferences stay with your Windows account.", 14, Subtle, false));

        var footer = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        main.Children.Add(footer);
        status = Label("", 13, Subtle, false);
        status.Margin = new Thickness(0, 0, 0, 8);
        footer.Children.Add(status);
        progress = new ProgressBar
        {
            Height = 5, Minimum = 0, Maximum = 100, Foreground = Gold,
            Background = BrushOf("#2A393A"), Visibility = Visibility.Collapsed
        };
        footer.Children.Add(progress);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0) };
        footer.Children.Add(actions);
        close = MakeButton("Close", false);
        close.Margin = new Thickness(0, 0, 9, 0);
        close.IsCancel = true;
        close.Click += delegate { Close(); };
        actions.Children.Add(close);
        back = MakeButton("Back", false);
        back.Margin = new Thickness(0, 0, 9, 0);
        back.Visibility = Visibility.Collapsed;
        back.Click += delegate { ShowCredentialPage(); };
        actions.Children.Add(back);
        primary = MakeButton(uninstall ? "Remove Nightframe" : updateParent > 0 ? "Retry update" : "Verify and continue", true);
        primary.IsDefault = true;
        primary.Click += Apply;
        actions.Children.Add(primary);

        var dismiss = MakeButton("", false);
        SetButtonIcon(dismiss, "M18 6 6 18 M6 6l12 12", null);
        dismiss.Width = 32;
        dismiss.MinWidth = 32;
        dismiss.Height = 29;
        dismiss.HorizontalAlignment = HorizontalAlignment.Right;
        dismiss.VerticalAlignment = VerticalAlignment.Top;
        dismiss.Margin = new Thickness(0, 0, 0, 0);
        dismiss.ToolTip = "Close setup";
        System.Windows.Automation.AutomationProperties.SetName(dismiss, "Close setup");
        dismiss.Click += delegate { Close(); };
        main.Children.Add(dismiss);
        Closing += delegate(object sender, System.ComponentModel.CancelEventArgs args) { if (busy) args.Cancel = true; };
        Loaded += delegate
        {
            if (SystemParameters.ClientAreaAnimation)
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)));
            if (updateParent > 0) Apply(this, new RoutedEventArgs());
            else if (!uninstall) credentialBox.Focus();
        };
    }

    private Grid BuildBrandPanel()
    {
        var rail = new Grid
        {
            Background = new ImageBrush(EmbeddedImage("Nightframe.Art")) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Right }
        };
        rail.Children.Add(new Border
        {
            Background = new LinearGradientBrush(ColorOf("#4470200F"), ColorOf("#FA0B1316"), 90)
        });
        rail.MouseLeftButtonDown += delegate { if (!busy) DragMove(); };
        var copy = new StackPanel { Margin = new Thickness(26, 0, 24, 38), VerticalAlignment = VerticalAlignment.Bottom };
        var icon = new Image { Source = Icon, Width = 58, Height = 58, HorizontalAlignment = HorizontalAlignment.Left };
        copy.Children.Add(icon);
        var name = Label("Nightframe", 35, TextBrush, true);
        name.Margin = new Thickness(0, 10, 0, 2);
        copy.Children.Add(name);
        copy.Children.Add(Label(uninstall ? "Maintenance" : updateParent > 0 ? "Updater" : "Setup", 15, Gold, false));
        rail.Children.Add(copy);
        return rail;
    }

    private void Browse(object sender, RoutedEventArgs args)
    {
        using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
        {
            dialog.Description = "Choose the Nightframe installation directory";
            dialog.SelectedPath = destination.Text;
            dialog.ShowNewFolderButton = true;
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) destination.Text = dialog.SelectedPath;
        }
    }

    private async void Apply(object sender, RoutedEventArgs args)
    {
        if (busy) return;
        if (finished)
        {
            if (!uninstall)
            {
                LaunchNightframe();
            }
            Close();
            return;
        }
        if (credentialPage.Visibility == Visibility.Visible)
        {
            await VerifyCredentialAsync();
            return;
        }
        if (!uninstall && updateParent == 0 && (verifiedCredential == null || !InstallEngine.HasWebView()))
        {
            status.Text = "Install Microsoft WebView2, then try again.";
            runtime.Visibility = Visibility.Visible;
            return;
        }
        if (uninstall && !ConfirmRemoval()) return;
        busy = true;
        primary.IsEnabled = close.IsEnabled = back.IsEnabled = browse.IsEnabled = destination.IsEnabled = false;
        desktop.IsEnabled = startMenu.IsEnabled = false;
        var path = destination.Text;
        var createStart = startMenu.IsChecked == true;
        var createDesktop = desktop.IsChecked == true;
        progress.Visibility = Visibility.Visible;
        UpdateProgress(uninstall ? "Preparing removal" : "Checking the installation folder", 3);
        try
        {
            if (uninstall) await Task.Run(() => InstallEngine.Uninstall(path, true, UpdateProgress));
            else if (updateParent > 0) installedPath = await Task.Run(() => InstallEngine.Update(path, updateParent, UpdateProgress));
            else installedPath = await Task.Run(() => InstallEngine.Install(path, createStart, createDesktop, true, UpdateProgress,
                () => TmdbConnection.Save(verifiedCredential)));
            credentialBox.Clear();
            verifiedCredential = null;
            finished = true;
            back.Visibility = Visibility.Collapsed;
            heading.Text = uninstall ? "Nightframe removed" : updateParent > 0 ? "Nightframe updated" : "Nightframe is ready";
            primary.Content = uninstall ? "Done" : "Launch Nightframe";
            if (updateParent > 0)
            {
                status.Text = "Reopening Nightframe…";
                await Task.Delay(850);
                LaunchNightframe();
                busy = false;
                Close();
            }
        }
        catch (Exception ex)
        {
            status.Text = ex is System.ComponentModel.Win32Exception && !finished
                ? "Windows Credential Manager could not save the TMDB credential. Try again."
                : ex.Message;
            progress.Visibility = Visibility.Collapsed;
            browse.IsEnabled = destination.IsEnabled = !uninstall;
            desktop.IsEnabled = startMenu.IsEnabled = true;
        }
        finally
        {
            busy = false;
            close.IsEnabled = back.IsEnabled = primary.IsEnabled = true;
        }
    }

    private void LaunchNightframe()
    {
        var file = Path.Combine(installedPath, "Streamer.exe");
        Process.Start(new ProcessStartInfo(file) { WorkingDirectory = installedPath });
    }

    private async Task VerifyCredentialAsync()
    {
        verifiedCredential = null;
        var credential = TmdbConnection.Normalize(credentialBox.Password);
        busy = true;
        primary.IsEnabled = close.IsEnabled = credentialBox.IsEnabled = false;
        status.Text = "Verifying with TMDB…";
        progress.Visibility = Visibility.Visible;
        progress.IsIndeterminate = true;
        try
        {
            var error = await TmdbConnection.VerifyAsync(credential);
            if (error.Length != 0)
            {
                status.Text = error;
                return;
            }
            verifiedCredential = credential;
            credentialPage.Visibility = Visibility.Collapsed;
            destinationPage.Visibility = Visibility.Visible;
            FadeInPage(destinationPage);
            heading.Text = "Install Nightframe";
            primary.Content = "Install Nightframe";
            back.Visibility = Visibility.Visible;
            status.Text = runtime.Visibility == Visibility.Visible
                ? "TMDB verified. Install Microsoft WebView2 to continue."
                : "TMDB verified. Setup will save your credential for Nightframe.";
        }
        finally
        {
            busy = false;
            primary.IsEnabled = close.IsEnabled = credentialBox.IsEnabled = true;
            progress.IsIndeterminate = false;
            progress.Visibility = Visibility.Collapsed;
            if (verifiedCredential == null) credentialBox.Focus();
        }
    }

    private void ShowCredentialPage()
    {
        verifiedCredential = null;
        destinationPage.Visibility = Visibility.Collapsed;
        credentialPage.Visibility = Visibility.Visible;
        FadeInPage(credentialPage);
        heading.Text = "Connect to TMDB";
        primary.Content = "Verify and continue";
        back.Visibility = Visibility.Collapsed;
        status.Text = "";
        credentialBox.Focus();
    }

    private static void FadeInPage(UIElement page)
    {
        if (SystemParameters.ClientAreaAnimation)
            page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)));
    }

    private bool ConfirmRemoval()
    {
        var dialog = new Window { Owner = this, Title = "Confirm Nightframe removal", Icon = Icon, Width = 471,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            AllowsTransparency = true, Background = Brushes.Transparent, Foreground = TextBrush, FontFamily = FontFamily };
        var body = new StackPanel { Margin = new Thickness(25, 22, 25, 22) };
        dialog.Content = new Border { Background = BackgroundBrush, BorderBrush = BrushOf("#526764"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Child = body };
        body.Children.Add(Label("Remove Nightframe?", 26, TextBrush, true));
        var description = Label("This removes the application and its shortcuts. Your library and settings will stay saved.", 14, Subtle, false);
        description.Margin = new Thickness(0, 10, 0, 21);
        body.Children.Add(description);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        body.Children.Add(actions);
        var cancel = MakeButton("Cancel", false);
        cancel.Margin = new Thickness(0, 0, 9, 0);
        cancel.IsCancel = cancel.IsDefault = true;
        cancel.Click += delegate { dialog.DialogResult = false; };
        var remove = MakeButton("Remove Nightframe", true);
        remove.Click += delegate { dialog.DialogResult = true; };
        actions.Children.Add(cancel);
        actions.Children.Add(remove);
        dialog.Loaded += delegate { cancel.Focus(); FadeInPage(body); };
        return dialog.ShowDialog() == true;
    }

    private void ShowGuide()
    {
        var guide = new Window { Title = "Nightframe · TMDB key guide", Owner = this, Icon = Icon, Width = 660, Height = 580,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            Foreground = TextBrush, FontFamily = FontFamily, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
            AllowsTransparency = true, Background = Brushes.Transparent };
        var frame = new Grid();
        frame.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        frame.RowDefinitions.Add(new RowDefinition());
        frame.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        guide.Content = new Border { BorderBrush = BrushOf("#526764"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Background = BackgroundBrush, Child = frame };
        var titleBar = new DockPanel { Background = Brushes.Transparent, Margin = new Thickness(24, 14, 14, 0) };
        titleBar.MouseLeftButtonDown += delegate(object sender, System.Windows.Input.MouseButtonEventArgs args)
        {
            if (args.ChangedButton == System.Windows.Input.MouseButton.Left) guide.DragMove();
        };
        var dismiss = MakeButton("", false);
        SetButtonIcon(dismiss, "M18 6 6 18 M6 6l12 12", null);
        dismiss.Width = dismiss.MinWidth = 34;
        dismiss.Height = 32;
        dismiss.ToolTip = "Close TMDB guide";
        System.Windows.Automation.AutomationProperties.SetName(dismiss, "Close TMDB guide");
        dismiss.Click += delegate { guide.Close(); };
        DockPanel.SetDock(dismiss, Dock.Right);
        titleBar.Children.Add(dismiss);
        var titleMark = Label("NIGHTFRAME  /  SETUP GUIDE", 11, Gold, true);
        titleMark.VerticalAlignment = VerticalAlignment.Center;
        titleBar.Children.Add(titleMark);
        frame.Children.Add(titleBar);

        var copy = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        var scroll = new ScrollViewer { Content = copy, Margin = new Thickness(24, 6, 18, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.Resources.Add(typeof(ScrollBar), GuideScrollBarStyle());
        Grid.SetRow(scroll, 1);
        frame.Children.Add(scroll);
        copy.Children.Add(Label("Get your TMDB API key", 31, TextBrush, true));
        AddGuideStep(copy, "1. Create and verify a TMDB account",
            "Register with an email address, open the verification email from TMDB, then sign in.",
            "Create an account", "https://www.themoviedb.org/signup");
        AddGuideStep(copy, "2. Open the API settings",
            "Choose Settings from your profile, then open the API tab. If you already have a credential, go to step 4.",
            "Open TMDB API settings", "https://www.themoviedb.org/settings/api");
        AddGuideStep(copy, "3. Request developer access",
            "Under Request an API Key, choose Developer for personal, non-commercial use. Review the terms and complete the requested details. You can describe the application as a personal Windows movie and TV catalog.",
            "Read the TMDB getting started guide", "https://developer.themoviedb.org/docs/getting-started");
        AddGuideStep(copy, "4. Copy the credential into Nightframe",
            "Copy API Key (v3 auth) or API Read Access Token from the API page. Return to setup, paste it into the masked field and select Verify and continue. After installation, you can change it in Nightframe under Settings → TMDB and cache.",
            "Read TMDB’s authentication guide", "https://developer.themoviedb.org/docs/authentication-application");
        var done = MakeButton("Back to setup", true);
        done.Margin = new Thickness(0, 14, 24, 20);
        done.HorizontalAlignment = HorizontalAlignment.Right;
        done.IsCancel = true;
        done.Click += delegate { guide.Close(); };
        Grid.SetRow(done, 2);
        frame.Children.Add(done);
        guide.Loaded += delegate { FadeInPage(frame); };
        guide.ShowDialog();
    }

    private static Style GuideScrollBarStyle()
    {
        return (Style)System.Windows.Markup.XamlReader.Parse(@"
<Style xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" TargetType=""ScrollBar"">
    <Setter Property=""Width"" Value=""12"" />
    <Setter Property=""Margin"" Value=""2,2,1,2"" />
    <Setter Property=""Template"">
        <Setter.Value>
            <ControlTemplate TargetType=""ScrollBar"">
                <ControlTemplate.Resources>
                    <Style TargetType=""RepeatButton"">
                        <Setter Property=""Focusable"" Value=""False"" />
                        <Setter Property=""Template"">
                            <Setter.Value>
                                <ControlTemplate TargetType=""RepeatButton"">
                                    <Border Background=""Transparent"" />
                                </ControlTemplate>
                            </Setter.Value>
                        </Setter>
                    </Style>
                </ControlTemplate.Resources>
                <Border Background=""#1B292C"" CornerRadius=""6"">
                    <Track Name=""PART_Track"" Orientation=""Vertical"" IsDirectionReversed=""True"">
                        <Track.DecreaseRepeatButton>
                            <RepeatButton Command=""ScrollBar.PageUpCommand"" />
                        </Track.DecreaseRepeatButton>
                        <Track.Thumb>
                            <Thumb MinHeight=""28"">
                                <Thumb.Template>
                                    <ControlTemplate TargetType=""Thumb"">
                                        <Border Name=""Grip"" Margin=""2"" Background=""#9D835F"" CornerRadius=""5"" />
                                        <ControlTemplate.Triggers>
                                            <Trigger Property=""IsMouseOver"" Value=""True"">
                                                <Setter TargetName=""Grip"" Property=""Background"" Value=""#EBC282"" />
                                            </Trigger>
                                            <Trigger Property=""IsDragging"" Value=""True"">
                                                <Setter TargetName=""Grip"" Property=""Background"" Value=""#EBC282"" />
                                            </Trigger>
                                        </ControlTemplate.Triggers>
                                    </ControlTemplate>
                                </Thumb.Template>
                            </Thumb>
                        </Track.Thumb>
                        <Track.IncreaseRepeatButton>
                            <RepeatButton Command=""ScrollBar.PageDownCommand"" />
                        </Track.IncreaseRepeatButton>
                    </Track>
                </Border>
            </ControlTemplate>
        </Setter.Value>
    </Setter>
</Style>");
    }

    private static void AddGuideStep(StackPanel panel, string title, string description, string link, string uri)
    {
        var heading = Label(title, 15, TextBrush, true);
        heading.Margin = new Thickness(0, 16, 0, 5);
        panel.Children.Add(heading);
        panel.Children.Add(Label(description, 14, Subtle, false));
        var open = MakeButton(link, false);
        SetButtonIcon(open, "M15 3h6v6 M10 14 21 3 M21 14v5a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5", link);
        open.HorizontalAlignment = HorizontalAlignment.Left;
        open.Margin = new Thickness(0, 8, 0, 0);
        open.Click += delegate { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); };
        panel.Children.Add(open);
    }

    private void UpdateProgress(string text, double value)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => UpdateProgress(text, value)));
            return;
        }
        status.Text = text;
        if (SystemParameters.ClientAreaAnimation)
            progress.BeginAnimation(RangeBaseValueProperty, new DoubleAnimation(value, TimeSpan.FromMilliseconds(180)));
        progress.Value = value;
    }

    private static readonly DependencyProperty RangeBaseValueProperty = RangeBase.ValueProperty;

    private static CheckBox Option(string label, bool enabled)
    {
        return new CheckBox { Content = label, Foreground = TextBrush, IsChecked = enabled, Margin = new Thickness(0, 5, 0, 5), FontSize = 13 };
    }

    private static void SetButtonIcon(Button button, string data, string title)
    {
        var motion = new ScaleTransform(1, 1);
        var path = new System.Windows.Shapes.Path { Data = Geometry.Parse(data), Stroke = TextBrush,
            StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round, Stretch = Stretch.None };
        var drawing = new Grid { Width = 24, Height = 24, Children = { path } };
        var icon = new Viewbox { Child = drawing, Width = 15, Height = 15, RenderTransform = motion,
            RenderTransformOrigin = new Point(.5, .5), VerticalAlignment = VerticalAlignment.Center };
        if (title == null) button.Content = icon;
        else
        {
            var text = Label(title, 13, TextBrush, true);
            text.Margin = new Thickness(0, 0, 8, 0);
            button.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { text, icon } };
            System.Windows.Automation.AutomationProperties.SetName(button, title);
        }
        button.MouseEnter += delegate
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            var pop = new DoubleAnimationUsingKeyFrames();
            pop.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.18, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(125))));
            pop.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(310))));
            motion.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            motion.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        };
    }

    private static Button MakeButton(string title, bool accent)
    {
        var button = new Button { Content = title, MinWidth = 94, Height = 37,
            Padding = new Thickness(12, 4, 12, 4), FontWeight = FontWeights.SemiBold, Foreground = accent ? Ink : TextBrush,
            Background = accent ? Gold : BrushOf("#263538"), BorderBrush = accent ? Gold : BrushOf("#4E6263"), BorderThickness = new Thickness(1) };
        var root = new FrameworkElementFactory(typeof(Border), "Surface");
        root.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        root.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        root.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
        root.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
        root.SetBinding(Border.PaddingProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        root.AppendChild(content);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = root };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, BrushOf(accent ? "#F6D5A1" : "#364B4B"), "Surface"));
        template.Triggers.Add(hover);
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, .55, "Surface"));
        template.Triggers.Add(disabled);
        button.Template = template;
        return button;
    }

    private static TextBlock Label(string value, double size, Brush brush, bool bold)
    {
        return new TextBlock { Text = value, FontSize = size, Foreground = brush, TextWrapping = TextWrapping.Wrap,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
    }

    private static ImageSource EmbeddedImage(string name)
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
    }

    private static Color ColorOf(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }
    private static Brush BrushOf(string hex)
    {
        var brush = new SolidColorBrush(ColorOf(hex));
        brush.Freeze();
        return brush;
    }
}
