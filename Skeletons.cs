using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Nightframe;

internal enum SkeletonLayout { Home, Shelf, Search, Detail, Episodes, Player }

internal static class Skeletons
{
    public static async Task<T> WithMinimumAsync<T>(Task<T> work, CancellationToken cancellation)
    {
        await Task.WhenAll(work, Task.Delay(380, cancellation));
        return await work;
    }

    private static readonly SolidColorBrush Surface = new(Windows.UI.Color.FromArgb(255, 35, 53, 56));
    private static readonly SolidColorBrush Line = new(Windows.UI.Color.FromArgb(255, 62, 81, 82));

    public static FrameworkElement Create(SkeletonLayout layout, double heroHeight = 360, bool animate = true)
    {
        FrameworkElement element = layout switch
        {
            SkeletonLayout.Home => new StackPanel { Spacing = 24, Children = { Banner(heroHeight), Shelf() } },
            SkeletonLayout.Shelf => new StackPanel { Spacing = 24, Children = { Shelf(), Shelf() } },
            SkeletonLayout.Search => new StackPanel { Spacing = 16, Children = { Block(230, 22, true), Posters(), Posters() } },
            SkeletonLayout.Detail => new StackPanel
            {
                Padding = new Thickness(24), Spacing = 16,
                Children = { Banner(200), DetailHeader(), Block(420, 13, true), Block(320, 13, true) }
            },
            SkeletonLayout.Episodes => new StackPanel { Spacing = 10, Children = { Episode(), Episode(), Episode() } },
            _ => new Grid
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 12, 19, 20)),
                Children = { new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 11,
                    Children = { Block(56, 56), Block(112, 10, true) }
                } }
            }
        };
        element.IsHitTestVisible = false;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, "Loading");
        if (animate && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
        {
            var transition = new DoubleAnimation
            {
                From = .63, To = 1, Duration = TimeSpan.FromMilliseconds(950), AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            Storyboard.SetTarget(transition, element);
            Storyboard.SetTargetProperty(transition, "Opacity");
            var pulse = new Storyboard { Children = { transition } };
            element.Loaded += (_, _) => pulse.Begin();
            element.Unloaded += (_, _) => pulse.Stop();
        }
        return element;
    }

    private static Border Block(double width, double height, bool line = false) => new()
    {
        Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Left,
        Background = line ? Line : Surface, CornerRadius = new CornerRadius(line ? 5 : 10)
    };

    private static Grid Banner(double height)
    {
        var art = new Grid { Height = height, Background = Surface, CornerRadius = new CornerRadius(17) };
        art.Children.Add(new StackPanel
        {
            Margin = new Thickness(28), Spacing = 11, VerticalAlignment = VerticalAlignment.Bottom,
            Children = { Block(215, 27, true), Block(255, 10, true), Block(188, 10, true), Block(105, 28, true) }
        });
        return art;
    }

    private static StackPanel Shelf() => new() { Spacing = 12, Children = { Block(192, 20, true), Posters() } };

    private static ScrollViewer Posters()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        for (var i = 0; i < 8; i++)
            row.Children.Add(new StackPanel
            {
                Spacing = 8,
                Children = { Block(153, 211), Block(i % 2 == 0 ? 112 : 89, 11, true), Block(48, 9, true) }
            });
        return new ScrollViewer
        {
            Content = row, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
    }

    private static StackPanel DetailHeader() => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 15,
        Children =
        {
            Block(98, 141),
            new StackPanel { Spacing = 12, Children = { Block(192, 25, true), Block(130, 12, true), Block(112, 29, true) } }
        }
    };

    private static StackPanel Episode() => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 14,
        Children = { Block(140, 79), new StackPanel { Spacing = 9, Children = { Block(154, 15, true), Block(201, 9, true), Block(172, 9, true) } } }
    };
}
