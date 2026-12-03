using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rect = Windows.Foundation.Rect;
using Size = Windows.Foundation.Size;

namespace Zerus.App;

/// <summary>
/// Search Everything's filter row: lays the filter controls out left to
/// right and wraps to another row when the panel is too narrow (like the
/// Mac's filter chips), so every filter stays visible. Collapsed controls
/// take no space; each control is centred vertically in its row.
/// </summary>
public sealed partial class SearchFilterPanel : Panel
{
    public double Spacing { get; set; } = 10;

    public double RowSpacing { get; set; } = 8;

    /// <summary>A child kept at the right edge of its row (the Mac's
    /// trailing "Reset" after a spacer).</summary>
    public UIElement? Trailing { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var rows = Rows(availableSize.Width);
        var width = rows.Count == 0 ? 0 : rows.Max(row => row.Sum(child => child.DesiredSize.Width) + Spacing * (row.Count - 1));
        var height = rows.Sum(row => row.Max(child => child.DesiredSize.Height)) + RowSpacing * Math.Max(0, rows.Count - 1);
        return new Size(double.IsInfinity(availableSize.Width) ? width : Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = 0;
        foreach (var row in Rows(finalSize.Width))
        {
            var height = row.Max(child => child.DesiredSize.Height);
            double x = 0;
            foreach (var child in row)
            {
                var size = child.DesiredSize;
                if (ReferenceEquals(child, Trailing) && ReferenceEquals(child, row[^1])) x = Math.Max(x, finalSize.Width - size.Width);
                child.Arrange(new Rect(x, y + (height - size.Height) / 2, Math.Min(size.Width, finalSize.Width), size.Height));
                x += size.Width + Spacing;
            }
            y += height + RowSpacing;
        }
        return finalSize;
    }

    private List<List<UIElement>> Rows(double width)
    {
        var rows = new List<List<UIElement>>();
        double x = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var size = child.DesiredSize;
            if (rows.Count == 0 || (x > 0 && x + size.Width > width))
            {
                rows.Add([]);
                x = 0;
            }
            rows[^1].Add(child);
            x += size.Width + Spacing;
        }
        return rows;
    }
}
