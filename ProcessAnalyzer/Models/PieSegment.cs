using System.Globalization;
using System.Windows.Media;

namespace ProcessAnalyzer.Models;

/// <summary>饼图 / 环形图的一段。</summary>
public sealed class PieSegment : ObservableObject
{
    private string _label = string.Empty;
    public string Label
    {
        get => _label;
        set => SetProperty(ref _label, value);
    }

    private double _value;
    /// <summary>数值（本项目统一用 MB）。</summary>
    public double Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value))
            {
                OnPropertyChanged(nameof(ValueText));
            }
        }
    }

    private double _share;
    /// <summary>占比（0~100）。</summary>
    public double Share
    {
        get => _share;
        set
        {
            if (SetProperty(ref _share, value))
            {
                OnPropertyChanged(nameof(ShareText));
            }
        }
    }

    private Color _color;
    public Color Color
    {
        get => _color;
        set
        {
            if (SetProperty(ref _color, value))
            {
                _brush = null;
                OnPropertyChanged(nameof(Brush));
            }
        }
    }

    private Brush? _brush;

    /// <summary>供 XAML 绑定的画刷（冻结以提升渲染性能）。</summary>
    public Brush Brush
    {
        get
        {
            if (_brush is null)
            {
                var brush = new SolidColorBrush(Color);
                brush.Freeze();
                _brush = brush;
            }

            return _brush;
        }
    }

    public string ValueText => Value >= 1024
        ? $"{Value / 1024:F2} GB"
        : $"{Value:F1} MB";

    public string ShareText => Share.ToString("F1", CultureInfo.CurrentCulture) + "%";
}
