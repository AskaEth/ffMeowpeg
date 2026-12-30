using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace FfMeowpeg.App.Controls;

/// <summary>
/// Arranges children left to right in equal-width columns: one column below
/// <see cref="MinColumnWidth"/>, then as many columns as fit up to <see cref="MaxColumns"/>.
/// Rows are as tall as their tallest child.
/// </summary>
public sealed partial class ResponsiveColumnsPanel : Panel
{
    private const double DefaultMinColumnWidth = 300;
    private const int DefaultMaxColumns = 3;
    private const double DefaultSpacing = 12;

    private double measuredWidth;
    private int measuredColumnCount;
    private double measuredColumnWidth;

    public static readonly DependencyProperty MinColumnWidthProperty = DependencyProperty.Register(
        nameof(MinColumnWidth),
        typeof(double),
        typeof(ResponsiveColumnsPanel),
        new PropertyMetadata(DefaultMinColumnWidth, OnLayoutPropertyChanged));

    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.Register(
        nameof(MaxColumns),
        typeof(int),
        typeof(ResponsiveColumnsPanel),
        new PropertyMetadata(DefaultMaxColumns, OnLayoutPropertyChanged));

    public static readonly DependencyProperty ColumnSpacingProperty = DependencyProperty.Register(
        nameof(ColumnSpacing),
        typeof(double),
        typeof(ResponsiveColumnsPanel),
        new PropertyMetadata(DefaultSpacing, OnLayoutPropertyChanged));

    public static readonly DependencyProperty RowSpacingProperty = DependencyProperty.Register(
        nameof(RowSpacing),
        typeof(double),
        typeof(ResponsiveColumnsPanel),
        new PropertyMetadata(DefaultSpacing, OnLayoutPropertyChanged));

    public double MinColumnWidth
    {
        get => (double)GetValue(MinColumnWidthProperty);
        set => SetValue(MinColumnWidthProperty, value);
    }

    public int MaxColumns
    {
        get => (int)GetValue(MaxColumnsProperty);
        set => SetValue(MaxColumnsProperty, value);
    }

    public double ColumnSpacing
    {
        get => (double)GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    public double RowSpacing
    {
        get => (double)GetValue(RowSpacingProperty);
        set => SetValue(RowSpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var children = GetVisibleChildren();
        if (children.Count == 0)
        {
            measuredWidth = 0;
            measuredColumnCount = 0;
            measuredColumnWidth = 0;
            return new Size(0, 0);
        }

        var width = ResolveAvailableWidth(availableSize.Width);
        measuredWidth = width;

        if (width <= 0)
        {
            measuredColumnCount = 0;
            measuredColumnWidth = 0;
            return new Size(0, 0);
        }

        var columns = ResolveColumnCount(width);
        var columnWidth = ResolveColumnWidth(width, columns);
        measuredColumnCount = columns;
        measuredColumnWidth = columnWidth;
        var rowSpacing = NormalizeSpacing(RowSpacing);
        var totalHeight = 0.0;

        for (var rowStart = 0; rowStart < children.Count; rowStart += columns)
        {
            var rowEnd = Math.Min(rowStart + columns, children.Count);
            var rowHeight = 0.0;
            for (var index = rowStart; index < rowEnd; index++)
            {
                children[index].Measure(new Size(columnWidth, double.PositiveInfinity));
                rowHeight = Math.Max(rowHeight, children[index].DesiredSize.Height);
            }

            totalHeight += rowHeight;
            if (rowEnd < children.Count)
            {
                totalHeight += rowSpacing;
            }
        }

        return new Size(width, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = GetVisibleChildren();
        if (children.Count == 0)
        {
            return finalSize;
        }

        // Arrange reuses the width the children were measured with. Re-deriving the columns
        // from finalSize would lay children out at widths they were never measured for.
        var width = measuredWidth;
        if (!double.IsFinite(width) || width <= 0 || measuredColumnCount <= 0)
        {
            ArrangeSingleColumn(children, width > 0 && double.IsFinite(width) ? width : 0, 0);
            return finalSize;
        }

        var columns = measuredColumnCount;
        var columnWidth = measuredColumnWidth;
        var columnSpacing = NormalizeSpacing(ColumnSpacing);
        var rowSpacing = NormalizeSpacing(RowSpacing);
        var currentY = 0.0;

        for (var rowStart = 0; rowStart < children.Count; rowStart += columns)
        {
            var rowEnd = Math.Min(rowStart + columns, children.Count);
            var rowHeight = 0.0;
            for (var index = rowStart; index < rowEnd; index++)
            {
                rowHeight = Math.Max(rowHeight, children[index].DesiredSize.Height);
            }

            for (var index = rowStart; index < rowEnd; index++)
            {
                var x = (index - rowStart) * (columnWidth + columnSpacing);
                children[index].Arrange(new Rect(x, currentY, columnWidth, rowHeight));
            }

            currentY += rowHeight;
            if (rowEnd < children.Count)
            {
                currentY += rowSpacing;
            }
        }

        return finalSize;
    }

    private void ArrangeSingleColumn(List<UIElement> children, double width, double startY)
    {
        var rowSpacing = NormalizeSpacing(RowSpacing);
        var currentY = startY;
        for (var index = 0; index < children.Count; index++)
        {
            var height = children[index].DesiredSize.Height;
            children[index].Arrange(new Rect(0, currentY, width, height));
            currentY += height;
            if (index < children.Count - 1)
            {
                currentY += rowSpacing;
            }
        }
    }

    private int ResolveColumnCount(double width)
    {
        var maxColumns = Math.Max(1, MaxColumns);
        var minColumnWidth = MinColumnWidth;
        if (!double.IsFinite(minColumnWidth) || minColumnWidth <= 0)
        {
            return maxColumns;
        }

        if (width < minColumnWidth)
        {
            return 1;
        }

        var spacing = NormalizeSpacing(ColumnSpacing);
        var fit = (int)Math.Floor((width + spacing) / (minColumnWidth + spacing));
        return Math.Clamp(fit, 1, maxColumns);
    }

    private double ResolveColumnWidth(double width, int columns)
    {
        if (columns <= 1)
        {
            return width;
        }

        var spacing = NormalizeSpacing(ColumnSpacing);
        return Math.Max(0, (width - (spacing * (columns - 1))) / columns);
    }

    private double ResolveAvailableWidth(double width)
    {
        if (double.IsFinite(width))
        {
            return width > 0 ? width : 0;
        }

        return double.IsFinite(MinColumnWidth) && MinColumnWidth > 0 ? MinColumnWidth : 0;
    }

    private List<UIElement> GetVisibleChildren()
    {
        var children = new List<UIElement>(Children.Count);
        foreach (var child in Children)
        {
            if (child.Visibility != Visibility.Collapsed)
            {
                children.Add(child);
            }
        }

        return children;
    }

    private static double NormalizeSpacing(double spacing) =>
        double.IsFinite(spacing) && spacing > 0 ? spacing : 0;

    private static void OnLayoutPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((ResponsiveColumnsPanel)d).InvalidateMeasure();
}
