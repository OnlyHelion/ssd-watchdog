using System.Windows;
using System.Windows.Controls;

namespace SsdWatchdog;

/// <summary>
/// Wrapping grid of equal-width columns - the WPF equivalent of the
/// prototype's CSS <c>repeat(auto-fit, minmax(264px, 1fr))</c> for the drive
/// cards (hand-check round 2, ticket #8). As many columns as fit at the
/// minimum item width, each stretching to share the row's width equally: the
/// card row therefore spans exactly the same content width as the panels
/// below it, and their right edges align at any window size (the round-1
/// fixed-width WrapPanel stopped short of the bottom row's edge). Rows wrap
/// when the columns run out; every row keeps the same column widths, and the
/// last row's cells stay left-aligned. Child margins are honoured through
/// the WPF layout contract (a child's DesiredSize carries its margin; the
/// arrange slot is offset by it - exactly as WrapPanel relies on it).
/// </summary>
public sealed class AutoFitGridPanel : Panel
{
    /// <summary>The drive card's natural width: the minimum column width.</summary>
    public const double DefaultMinItemWidth = 264;

    /// <summary>The gap between columns (and the round-1 card spacing).</summary>
    public const double DefaultItemGap = 14;

    public static readonly DependencyProperty MinItemWidthProperty = DependencyProperty.Register(
        nameof(MinItemWidth), typeof(double), typeof(AutoFitGridPanel),
        new PropertyMetadata(DefaultMinItemWidth));

    public static readonly DependencyProperty ItemGapProperty = DependencyProperty.Register(
        nameof(ItemGap), typeof(double), typeof(AutoFitGridPanel),
        new PropertyMetadata(DefaultItemGap));

    /// <summary>The minimum item width a column must offer to exist.</summary>
    public double MinItemWidth
    {
        get => (double)GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    /// <summary>The gap between columns.</summary>
    public double ItemGap
    {
        get => (double)GetValue(ItemGapProperty);
        set => SetValue(ItemGapProperty, value);
    }

    /// <summary>
    /// Column count for a row of the given width: as many
    /// <paramref name="minItemWidth"/> items as fit with the gaps included,
    /// at least one (the CSS auto-fit rule). Pure - unit-tested.
    /// </summary>
    public static int ComputeColumnCount(double width, double minItemWidth, double gap)
    {
        if (double.IsInfinity(width) || minItemWidth <= 0)
        {
            return 1;
        }

        return Math.Max(1, (int)Math.Floor((width + gap) / (minItemWidth + gap)));
    }

    /// <summary>
    /// Column width: the row's width shared equally between the columns,
    /// gaps excluded - so <c>columns * width + (columns - 1) * gap</c> spans
    /// exactly the row. Pure - unit-tested.
    /// </summary>
    public static double ComputeColumnWidth(double width, int columns, double gap)
    {
        if (columns <= 0)
        {
            return 0;
        }

        return Math.Max(0, (width - (columns - 1) * gap) / columns);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (double.IsInfinity(availableSize.Width))
        {
            // Unconstrained width (never happens inside the dashboard's
            // stretched Grid): one item per row at natural size. The panel's
            // own DesiredSize must stay finite (WPF rejects an infinite one).
            double stackedHeight = 0;
            double widest = 0;
            foreach (UIElement child in InternalChildren)
            {
                child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                stackedHeight += child.DesiredSize.Height;
                widest = Math.Max(widest, child.DesiredSize.Width);
            }

            return new Size(widest, stackedHeight);
        }

        double width = availableSize.Width;
        int columns = ComputeColumnCount(width, MinItemWidth, ItemGap);
        double columnWidth = ComputeColumnWidth(width, columns, ItemGap);

        double height = 0;
        double rowHeight = 0;
        int inRow = 0;
        foreach (UIElement child in InternalChildren)
        {
            // The framework reduces the constraint by the child's margin and
            // carries the margin in the child's DesiredSize (the WrapPanel
            // contract): hand the full column over, read the size back as-is.
            child.Measure(new Size(columnWidth, double.PositiveInfinity));
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);

            inRow++;
            if (inRow == columns)
            {
                height += rowHeight;
                rowHeight = 0;
                inRow = 0;
            }
        }

        height += rowHeight; // the last, possibly partial, row
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int count = InternalChildren.Count;
        if (count == 0)
        {
            return finalSize;
        }

        int columns = Math.Max(1, ComputeColumnCount(finalSize.Width, MinItemWidth, ItemGap));
        double columnWidth = ComputeColumnWidth(finalSize.Width, columns, ItemGap);
        int rowCount = (count + columns - 1) / columns;

        // Row heights first (DesiredSize carries each child's margin), so
        // every card in a row shares the tallest one's height.
        var rowHeights = new double[rowCount];
        for (int i = 0; i < count; i++)
        {
            int row = i / columns;
            rowHeights[row] = Math.Max(rowHeights[row], InternalChildren[i].DesiredSize.Height);
        }

        // Plain slot rects: the framework offsets each child's content by
        // its margin inside the slot and reduces the content size by it.
        double y = 0;
        for (int row = 0; row < rowCount; row++)
        {
            for (int col = 0; col < columns; col++)
            {
                int i = row * columns + col;
                if (i >= count)
                {
                    break;
                }

                double x = col * (columnWidth + ItemGap);
                InternalChildren[i].Arrange(new Rect(x, y, columnWidth, rowHeights[row]));
            }

            y += rowHeights[row];
        }

        return finalSize;
    }
}