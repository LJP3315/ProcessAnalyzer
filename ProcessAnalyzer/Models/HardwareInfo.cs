using System.Globalization;

namespace ProcessAnalyzer.Models;

/// <summary>一次硬件监控探测的结果（不可变）。</summary>
public sealed record HardwareReadings(
    double? FanRpm,
    string? FanName,
    double? CpuTemperatureC,
    string? CpuTemperatureName,
    double? GpuTemperatureC,
    string? GpuTemperatureName,
    string Source,
    string Diagnostic)
{
    public static HardwareReadings Unavailable { get; } = new(
        null, null, null, null, null, null, "未检测", "尚未进行硬件探测。");

    public bool HasFan => FanRpm is > 0;

    public bool HasCpuTemperature => CpuTemperatureC is > 0;

    public bool HasGpuTemperature => GpuTemperatureC is > 0;

    /// <summary>是否取到任意温度（CPU 优先）。</summary>
    public bool HasTemperature => HasCpuTemperature || HasGpuTemperature;

    public double? TemperatureC => HasCpuTemperature ? CpuTemperatureC : GpuTemperatureC;
}

/// <summary>
/// 风扇 / CPU 温度 / GPU 温度的界面状态。
/// <para>
/// 说明：Windows 没有标准的风扇转速 API，GPU 温度也没有系统接口，因此按"多源探测 + 诚实降级"处理：
/// ① LibreHardwareMonitor / OpenHardwareMonitor 的 WMI 数据（可读到风扇与 GPU 温度）；
/// ② 性能计数器 <c>Win32_PerfFormattedData_Counters_ThermalZoneInformation</c>（普通权限即可读 CPU/热区温度）；
/// ③ WMI <c>Win32_Fan</c>（少数主板会上报转速）；④ ACPI 热区（需管理员）。
/// </para>
/// 顶部状态栏的风扇格子会自适应：有转速显示转速，否则显示温度，都没有才显示"不可用"。
/// </summary>
public sealed class HardwareInfo : ObservableObject
{
    private const string HelpText =
        "Windows 没有标准的风扇转速接口，GPU 温度也没有系统级 API。\n" +
        "本程序依次尝试：\n" +
        "  1. LibreHardwareMonitor / OpenHardwareMonitor 的 WMI 数据（可读取风扇转速与 GPU 温度，需安装并运行）；\n" +
        "  2. 性能计数器 Win32_PerfFormattedData_Counters_ThermalZoneInformation（普通权限即可读取 CPU/热区温度）；\n" +
        "  3. WMI 的 Win32_Fan 类（多数消费级主板/笔记本不通过它上报转速）；\n" +
        "  4. ACPI 热区温度（需要管理员权限）。\n" +
        "若全部显示「不可用」，说明当前硬件/驱动未向操作系统暴露该数据。";

    private double? _fanRpm;
    public double? FanRpm
    {
        get => _fanRpm;
        private set => SetFan(ref _fanRpm, value);
    }

    private string? _fanName;
    public string? FanName
    {
        get => _fanName;
        private set => SetProperty(ref _fanName, value);
    }

    private double? _cpuTemperatureC;
    public double? CpuTemperatureC
    {
        get => _cpuTemperatureC;
        private set => SetCpuTemperature(ref _cpuTemperatureC, value);
    }

    private string? _cpuTemperatureName;
    public string? CpuTemperatureName
    {
        get => _cpuTemperatureName;
        private set => SetProperty(ref _cpuTemperatureName, value);
    }

    private double? _gpuTemperatureC;
    public double? GpuTemperatureC
    {
        get => _gpuTemperatureC;
        private set => SetGpuTemperature(ref _gpuTemperatureC, value);
    }

    private string? _gpuTemperatureName;
    public string? GpuTemperatureName
    {
        get => _gpuTemperatureName;
        private set => SetProperty(ref _gpuTemperatureName, value);
    }

    private string _source = "未检测";
    public string Source
    {
        get => _source;
        private set
        {
            if (SetProperty(ref _source, value))
            {
                OnPropertyChanged(nameof(SourceText));
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    private string _diagnostic = string.Empty;
    public string Diagnostic
    {
        get => _diagnostic;
        private set
        {
            if (SetProperty(ref _diagnostic, value))
            {
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    public bool IsFanAvailable => FanRpm is > 0;

    public bool IsCpuTemperatureAvailable => CpuTemperatureC is > 0;

    public bool IsGpuTemperatureAvailable => GpuTemperatureC is > 0;

    /// <summary>是否取到任意温度（CPU 优先）。</summary>
    public bool IsTemperatureAvailable => IsCpuTemperatureAvailable || IsGpuTemperatureAvailable;

    /// <summary>顶部状态栏格子的标题：有转速用"风扇转速"，否则退化为"CPU 温度"。</summary>
    public string CellTitle => IsFanAvailable
        ? "风扇转速"
        : IsCpuTemperatureAvailable ? "CPU 温度" : IsGpuTemperatureAvailable ? "GPU 温度" : "风扇 / 温度";

    /// <summary>顶部状态栏格子的主值。</summary>
    public string CellValue => IsFanAvailable
        ? FanText
        : IsCpuTemperatureAvailable ? CpuTemperatureText : IsGpuTemperatureAvailable ? GpuTemperatureText : "不可用";

    /// <summary>顶部状态栏格子的副行（补充另一项信息）。</summary>
    public string CellSubText
    {
        get
        {
            if (IsFanAvailable)
            {
                return IsCpuTemperatureAvailable ? $"CPU {CpuTemperatureText}" : "温度 —";
            }

            if (IsTemperatureAvailable)
            {
                return "风扇转速不可用";
            }

            return "系统未提供";
        }
    }

    /// <summary>主值是否应显示为灰色（完全不可用时）。</summary>
    public bool IsCellValueMuted => !IsFanAvailable && !IsTemperatureAvailable;

    /// <summary>形如 "1,850 RPM"；不可用时为 "不可用"。</summary>
    public string FanText => FanRpm is > 0
        ? $"{FanRpm.Value.ToString("N0", CultureInfo.CurrentCulture)} RPM"
        : "不可用";

    public string CpuTemperatureText => CpuTemperatureC is > 0 ? $"{CpuTemperatureC.Value:F1} °C" : "—";

    public string GpuTemperatureText => GpuTemperatureC is > 0 ? $"{GpuTemperatureC.Value:F1} °C" : "—";

    /// <summary>形如 "46.9 °C"（CPU 优先，其次 GPU）；不可用时为 "—"。</summary>
    public string TemperatureText => IsCpuTemperatureAvailable ? CpuTemperatureText : GpuTemperatureText;

    /// <summary>带传感器名称的完整温度描述，用于工具提示。</summary>
    public string TemperatureDetailText
    {
        get
        {
            if (!IsTemperatureAvailable)
            {
                return "温度：不可用";
            }

            var parts = new List<string>(2);
            if (IsCpuTemperatureAvailable)
            {
                parts.Add($"CPU {CpuTemperatureText}（{SensorName(CpuTemperatureName)}）");
            }

            if (IsGpuTemperatureAvailable)
            {
                parts.Add($"GPU {GpuTemperatureText}（{SensorName(GpuTemperatureName)}）");
            }

            return string.Join("，", parts);
        }
    }

    public string FanDetailText => IsFanAvailable
        ? $"{(string.IsNullOrWhiteSpace(FanName) ? "风扇" : FanName)}：{FanText}"
        : "风扇转速：不可用";

    public string SourceText => $"数据来源：{Source}";

    public string ToolTipText => $"{FanDetailText}\n{TemperatureDetailText}\n{SourceText}\n" +
                                 (Diagnostic.Length > 0 ? $"\n探测记录：{Diagnostic}\n\n" : "\n") +
                                 HelpText;

    private static string SensorName(string? name)
        => string.IsNullOrWhiteSpace(name) ? "传感器" : name!;

    private void SetFan(ref double? field, double? value)
    {
        if (SetProperty(ref field, value, nameof(FanRpm)))
        {
            RaiseDerived();
        }
    }

    private void SetCpuTemperature(ref double? field, double? value)
    {
        if (SetProperty(ref field, value, nameof(CpuTemperatureC)))
        {
            RaiseDerived();
        }
    }

    private void SetGpuTemperature(ref double? field, double? value)
    {
        if (SetProperty(ref field, value, nameof(GpuTemperatureC)))
        {
            RaiseDerived();
        }
    }

    /// <summary>所有派生属性一起刷新（标题、主值、副行、提示等）。</summary>
    private void RaiseDerived()
    {
        foreach (string name in new[]
                 {
                     nameof(IsFanAvailable), nameof(IsCpuTemperatureAvailable), nameof(IsGpuTemperatureAvailable),
                     nameof(IsTemperatureAvailable), nameof(CellTitle), nameof(CellValue), nameof(CellSubText),
                     nameof(IsCellValueMuted), nameof(FanText), nameof(CpuTemperatureText), nameof(GpuTemperatureText),
                     nameof(TemperatureText), nameof(TemperatureDetailText), nameof(FanDetailText),
                     nameof(SourceText), nameof(ToolTipText),
                 })
        {
            OnPropertyChanged(name);
        }
    }

    public void Apply(HardwareReadings readings)
    {
        FanRpm = readings.FanRpm;
        FanName = readings.FanName;
        CpuTemperatureC = readings.CpuTemperatureC;
        CpuTemperatureName = readings.CpuTemperatureName;
        GpuTemperatureC = readings.GpuTemperatureC;
        GpuTemperatureName = readings.GpuTemperatureName;
        Source = readings.Source;
        Diagnostic = readings.Diagnostic;
        RaiseDerived();
    }
}
