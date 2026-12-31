using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace FfMeowpeg.App.Controls;

/// <summary>
/// Arranges children left to right in equal-width columns: one column below
/// <see cref="MinColumnWidth"/>, then as many columns as fit up to <see cref="MaxColumns"/>.
/// Each column stacks independently. Opening an expander moves only the controls
/// below it in that column and never leaves a full row of empty space.
/// </summary>
public sealed partial class ResponsiveColumnsPanel : Panel
{
    private const double DefaultMinColumnWidth = 300;
    private const int DefaultMaxColumns = 3;
    private const double DefaultSpacing = 12;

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
            measuredColumnCount = 0;
            measuredColumnWidth = 0;
            return new Size(0, 0);
        }

        var width = ResolveAvailableWidth(availableSize.Width);

        if (width <= 0)
        {
            measuredColumnCount = 0;
            measuredColumnWidth = 0;
            return new Size(0, 0);
        }

        measuredColumnCount = Math.Min(children.Count, ResolveColumnCount(width));
        measuredColumnWidth = ResolveColumnWidth(width, measuredColumnCount);
        var heights = new double[measuredColumnCount];
        var spacing = NormalizeSpacing(RowSpacing);
        for (var index = 0; index < children.Count; index++)
        {
            var child = children[index];
            child.Measure(new Size(measuredColumnWidth, double.PositiveInfinity));
            var column = index % measuredColumnCount;
            heights[column] += (index >= measuredColumnCount ? spacing : 0) + child.DesiredSize.Height;
        }

        return new Size(width, heights.Max());
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (measuredColumnCount <= 0)
        {
            return finalSize;
        }

        var children = GetVisibleChildren();
        var offsets = new double[measuredColumnCount];
        var step = measuredColumnWidth + NormalizeSpacing(ColumnSpacing);
        var spacing = NormalizeSpacing(RowSpacing);
        for (var index = 0; index < children.Count; index++)
        {
            var column = index % measuredColumnCount;
            var child = children[index];
            var height = child.DesiredSize.Height;
            child.Arrange(new Rect(column * step, offsets[column], measuredColumnWidth, height));
            offsets[column] += height + spacing;
        }

        return finalSize;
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
