using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ProcessAnalyzer.Converters;

/// <summary>
/// 枚举 ↔ 布尔值转换：用于 RadioButton 与 <see cref="ViewMode"/> 之类的枚举属性双向绑定。
/// </summary>
public sealed class EnumToBooleanConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is null || parameter is null)
        {
            return false;
        }

        return string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not true || parameter is null)
        {
            return Binding.DoNothing;
        }

        Type enumType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (!enumType.IsEnum)
        {
            return Binding.DoNothing;
        }

        try
        {
            return Enum.Parse(enumType, parameter.ToString()!, ignoreCase: true);
        }
        catch (ArgumentException)
        {
            return Binding.DoNothing;
        }
    }
}

/// <summary>布尔取反。</summary>
public sealed class InverseBooleanConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not true;
}

/// <summary>true → Collapsed，false → Visible（"无数据"占位提示用）。</summary>
public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is Visibility.Collapsed;
}

/// <summary>字符串非空 → Visible（告警横幅用）。</summary>
public sealed class StringToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

/// <summary>把 0~100 的百分比映射为宽度（用于 CPU 迷你进度条）。</summary>
public sealed class PercentToWidthConverter : IValueConverter
{
    public double FullWidth { get; set; } = 48;

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double ratio = value is double d ? d : 0;
        ratio = Math.Clamp(ratio, 0, 100) / 100.0;
        return Math.Max(0, FullWidth * ratio);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

/// <summary>数值为 0 时返回 Collapsed，用于隐藏"0 字节"之类的占位。</summary>
public sealed class ZeroToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double number = value switch
        {
            int i => i,
            long l => l,
            double d => d,
            _ => 0,
        };

        return Math.Abs(number) < double.Epsilon ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}
