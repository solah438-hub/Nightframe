using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Nightframe;

public sealed class ControlMotion : DependencyObject
{
    internal static bool AllowMotion { get; set; } = true;

    public static readonly DependencyProperty EnabledProperty =
        DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(ControlMotion), new PropertyMetadata(false, OnEnabled));

    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);

    private static void OnEnabled(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not Control control || args.NewValue is not true) return;
        if (control is ComboBox or TextBox or PasswordBox)
            control.Loaded += (_, _) => LucideMotion.UpdateTemplateIcons(control);
        if (control is TextBox or PasswordBox)
            control.Loaded += (_, _) => MainWindow.ConfigureTextContextMenu(control);
        var action = control is ButtonBase or ToggleSwitch;
        var hover = false;
        control.PointerEntered += (_, _) =>
        {
            hover = true;
            if (action) Move(control, 1.018f, 145);
            if (control is Button button) TintButton(button, 1, 0, 170);
        };
        control.PointerExited += (_, _) =>
        {
            hover = false;
            if (action) Move(control, 1, 160);
            if (control is Button button) TintButton(button, 0, 0, 190);
        };
        if (action)
        {
            control.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) =>
            {
                Move(control, .975f, 95);
                if (control is Button button) TintButton(button, 0, 1, 105);
            }), true);
            control.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
            {
                Move(control, hover ? 1.018f : 1, 140);
                if (control is Button button) TintButton(button, hover ? 1 : 0, 0, 150);
            }), true);
            control.PointerCaptureLost += (_, _) =>
            {
                Move(control, hover ? 1.018f : 1, 135);
                if (control is Button button) TintButton(button, hover ? 1 : 0, 0, 150);
            };
        }
        else
        {
            control.GotFocus += (_, _) => Move(control, 1, 215, 1.012f);
            control.LostFocus += (_, _) => Move(control, 1, 120);
        }
        if (control is ComboBox combo)
        {
            combo.DropDownOpened += (_, _) => Move(combo, 1, 220, 1.024f);
            combo.DropDownClosed += (_, _) => Move(combo, 1, 160);
        }
        control.Unloaded += (_, _) =>
        {
            var visual = ElementCompositionPreview.GetElementVisual(control);
            visual.StopAnimation("Scale");
            visual.Scale = Vector3.One;
        };
    }

    private static void TintButton(Button button, float hover, float pressed, int milliseconds)
    {
        if (!button.IsLoaded || VisualTreeHelper.GetChildrenCount(button) == 0 ||
            VisualTreeHelper.GetChild(button, 0) is not Grid surface) return;
        var animate = AllowMotion && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        foreach (var layer in surface.Children.OfType<Border>())
        {
            if (layer.Name is not ("NightframeHoverLayer" or "NightframePressLayer")) continue;
            var opacity = button.IsEnabled ? layer.Name == "NightframeHoverLayer" ? hover : pressed : 0;
            var visual = ElementCompositionPreview.GetElementVisual(layer);
            if (!animate)
            {
                visual.StopAnimation("Opacity");
                visual.Opacity = opacity;
                continue;
            }
            var compositor = visual.Compositor;
            var animation = compositor.CreateScalarKeyFrameAnimation();
            animation.Duration = TimeSpan.FromMilliseconds(milliseconds);
            animation.InsertKeyFrame(1, opacity,
                compositor.CreateCubicBezierEasingFunction(new Vector2(.2f, .55f), new Vector2(.3f, 1)));
            visual.StartAnimation("Opacity", animation);
        }
    }

    private static void Move(FrameworkElement element, float scale, int milliseconds, float? pulse = null)
    {
        if (!element.IsLoaded || element is Control { IsEnabled: false }) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (!AllowMotion || !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
        {
            visual.StopAnimation("Scale");
            visual.Scale = Vector3.One;
            return;
        }
        visual.CenterPoint = new Vector3((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(.18f, .68f), new Vector2(.32f, 1));
        var animation = compositor.CreateVector3KeyFrameAnimation();
        animation.Duration = TimeSpan.FromMilliseconds(milliseconds);
        if (pulse is { } peak) animation.InsertKeyFrame(.43f, new Vector3(peak, peak, 1), easing);
        animation.InsertKeyFrame(1, new Vector3(scale, scale, 1), easing);
        visual.StartAnimation("Scale", animation);
    }
}
