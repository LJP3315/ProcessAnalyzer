using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;

namespace ProcessAnalyzer.Controls;

/// <summary>
/// 轻量级实时折线图（纯 WPF 自绘，不依赖任何第三方图表库）。
/// 用于展示整机 CPU / 内存占用趋势以及选中进程的 CPU 走势。
/// </summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values),
        typeof(IEnumerable<double>),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnValuesChanged));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum),
        typeof(double),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum),
        typeof(double),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(100d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke),
        typeof(Brush),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill),
        typeof(Brush),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness),
        typeof(double),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(1.6d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GridBrushProperty = DependencyProperty.Register(
        nameof(GridBrush),
        typeof(Brush),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>采样点集合（通常绑定 ObservableCollection&lt;double&gt;，自动重绘）。</summary>
    public IEnumerable<double>? Values
    {
        get => (IEnumerable<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    /// <summary>背景网格线画刷（为 null 时不画网格）。</summary>
    public Brush? GridBrush
    {
        get => (Brush?)GetValue(GridBrushProperty);
        set => SetValue(GridBrushProperty, value);
    }

    private INotifyCollectionChanged? _observable;

    private static void OnValuesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (Sparkline)d;

        if (control._observable is not null)
        {
            control._observable.CollectionChanged -= control.OnCollectionChanged;
            control._observable = null;
        }

        if (e.NewValue is INotifyCollectionChanged observable)
        {
            control._observable = observable;
            observable.CollectionChanged += control.OnCollectionChanged;
        }

        control.InvalidateVisual();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext drawingContext)
    {
        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 2 || height <= 2)
        {
            return;
        }

        // 1) 背景网格：水平 1/2 处虚线
        if (GridBrush is not null)
        {
            var gridPen = new Pen(GridBrush, 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) };
            gridPen.Freeze();
            double middle = Math.Round(height / 2) + 0.5;
            drawingContext.DrawLine(gridPen, new Point(0, middle), new Point(width, middle));
        }

        IList<double>? samples = Values as IList<double> ?? Values?.ToList();
        if (samples is null || samples.Count == 0)
        {
            return;
        }

        if (samples.Count == 1)
        {
            double y = MapValue(samples[0], height);
            drawingContext.DrawEllipse(Stroke, null, new Point(width - 1.5, y), 2, 2);
            return;
        }

        double stepX = width / (samples.Count - 1);
        var points = new List<Point>(samples.Count);
        for (int i = 0; i < samples.Count; i++)
        {
            points.Add(new Point(i * stepX, MapValue(samples[i], height)));
        }

        // 2) 折线下方渐变填充
        if (Fill is not null)
        {
            var area = new StreamGeometry();
            using (StreamGeometryContext context = area.Open())
            {
                context.BeginFigure(new Point(points[0].X, height), true, true);
                foreach (Point point in points)
                {
                    context.LineTo(point, true, false);
                }

                context.LineTo(new Point(points[^1].X, height), true, false);
            }

            area.Freeze();
            drawingContext.DrawGeometry(Fill, null, area);
        }

        // 3) 折线本体
        var line = new StreamGeometry();
        using (StreamGeometryContext context = line.Open())
        {
            context.BeginFigure(points[0], false, false);
            for (int i = 1; i < points.Count; i++)
            {
                context.LineTo(points[i], true, false);
            }
        }

        line.Freeze();

        var pen = new Pen(Stroke, StrokeThickness)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        pen.Freeze();
        drawingContext.DrawGeometry(null, pen, line);

        // 4) 末端高亮圆点
        drawingContext.DrawEllipse(Stroke, null, points[^1], 2.4, 2.4);
    }

    private double MapValue(double value, double height)
    {
        double min = Minimum;
        double max = Maximum;
        if (max <= min)
        {
            max = min + 1;
        }

        double ratio = (Math.Clamp(value, min, max) - min) / (max - min);
        const double padding = 3;
        double usable = Math.Max(1, height - padding * 2);
        return padding + (1 - ratio) * usable;
    }
}
