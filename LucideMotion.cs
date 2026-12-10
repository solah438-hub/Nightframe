using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Nightframe;

public sealed class LucideMotion : DependencyObject
{
    public static readonly DependencyProperty EnabledProperty =
        DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(LucideMotion),
            new PropertyMetadata(false, OnEnabled));

    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);

    internal static string Glyph(string name) => (string)Application.Current.Resources["Icon" + name];
    private static FontFamily Font => (FontFamily)Application.Current.Resources["LucideFont"];

    internal static FontIcon Create(string name, double size = 16)
    {
        var icon = new FontIcon { Glyph = Glyph(name), FontFamily = Font, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        SetEnabled(icon, true);
        return icon;
    }

    internal static StackPanel Label(string icon, string text, double size = 16) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 7,
        Children = { Create(icon, size), new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } }
    };

    internal static void SetButton(ButtonBase button, string icon, string label)
    {
        if (button.Content is StackPanel { Children.Count: 2 } row &&
            row.Children[0] is FontIcon existing && existing.Glyph == Glyph(icon) &&
            row.Children[1] is TextBlock text && text.Text == label) return;
        button.Content = Label(icon, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
    }

    private static void OnEnabled(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not FrameworkElement icon || args.NewValue is not true) return;
        FrameworkElement? hoverTarget = null;
        void Hover(object sender, PointerRoutedEventArgs pointer)
        {
            if (pointer.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse) Play(icon);
        }
        void Attach()
        {
            if (hoverTarget is not null) return;
            hoverTarget = icon;
            for (var parent = VisualTreeHelper.GetParent(icon); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            {
                if (parent is ButtonBase or MenuFlyoutItemBase or ListViewItem)
                {
                    hoverTarget = (FrameworkElement)parent;
                    break;
                }
            }
            hoverTarget.PointerEntered += Hover;
        }
        icon.Loaded += (_, _) => Attach();
        if (icon.IsLoaded) Attach();
        icon.Unloaded += (_, _) =>
        {
            if (hoverTarget is not null) hoverTarget.PointerEntered -= Hover;
            hoverTarget = null;
        };
    }

    internal static void Play(FrameworkElement icon)
    {
        if (!icon.IsLoaded || !ControlMotion.AllowMotion || !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
        var visual = ElementCompositionPreview.GetElementVisual(icon);
        var compositor = visual.Compositor;
        var glyph = (icon as FontIcon)?.Glyph;
        var searching = glyph == Glyph("Search");
        visual.CenterPoint = searching
            ? new Vector3((float)icon.ActualWidth, (float)icon.ActualHeight, 0)
            : new Vector3((float)icon.ActualWidth / 2, (float)icon.ActualHeight / 2, 0);
        var duration = TimeSpan.FromMilliseconds(searching ? 680 : 370);
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(.32f, 0), new Vector2(.35f, 1));
        if (searching || glyph == Glyph("Settings") || glyph == Glyph("RefreshCw") || glyph == Glyph("RotateCcw"))
        {
            var rotation = compositor.CreateScalarKeyFrameAnimation();
            rotation.Duration = duration;
            rotation.InsertKeyFrame(0, 0);
            rotation.InsertKeyFrame(.28f, searching ? 17 : 29, ease);
            rotation.InsertKeyFrame(.56f, -8, ease);
            rotation.InsertKeyFrame(1, 0, ease);
            visual.StartAnimation("RotationAngleInDegrees", rotation);
            return;
        }

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.Duration = duration;
        scale.InsertKeyFrame(0, Vector3.One);
        scale.InsertKeyFrame(.35f, new Vector3(1.28f, 1.28f, 1), ease);
        scale.InsertKeyFrame(.68f, new Vector3(.96f, .96f, 1), ease);
        scale.InsertKeyFrame(1, Vector3.One, ease);
        visual.StartAnimation("Scale", scale);
    }

    internal static void UpdateTemplateIcons(Control control)
    {
        control.ApplyTemplate();
        foreach (var child in Descendants(control).OfType<FrameworkElement>().ToArray())
        {
            if (control is ComboBox && child.Name == "DropDownGlyph" &&
                VisualTreeHelper.GetParent(child) is Panel panel && !panel.Children.OfType<FontIcon>().Any(icon => icon.Name == "LucideChevron"))
            {
                child.Opacity = 0;
                var chevron = Create("ChevronDown", 15);
                chevron.Name = "LucideChevron";
                chevron.Foreground = (child as IconElement)?.Foreground ?? control.Foreground;
                chevron.HorizontalAlignment = child.HorizontalAlignment;
                chevron.Margin = child.Margin;
                Grid.SetRow(chevron, Grid.GetRow(child));
                Grid.SetColumn(chevron, Grid.GetColumn(child));
                panel.Children.Add(chevron);
            }
            else if (child is TextBlock text && text.Text is "\uE8BB" or "\uE715" or "\uE72E")
            {
                text.FontFamily = Font;
                if (text.Text == "\uE72E") text.Text = Glyph("Eye");
                SetEnabled(text, true);
            }
            else if (control is TextBox && child.Name == "DeleteButton" &&
                HasAncestor<AutoSuggestBox>(control))
            {
                child.Margin = new Thickness(0, 0, 35, 0);
            }
        }
    }

    private static bool HasAncestor<T>(DependencyObject element) where T : DependencyObject
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is T) return true;
        return false;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
