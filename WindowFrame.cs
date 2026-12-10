using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Nightframe;

public sealed partial class MainWindow
{
    private ulong captionClick;
    private Windows.Foundation.Point captionPosition;

    private void ConfigureWindowFrame()
    {
        RefreshWindowFrame();
        AppWindow.Changed += (_, change) =>
        {
            if (change.DidPresenterChange || change.DidSizeChange) RefreshWindowFrame();
        };
        Activated += (_, args) => CaptionStrip.Opacity =
            args.WindowActivationState == WindowActivationState.Deactivated ? .72 : 1;
    }

    private void RefreshWindowFrame()
    {
        var fullscreen = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        var compact = AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay;
        CaptionRow.Height = new GridLength(fullscreen || compact ? 0 : 40);
        NavigationRow.Height = new GridLength(fullscreen || compact ? 0 : 62);
        CaptionStrip.Visibility = fullscreen || compact ? Visibility.Collapsed : Visibility.Visible;
        NavigationStrip.Visibility = fullscreen || compact ? Visibility.Collapsed : Visibility.Visible;
        PlayerToolbar.Visibility = fullscreen || compact ? Visibility.Collapsed : Visibility.Visible;
        PlayerActions.Visibility = fullscreen || compact ? Visibility.Collapsed : Visibility.Visible;
        ExitCompactButton.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        PlayerView.Padding = fullscreen || compact ? new Thickness(0) : new Thickness(22, 14, 22, 18);
        PlayerView.RowSpacing = fullscreen || compact ? 0 : 10;
        PlayerHost.CornerRadius = new CornerRadius(fullscreen || compact ? 0 : 12);
        if (fullscreen)
        {
            HidePauseCast();
            WakeFullscreenChrome();
            UpdateFullscreenTime();
        }
        else ResetFullscreenChrome();
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        if (presenter.HasTitleBar) presenter.SetBorderAndTitleBar(true, false);
        var maximized = presenter.State == OverlappedPresenterState.Maximized;
        MaximizeGlyph.Glyph = maximized ? "\uE923" : "\uE922";
        var label = maximized ? "Restore" : "Maximize";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MaximizeButton, label);
        ToolTipService.SetToolTip(MaximizeButton, label);
    }

    private void MinimizeClicked(object sender, RoutedEventArgs args)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.Minimize();
    }

    private void MaximizeClicked(object sender, RoutedEventArgs args) => ToggleMaximize();

    private void ToggleMaximize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        if (presenter.State == OverlappedPresenterState.Maximized) presenter.Restore();
        else presenter.Maximize();
        RefreshWindowFrame();
    }

    private void CloseWindowClicked(object sender, RoutedEventArgs args) => Close();

    private void CaptionPressed(object sender, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(CaptionGrab);
        if (!point.Properties.IsLeftButtonPressed) return;
        args.Handled = true;
        if (captionClick != 0 && point.Timestamp - captionClick < GetDoubleClickTime() * 1000UL &&
            Math.Abs(point.Position.X - captionPosition.X) < 5 && Math.Abs(point.Position.Y - captionPosition.Y) < 5)
        {
            captionClick = 0;
            ToggleMaximize();
            return;
        }

        captionClick = point.Timestamp;
        captionPosition = point.Position;
        var window = WinRT.Interop.WindowNative.GetWindowHandle(this);
        DispatcherQueue.TryEnqueue(() =>
        {
            _ = ReleaseCapture();
            const uint nonClientLeftDown = 0x00A1;
            const int caption = 2;
            _ = SendMessage(window, nonClientLeftDown, caption, 0);
        });
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();
}
