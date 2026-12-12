using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Nightframe;

internal sealed class PosterGrid : Panel
{
    private const double PreferredPosterWidth = 153;
    private const double ColumnGap = 12;
    private const double RowGap = 12;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : PreferredPosterWidth;
        var cell = ColumnsFor(width);
        var height = 0d;
        for (var start = 0; start < Children.Count; start += cell.Count)
        {
            var rowHeight = 0d;
            var end = Math.Min(start + cell.Count, Children.Count);
            for (var index = start; index < end; index++)
            {
                var child = Children[index];
                child.Measure(new Size(cell.Width, double.PositiveInfinity));
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            }
            if (start > 0) height += RowGap;
            height += rowHeight;
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var cell = ColumnsFor(finalSize.Width);
        var top = 0d;
        for (var start = 0; start < Children.Count; start += cell.Count)
        {
            var end = Math.Min(start + cell.Count, Children.Count);
            var rowHeight = 0d;
            for (var index = start; index < end; index++)
            {
                var child = Children[index];
                var height = child.DesiredSize.Height;
                child.Arrange(new Rect((index - start) * (cell.Width + ColumnGap), top, cell.Width, height));
                rowHeight = Math.Max(rowHeight, height);
            }
            top += rowHeight + RowGap;
        }
        return finalSize;
    }

    private static (int Count, double Width) ColumnsFor(double width)
    {
        var count = Math.Max(1, (int)Math.Round((width + ColumnGap) / (PreferredPosterWidth + ColumnGap)));
        return (count, Math.Max(0, (width - ColumnGap * (count - 1)) / count));
    }
}
