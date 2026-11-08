// Shared chart controls (decision Q8: custom controls in Pencil2.UI, no new NuGet
// package). Lightweight FrameworkElement renderers used by the staff performance
// page: horizontal bars, doughnut, grouped vertical bars and a 5-axis radar.
// RTL-friendly: bar charts draw labels on the right and grow leftwards.
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Pencil2.UI.Controls;

/// <summary>One labelled value for bar/doughnut charts.</summary>
public sealed record ChartPoint(string Label, double Value);

/// <summary>One named series of values for the grouped bar chart.</summary>
public sealed record ChartSeries(string Name, IReadOnlyList<double> Values);

internal static class ChartPalette
{
    private static readonly string[] Keys =
    [
        "Pencil.Primary",
        "Pencil.Secondary",
        "Pencil.Info",
        "Pencil.Success",
        "Pencil.Warning",
        "Pencil.Danger",
        "Pencil.PrimaryLight",
        "Pencil.PrimaryDark",
    ];

    public static Brush Brush(FrameworkElement owner, int index) =>
        owner.TryFindResource(Keys[index % Keys.Length]) as Brush ?? Brushes.SteelBlue;

    public static Brush Muted(FrameworkElement owner) =>
        owner.TryFindResource("Pencil.TextMuted") as Brush ?? Brushes.DimGray;

    public static Brush Border(FrameworkElement owner) =>
        owner.TryFindResource("Pencil.Border") as Brush ?? Brushes.LightGray;

    public static Brush Surface(FrameworkElement owner) =>
        owner.TryFindResource("Pencil.SurfaceAlt") as Brush ?? Brushes.WhiteSmoke;

    public static Brush BorderPen(FrameworkElement owner) => Border(owner);

    public static double Dpi(FrameworkElement owner) =>
        VisualTreeHelper.GetDpi(owner).PixelsPerDip;

    public static double TextWidth(string text, double fontSize, FrameworkElement owner) =>
        new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.RightToLeft,
            new Typeface("Segoe UI"),
            fontSize,
            Muted(owner),
            Dpi(owner)).Width;
}

/// <summary>Horizontal labelled bars (largest first when the caller sorts the data).</summary>
public class BarChart : FrameworkElement
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable<ChartPoint>), typeof(BarChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaxValueProperty = DependencyProperty.Register(
        nameof(MaxValue), typeof(double), typeof(BarChart),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ValueFormatProperty = DependencyProperty.Register(
        nameof(ValueFormat), typeof(string), typeof(BarChart),
        new FrameworkPropertyMetadata("0.#", FrameworkPropertyMetadataOptions.AffectsRender));

    public IEnumerable<ChartPoint>? ItemsSource
    {
        get => (IEnumerable<ChartPoint>?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public double MaxValue
    {
        get => (double)GetValue(MaxValueProperty);
        set => SetValue(MaxValueProperty, value);
    }

    public string ValueFormat
    {
        get => (string)GetValue(ValueFormatProperty);
        set => SetValue(ValueFormatProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = ItemsSource?.Count() ?? 0;
        double height = Math.Max(120, count * 28);
        double width = double.IsInfinity(availableSize.Width) ? 320 : availableSize.Width;
        return new Size(width, height);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        List<ChartPoint> points = ItemsSource?.ToList() ?? [];
        if (points.Count == 0)
        {
            return;
        }

        double width = ActualWidth;
        double rowHeight = Math.Min(28, ActualHeight / points.Count);
        double max = double.IsNaN(MaxValue) || MaxValue <= 0
            ? Math.Max(1, points.Max(point => point.Value))
            : MaxValue;
        double labelWidth = Math.Min(120, width * 0.34);
        double valueWidth = 52;
        double barLeft = 8 + valueWidth;
        double barWidth = Math.Max(10, width - labelWidth - barLeft - 8);
        double pixels = ChartPalette.Dpi(this);
        Typeface typeface = new("Segoe UI");

        for (int i = 0; i < points.Count; i++)
        {
            ChartPoint point = points[i];
            double top = i * rowHeight;
            double centerY = top + (rowHeight / 2);
            var label = new FormattedText(
                point.Label, CultureInfo.CurrentUICulture, FlowDirection.RightToLeft, typeface,
                11.5, ChartPalette.Muted(this), pixels)
            {
                MaxTextWidth = Math.Max(10, labelWidth - 8),
                Trimming = TextTrimming.CharacterEllipsis,
                TextAlignment = TextAlignment.Right,
            };
            drawingContext.DrawText(label, new Point(width - labelWidth, centerY - (label.Height / 2)));

            double ratio = Math.Clamp(point.Value / max, 0, 1);
            double barHeight = Math.Max(6, rowHeight - 10);
            drawingContext.DrawRectangle(
                ChartPalette.Surface(this), null,
                new Rect(barLeft, centerY - (barHeight / 2), barWidth, barHeight));
            drawingContext.DrawRectangle(
                ChartPalette.Brush(this, i), null,
                new Rect(barLeft, centerY - (barHeight / 2), barWidth * ratio, barHeight));

            var value = new FormattedText(
                point.Value.ToString(ValueFormat, CultureInfo.InvariantCulture),
                CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 11,
                ChartPalette.Muted(this), pixels)
            {
                MaxTextWidth = valueWidth,
                TextAlignment = TextAlignment.Left,
            };
            drawingContext.DrawText(value, new Point(4, centerY - (value.Height / 2)));
        }
    }
}

/// <summary>Doughnut with a total in the middle; legend is rendered by the page.</summary>
public class DoughnutChart : FrameworkElement
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable<ChartPoint>), typeof(DoughnutChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IEnumerable<ChartPoint>? ItemsSource
    {
        get => (IEnumerable<ChartPoint>?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 200 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 180 : availableSize.Height);

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        List<ChartPoint> points = ItemsSource?.Where(point => point.Value > 0).ToList() ?? [];
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 20)
        {
            return;
        }

        Point center = new(ActualWidth / 2, ActualHeight / 2);
        double outer = (size / 2) - 8;
        double inner = outer * 0.62;
        double total = points.Sum(point => point.Value);

        if (total <= 0)
        {
            drawingContext.DrawEllipse(null, new Pen(ChartPalette.Border(this), 1), center, outer, outer);
            return;
        }

        double angle = -90;
        for (int i = 0; i < points.Count; i++)
        {
            double sweep = points[i].Value / total * 360;
            DrawSlice(drawingContext, center, inner, outer, angle, sweep, ChartPalette.Brush(this, i));
            angle += sweep;
        }

        var totalText = new FormattedText(
            total.ToString("0.#", CultureInfo.InvariantCulture),
            CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"),
            Math.Max(14, outer / 4), ChartPalette.Muted(this), ChartPalette.Dpi(this))
        {
            TextAlignment = TextAlignment.Center,
        };
        drawingContext.DrawText(totalText, new Point(center.X - (totalText.Width / 2), center.Y - (totalText.Height / 2)));
    }

    private void DrawSlice(
        DrawingContext drawingContext, Point center, double inner, double outer,
        double startAngle, double sweep, Brush brush)
    {
        if (sweep >= 359.99)
        {
            drawingContext.DrawEllipse(brush, null, center, outer, outer);
            drawingContext.DrawEllipse(ChartPalette.Surface(this), null, center, inner, inner);
            return;
        }

        Point outerStart = PointOn(center, outer, startAngle);
        Point outerEnd = PointOn(center, outer, startAngle + sweep);
        Point innerEnd = PointOn(center, inner, startAngle + sweep);
        Point innerStart = PointOn(center, inner, startAngle);

        PathGeometry geometry = new();
        PathFigure figure = new() { StartPoint = outerStart, IsClosed = true, IsFilled = true };
        figure.Segments.Add(new ArcSegment(
            outerEnd, new Size(outer, outer), 0, sweep > 180, SweepDirection.Clockwise, true));
        figure.Segments.Add(new LineSegment(innerEnd, true));
        figure.Segments.Add(new ArcSegment(
            innerStart, new Size(inner, inner), 0, sweep > 180, SweepDirection.Counterclockwise, true));
        geometry.Figures.Add(figure);
        drawingContext.DrawGeometry(brush, null, geometry);
    }

    private static Point PointOn(Point center, double radius, double angle)
    {
        double radians = angle * Math.PI / 180;
        return new Point(center.X + (radius * Math.Cos(radians)), center.Y + (radius * Math.Sin(radians)));
    }
}

/// <summary>Grouped vertical bars with a legend (semester comparison, comp/support).</summary>
public class GroupedBarChart : FrameworkElement
{
    public static readonly DependencyProperty LabelsProperty = DependencyProperty.Register(
        nameof(Labels), typeof(IReadOnlyList<string>), typeof(GroupedBarChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(
        nameof(Series), typeof(IReadOnlyList<ChartSeries>), typeof(GroupedBarChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaxValueProperty = DependencyProperty.Register(
        nameof(MaxValue), typeof(double), typeof(GroupedBarChart),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<string>? Labels
    {
        get => (IReadOnlyList<string>?)GetValue(LabelsProperty);
        set => SetValue(LabelsProperty, value);
    }

    public IReadOnlyList<ChartSeries>? Series
    {
        get => (IReadOnlyList<ChartSeries>?)GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public double MaxValue
    {
        get => (double)GetValue(MaxValueProperty);
        set => SetValue(MaxValueProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 320 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 200 : availableSize.Height);

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        IReadOnlyList<string> labels = Labels ?? [];
        IReadOnlyList<ChartSeries> series = Series ?? [];
        if (labels.Count == 0 || series.Count == 0)
        {
            return;
        }

        double pixels = ChartPalette.Dpi(this);
        Typeface typeface = new("Segoe UI");
        double legendHeight = series.Count > 1 ? 22 : 0;
        double chartBottom = ActualHeight - 22;
        double chartTop = 8 + legendHeight;
        double chartLeft = 8;
        double chartWidth = Math.Max(40, ActualWidth - 16);
        double chartHeight = Math.Max(20, chartBottom - chartTop);

        double max = double.IsNaN(MaxValue) || MaxValue <= 0
            ? Math.Max(1, series.SelectMany(item => item.Values).DefaultIfEmpty(1).Max())
            : MaxValue;

        Pen baseline = new(ChartPalette.Border(this), 1);
        drawingContext.DrawLine(baseline, new Point(chartLeft, chartBottom), new Point(chartLeft + chartWidth, chartBottom));

        // Legend (right-aligned, RTL order).
        double legendX = ActualWidth - 8;
        for (int s = 0; s < series.Count; s++)
        {
            var name = new FormattedText(
                series[s].Name, CultureInfo.CurrentUICulture, FlowDirection.RightToLeft,
                typeface, 10.5, ChartPalette.Muted(this), pixels);
            legendX -= name.Width;
            drawingContext.DrawText(name, new Point(legendX, 4));
            drawingContext.DrawRectangle(
                ChartPalette.Brush(this, s), null,
                new Rect(legendX - 12, 8, 8, 8));
            legendX -= 20;
        }

        double groupWidth = chartWidth / labels.Count;
        double barWidth = Math.Max(4, (groupWidth - 12) / Math.Max(1, series.Count));
        for (int i = 0; i < labels.Count; i++)
        {
            double groupStart = chartLeft + (i * groupWidth) + 6;
            for (int s = 0; s < series.Count; s++)
            {
                double value = i < series[s].Values.Count ? series[s].Values[i] : 0;
                double barHeight = Math.Clamp(value / max, 0, 1) * chartHeight;
                double x = groupStart + (s * barWidth);
                drawingContext.DrawRectangle(
                    ChartPalette.Brush(this, s), null,
                    new Rect(x, chartBottom - barHeight, Math.Max(2, barWidth - 2), barHeight));
            }

            var label = new FormattedText(
                labels[i], CultureInfo.CurrentUICulture, FlowDirection.RightToLeft,
                typeface, 10, ChartPalette.Muted(this), pixels)
            {
                MaxTextWidth = groupWidth,
                TextAlignment = TextAlignment.Center,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            drawingContext.DrawText(label, new Point(
                chartLeft + (i * groupWidth) + ((groupWidth - label.Width) / 2), chartBottom + 4));
        }
    }
}

/// <summary>Five-axis radar (values 0–100) with rings, labels and a filled polygon.</summary>
public class RadarChart : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(RadarChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AxisLabelsProperty = DependencyProperty.Register(
        nameof(AxisLabels), typeof(IReadOnlyList<string>), typeof(RadarChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public IReadOnlyList<string>? AxisLabels
    {
        get => (IReadOnlyList<string>?)GetValue(AxisLabelsProperty);
        set => SetValue(AxisLabelsProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 240 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 220 : availableSize.Height);

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        IReadOnlyList<double> values = Values ?? [];
        if (values.Count < 3)
        {
            return;
        }

        double pixels = ChartPalette.Dpi(this);
        Typeface typeface = new("Segoe UI");
        Point center = new(ActualWidth / 2, ActualHeight / 2);
        double radius = (Math.Min(ActualWidth, ActualHeight) / 2) - 30;
        if (radius <= 10)
        {
            return;
        }

        Pen grid = new(ChartPalette.Border(this), 1);
        for (int ring = 1; ring <= 4; ring++)
        {
            drawingContext.DrawGeometry(null, grid, Polygon(center, radius * ring / 4, values.Count));
        }

        for (int axis = 0; axis < values.Count; axis++)
        {
            drawingContext.DrawLine(grid, center, PointOn(center, radius, axis, values.Count));
        }

        IReadOnlyList<string> labels = AxisLabels ?? [];
        for (int axis = 0; axis < values.Count; axis++)
        {
            if (axis >= labels.Count)
            {
                continue;
            }

            Point anchor = PointOn(center, radius + 14, axis, values.Count);
            var text = new FormattedText(
                labels[axis], CultureInfo.CurrentUICulture, FlowDirection.RightToLeft,
                typeface, 10, ChartPalette.Muted(this), pixels)
            {
                TextAlignment = TextAlignment.Center,
            };
            drawingContext.DrawText(text, new Point(anchor.X - (text.Width / 2), anchor.Y - (text.Height / 2)));
        }

        StreamGeometry geometry = new();
        using (StreamGeometryContext context = geometry.Open())
        {
            for (int axis = 0; axis < values.Count; axis++)
            {
                Point point = PointOn(center, radius * Math.Clamp(values[axis] / 100, 0, 1), axis, values.Count);
                if (axis == 0)
                {
                    context.BeginFigure(point, isFilled: true, isClosed: true);
                }
                else
                {
                    context.LineTo(point, isStroked: true, isSmoothJoin: true);
                }
            }
        }

        Brush fill = ChartPalette.Brush(this, 0).Clone();
        fill.Opacity = 0.28;
        drawingContext.DrawGeometry(fill, new Pen(ChartPalette.Brush(this, 0), 2), geometry);
    }

    private static StreamGeometry Polygon(Point center, double radius, int axes)
    {
        StreamGeometry geometry = new();
        using StreamGeometryContext context = geometry.Open();
        for (int axis = 0; axis < axes; axis++)
        {
            Point point = PointOn(center, radius, axis, axes);
            if (axis == 0)
            {
                context.BeginFigure(point, isFilled: false, isClosed: true);
            }
            else
            {
                context.LineTo(point, isStroked: true, isSmoothJoin: true);
            }
        }

        return geometry;
    }

    private static Point PointOn(Point center, double radius, int axis, int axes)
    {
        double angle = (-Math.PI / 2) + (2 * Math.PI * axis / axes);
        return new Point(center.X + (radius * Math.Cos(angle)), center.Y + (radius * Math.Sin(angle)));
    }
}
