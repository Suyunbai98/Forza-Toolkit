using System.Windows;
using System.Windows.Controls;

namespace FH6Manager.App.Controls;

/// <summary>按行排列、每行整体居中的面板（卡片列表用）。</summary>
public sealed class CenteredWrapPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        double x = 0, y = 0, rowHeight = 0, maxWidth = 0;

        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(width, double.PositiveInfinity));
            var size = child.DesiredSize;

            if (x > 0 && x + size.Width > width)
            {
                y += rowHeight;
                x = 0;
                rowHeight = 0;
            }

            x += size.Width;
            rowHeight = Math.Max(rowHeight, size.Height);
            maxWidth = Math.Max(maxWidth, x);
        }

        return new Size(width > 0 ? width : maxWidth, y + rowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var rows = new List<List<UIElement>>();
        var rowWidths = new List<double>();
        var current = new List<UIElement>();
        double x = 0;

        foreach (UIElement child in InternalChildren)
        {
            var w = child.DesiredSize.Width;
            if (x > 0 && x + w > finalSize.Width)
            {
                rows.Add(current);
                rowWidths.Add(x);
                current = [];
                x = 0;
            }

            current.Add(child);
            x += w;
        }

        if (current.Count > 0)
        {
            rows.Add(current);
            rowWidths.Add(x);
        }

        double y = 0;
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            var startX = Math.Max(0, (finalSize.Width - rowWidths[r]) / 2);
            double rowHeight = 0;

            foreach (var child in row)
            {
                var size = child.DesiredSize;
                child.Arrange(new Rect(startX, y, size.Width, size.Height));
                startX += size.Width;
                rowHeight = Math.Max(rowHeight, size.Height);
            }

            y += rowHeight;
        }

        return finalSize;
    }
}
