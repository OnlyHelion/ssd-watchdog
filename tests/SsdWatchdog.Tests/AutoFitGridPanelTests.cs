using System.Runtime.ExceptionServices;
using System.Windows;
using SsdWatchdog;
using Xunit;

namespace SsdWatchdog.Tests;

/// <summary>
/// Tests for the drive-card grid panel (hand-check round 2, ticket #8): the
/// CSS auto-fit semantics the card row needs - as many equal-width columns
/// as fit at the minimum item width, each stretching to share the row, so
/// the row spans the SAME content width as the panels below it (the right
/// edges align). The column math is pure; the measure/arrange pass is
/// exercised headless over fixed-size probe children (on an STA thread -
/// WPF DependencyObjects require it, and xunit's test threads are MTA).
/// </summary>
public class AutoFitGridPanelTests
{
    // ---------- the pure column math ----------

    [Fact]
    public void ColumnsFitAtTheMinimumWidthWithTheGapsIncluded()
    {
        // The default geometry: 264px-minimum cards, 14px gaps.
        Assert.Equal(4, AutoFitGridPanel.ComputeColumnCount(1170, 264, 14));
        Assert.Equal(3, AutoFitGridPanel.ComputeColumnCount(1000, 264, 14));
        Assert.Equal(2, AutoFitGridPanel.ComputeColumnCount(642, 264, 14));
        Assert.Equal(1, AutoFitGridPanel.ComputeColumnCount(500, 264, 14));
    }

    [Fact]
    public void TheColumnCountBoundaryIsExact()
    {
        // 4 columns need 4*264 + 3*14 = 1098 px exactly; one pixel less
        // drops to 3 (the CSS auto-fit rule, floor((W + gap) / (min + gap))).
        Assert.Equal(4, AutoFitGridPanel.ComputeColumnCount(1098, 264, 14));
        Assert.Equal(3, AutoFitGridPanel.ComputeColumnCount(1097, 264, 14));
        Assert.Equal(5, AutoFitGridPanel.ComputeColumnCount(1376, 264, 14)); // 5*264 + 4*14
    }

    [Fact]
    public void DegenerateWidthsStillGetOneColumn()
    {
        Assert.Equal(1, AutoFitGridPanel.ComputeColumnCount(0, 264, 14));
        Assert.Equal(1, AutoFitGridPanel.ComputeColumnCount(double.PositiveInfinity, 264, 14));
        Assert.Equal(1, AutoFitGridPanel.ComputeColumnCount(1170, 0, 14));
    }

    [Fact]
    public void ColumnsShareTheRowEquallyWithTheGapsExcluded()
    {
        // columns * width + (columns - 1) * gap == the row, exactly: the
        // row's right edge lands on the row's width (the alignment the user
        // asked for - the card row inline with the panels below).
        Assert.Equal(282, AutoFitGridPanel.ComputeColumnWidth(1170, 4, 14), precision: 10);
        Assert.Equal(4 * 282 + 3 * 14, 1170.0, precision: 10);
        Assert.Equal(314, AutoFitGridPanel.ComputeColumnWidth(642, 2, 14), precision: 10);
        Assert.Equal(0, AutoFitGridPanel.ComputeColumnWidth(1170, 0, 14));
    }

    // ---------- the measure/arrange pass (headless, STA) ----------

    /// <summary>A fixed-size probe child: records the measure constraint and the arrange size.</summary>
    private sealed class Probe : FrameworkElement
    {
        public Size Box { get; init; } = new(100, 40);

        public Size MeasuredWith { get; private set; }

        public Size ArrangedAt { get; private set; }

        protected override Size MeasureOverride(Size availableSize)
        {
            MeasuredWith = availableSize;
            return Box;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            ArrangedAt = finalSize;
            return finalSize;
        }
    }

    private static Probe Card(double width = 100, double height = 40, Thickness? margin = null)
    {
        Probe probe = new() { Box = new Size(width, height) };
        if (margin is { } thickness)
        {
            probe.Margin = thickness;
        }

        return probe;
    }

    private static AutoFitGridPanel PanelWith(params Probe[] children)
    {
        AutoFitGridPanel panel = new();
        foreach (Probe child in children)
        {
            panel.Children.Add(child);
        }

        return panel;
    }

    /// <summary>
    /// Runs the body on a dedicated STA thread (WPF DependencyObjects
    /// require STA; xunit's test threads are MTA). A body failure surfaces
    /// on the test thread with its original stack via
    /// <see cref="ExceptionDispatchInfo"/>.
    /// </summary>
    private static void OnStaThread(Action body)
    {
        Exception? failure = null;
        Thread worker = new(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        worker.Join();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    [Fact]
    public void EveryCardGetsTheSameStretchedColumnWidth()
    {
        OnStaThread(() =>
        {
            // Six cards at the default geometry: 4 columns of 282 px, two
            // rows. Every card - including the last row's pair - gets the
            // SAME width.
            Probe[] cards = [.. Enumerable.Range(0, 6).Select(_ => Card())];
            AutoFitGridPanel panel = PanelWith(cards);

            panel.Measure(new Size(1170, double.PositiveInfinity));
            Size measured = panel.DesiredSize;
            Assert.Equal(1170, measured.Width, precision: 10);
            Assert.Equal(80, measured.Height, precision: 10); // two rows of 40
            Assert.All(cards, card => Assert.Equal(282, card.MeasuredWith.Width, precision: 10));

            panel.Arrange(new Rect(0, 0, 1170, 80));
            Assert.Equal(1170, panel.RenderSize.Width, precision: 10);
            Assert.All(cards, card => Assert.Equal(282, card.ArrangedAt.Width, precision: 10));
        });
    }

    [Fact]
    public void RowsWrapWhenTheColumnsRunOut()
    {
        OnStaThread(() =>
        {
            // Five cards in a narrow row: 2 columns, rows of 2 + 2 + 1 - the
            // last row keeps the same column widths (left-aligned cells).
            Probe[] cards = [.. Enumerable.Range(0, 5).Select(_ => Card())];
            AutoFitGridPanel panel = PanelWith(cards);

            panel.Measure(new Size(700, double.PositiveInfinity));
            Size measured = panel.DesiredSize;
            Assert.Equal(700, measured.Width, precision: 10);
            Assert.Equal(120, measured.Height, precision: 10); // three rows of 40
            Assert.All(cards, card => Assert.Equal(343, card.MeasuredWith.Width, precision: 10));

            panel.Arrange(new Rect(0, 0, 700, 120));
            Assert.All(cards, card => Assert.Equal(343, card.ArrangedAt.Width, precision: 10));
        });
    }

    [Fact]
    public void RowsShareTheTallestCard()
    {
        OnStaThread(() =>
        {
            // One row of uneven cards: the row is as tall as the tallest.
            Probe lowCard = Card(height: 40);
            Probe tallCard = Card(height: 60);
            AutoFitGridPanel panel = PanelWith(lowCard, tallCard);

            panel.Measure(new Size(1170, double.PositiveInfinity));
            Assert.Equal(60, panel.DesiredSize.Height, precision: 10);

            panel.Arrange(new Rect(0, 0, 1170, 60));
            Assert.Equal(60, lowCard.ArrangedAt.Height, precision: 10);
            Assert.Equal(60, tallCard.ArrangedAt.Height, precision: 10);
        });
    }

    [Fact]
    public void MarginsArePackedAroundTheCards()
    {
        OnStaThread(() =>
        {
            // The round-2 card margin (bottom 14) packs the rows around the
            // cards; the card itself is measured and arranged without it.
            Probe margined = Card(margin: new Thickness(0, 0, 0, 14));
            AutoFitGridPanel panel = PanelWith(margined);

            panel.Measure(new Size(1170, double.PositiveInfinity));
            Assert.Equal(54, panel.DesiredSize.Height, precision: 10); // 40 + 14
            Assert.Equal(282, margined.MeasuredWith.Width, precision: 10); // no horizontal margin

            panel.Arrange(new Rect(0, 0, 1170, 54));
            Assert.Equal(40, margined.ArrangedAt.Height, precision: 10);

            // Horizontal margins come off the measured column, too.
            Probe padded = Card(margin: new Thickness(4, 2, 6, 8));
            AutoFitGridPanel paddedPanel = PanelWith(padded);
            paddedPanel.Measure(new Size(1170, double.PositiveInfinity));
            Assert.Equal(272, padded.MeasuredWith.Width, precision: 10); // 282 - (4 + 6)
        });
    }

    [Fact]
    public void AnEmptyPanelMeasuresAndArrangesToNothing()
    {
        OnStaThread(() =>
        {
            AutoFitGridPanel panel = PanelWith();
            panel.Measure(new Size(1170, double.PositiveInfinity));
            Assert.Equal(0, panel.DesiredSize.Height, precision: 10);
            panel.Arrange(new Rect(0, 0, 1170, 50));
            Assert.Equal(50, panel.RenderSize.Height, precision: 10);
        });
    }

    [Fact]
    public void UnconstrainedWidthStacksOnePerRow()
    {
        OnStaThread(() =>
        {
            // Never happens inside the dashboard (the Grid always gives a
            // finite width), but the panel must not blow up on it - and its
            // DesiredSize must stay finite (WPF rejects an infinite one).
            Probe[] cards = [.. Enumerable.Range(0, 3).Select(_ => Card())];
            AutoFitGridPanel panel = PanelWith(cards);
            panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.Equal(100, panel.DesiredSize.Width, precision: 10); // the widest card
            Assert.Equal(120, panel.DesiredSize.Height, precision: 10); // three rows of 40
        });
    }

    [Fact]
    public void TheDefaultsAreTheDriveCardsGeometry()
    {
        OnStaThread(() =>
        {
            AutoFitGridPanel panel = new();
            Assert.Equal(AutoFitGridPanel.DefaultMinItemWidth, panel.MinItemWidth, precision: 10);
            Assert.Equal(AutoFitGridPanel.DefaultItemGap, panel.ItemGap, precision: 10);
            Assert.Equal(264, panel.MinItemWidth, precision: 10);
            Assert.Equal(14, panel.ItemGap, precision: 10);
        });
    }
}