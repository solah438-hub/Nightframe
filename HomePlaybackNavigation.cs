using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Nightframe;

public sealed partial class MainWindow
{
    private Button? homeReturnFocus;
    private bool heroPointerOver;

    private bool HeroHasKeyboardFocus()
    {
        if (FocusManager.GetFocusedElement(Root.XamlRoot) is not FrameworkElement { FocusState: FocusState.Keyboard } focused)
            return false;
        for (DependencyObject? item = focused; item is not null; item = VisualTreeHelper.GetParent(item))
            if (item == Hero) return true;
        return false;
    }

    private void HideCatalogForPlayback()
    {
        RefreshHomeMotion();
        if (destination != Home)
        {
            CatalogView.Visibility = Visibility.Collapsed;
            return;
        }
        // Keep both virtualized scroll viewers arranged while the opaque player covers Home.
        CatalogView.Opacity = 0;
        CatalogView.IsEnabled = false;
    }

    private void RestoreHomeFocus()
    {
        var origin = homeReturnFocus;
        homeReturnFocus = null;
        if (destination != Home || origin is not { IsLoaded: true }) return;
        // Focusing a partly visible poster would ordinarily scroll it fully into view.
        void KeepShelfOffset(UIElement sender, BringIntoViewRequestedEventArgs args) => args.Handled = true;
        origin.BringIntoViewRequested += KeepShelfOffset;
        origin.Focus(FocusState.Programmatic);
        if (!origin.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () => origin.BringIntoViewRequested -= KeepShelfOffset))
            origin.BringIntoViewRequested -= KeepShelfOffset;
    }
}
