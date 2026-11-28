using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;

namespace ProcessAnalyzer.Controls;

/// <summary>
/// 轻量级环形图 / 饼图（纯 WPF 自绘，不依赖任何图表库）。
/// 每一段用"环形扇区"几何绘制，圆心区域保持真正透明，因此可以叠放在任意背景卡片上。
/// </summary>
public sealed class PieChart : FrameworkElement
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments),
        typeof(IEnumerable<Models.PieSegment>),
        typeof(PieChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSegmentsChanged));

    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        nameof(Thickness),
        typeof(double),
        typeof(PieChart),
        new FrameworkPropertyMetadata(0.6d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StartAngleProperty = DependencyProperty.Register(
        nameof(StartAngle),
        typeof(double),
        typeof(PieChart),
        new FrameworkPropertyMetadata(-90d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush),
        typeof(Brush),
        typeof(PieChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>数据段集合（值为 0 或负数的段会被忽略）。</summary>
    public IEnumerable<Models.PieSegment>? Segments
    {
        get => (IEnumerable<Models.PieSegment>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    /// <summary>环的粗细比例（0 = 实心饼，0.6 = 典型环形图）。</summary>
    public double Thickness
    {
        get => (double)GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    /// <summary>起始角度（度，-90 表示从 12 点方向开始）。</summary>
    public double StartAngle
    {
        get => (double)GetValue(StartAngleProperty);
        set => SetValue(StartAngleProperty, value);
    }

    /// <summary>轨道底色（可选，用于衬托未占满的环）。</summary>
    public Brush? TrackBrush
    {
        get => (Brush?)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    private static void OnSegmentsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var chart = (PieChart)d;

        if (e.OldValue is INotifyCollectionChanged previous)
        {
            previous.CollectionChanged -= chart.OnSegmentsCollectionChanged;
        }

        if (e.NewValue is INotifyCollectionChanged current)
        {
            current.CollectionChanged += chart.OnSegmentsCollectionChanged;
        }

        chart.SubscribeToSegments();
        chart.InvalidateVisual();
    }

    private void OnSegmentsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // 集合内容变了（新增/移除/重排）需要重新挂接分段对象
        SubscribeToSegments();
        InvalidateVisual();
    }

    /// <summary>
    /// 关键：分段对象是就地更新的（Value/Share/Color 变化），集合本身不变。
    /// 因此必须逐项订阅 PropertyChanged，否则数值变化后图表不会重绘
    /// （表现为"启动后饼图一直空着，直到主题切换等操作强制重绘才显示"）。
    /// </summary>
    private void SubscribeToSegments()
    {
        foreach (System.ComponentModel.INotifyPropertyChanged item in _subscribed)
        {
            item.PropertyChanged -= OnSegmentPropertyChanged;
        }

        _subscribed.Clear();

        if (Segments is null)
        {
            return;
        }

        foreach (Models.PieSegment segment in Segments)
        {
            segment.PropertyChanged += OnSegmentPropertyChanged;
            _subscribed.Add(segment);
        }
    }

    private void OnSegmentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Models.PieSegment.Value)
            or nameof(Models.PieSegment.Color)
            or null)
        {
            InvalidateVisual();
        }
    }

    private readonly List<System.ComponentModel.INotifyPropertyChanged> _subscribed = new();

    protected override void OnRender(DrawingContext drawingContext)
    {
        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 4 || height <= 4)
        {
            return;
        }

        double radius = Math.Min(width, height) / 2;
        var center = new Point(width / 2, height / 2);
        double thickness = Math.Clamp(Thickness, 0, 0.95);
        double innerRadius = radius * (1 - thickness);

        if (TrackBrush is not null)
        {
            drawingContext.DrawGeometry(TrackBrush, null, CreateRing(center, radius, Math.Max(0, innerRadius)));
        }

        List<Models.PieSegment> segments = Segments?
            .Where(static s => s.Value > 0)
            .ToList() ?? new List<Models.PieSegment>();

        double total = segments.Sum(static s => s.Value);
        if (total <= 0)
        {
            return;
        }

        double angle = StartAngle;
        foreach (Models.PieSegment segment in segments)
        {
            double sweep = segment.Value / total * 360.0;
            if (sweep <= 0.01)
            {
                continue;
            }

            Geometry geometry = sweep >= 359.99
                ? CreateRing(center, radius, innerRadius)
                : CreateAnnulusSegment(center, radius, innerRadius, angle, sweep);

            drawingContext.DrawGeometry(segment.Brush, null, geometry);
            angle += sweep;
        }
    }

    private static Geometry CreateRing(Point center, double outerRadius, double innerRadius)
    {
        var outer = new EllipseGeometry(center, outerRadius, outerRadius);
        if (innerRadius <= 0.5)
        {
            return outer;
        }

        var inner = new EllipseGeometry(center, innerRadius, innerRadius);
        var ring = new CombinedGeometry(GeometryCombineMode.Exclude, outer, inner);
        ring.Freeze();
        return ring;
    }

    private static Geometry CreateAnnulusSegment(Point center, double outerRadius, double innerRadius, double startAngle, double sweepAngle)
    {
        double a0 = startAngle * Math.PI / 180.0;
        double a1 = (startAngle + sweepAngle) * Math.PI / 180.0;
        bool isLargeArc = sweepAngle >= 180.0;

        Point outerStart = PointOnCircle(center, outerRadius, a0);
        Point outerEnd = PointOnCircle(center, outerRadius, a1);
        Point innerEnd = PointOnCircle(center, innerRadius, a1);
        Point innerStart = PointOnCircle(center, innerRadius, a0);

        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(outerStart, isFilled: true, isClosed: true);
            context.ArcTo(outerEnd, new Size(outerRadius, outerRadius), 0, isLargeArc, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
            context.LineTo(innerEnd, isStroked: true, isSmoothJoin: false);
            context.ArcTo(innerStart, new Size(innerRadius, innerRadius), 0, isLargeArc, SweepDirection.Counterclockwise, isStroked: true, isSmoothJoin: false);
        }

        geometry.Freeze();
        return geometry;
    }

    private static Point PointOnCircle(Point center, double radius, double radians)
        => new(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));
}
