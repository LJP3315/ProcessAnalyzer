using System.Globalization;

namespace ProcessAnalyzer.Models;

/// <summary>一次硬件监控探测的结果（不可变）。</summary>
public sealed record HardwareReadings(
    double? CpuTemperatureC,
    string? CpuTemperatureName,
    string Source,
    string Diagnostic)
{
    public static HardwareReadings Unavailable { get; } = new(null, null, "未检测", "尚未进行硬件探测。");

    public bool HasTemperature => CpuTemperatureC is > 0;
}

/// <summary>
/// CPU 温度的界面状态。
/// <para>
/// Windows 没有统一的 CPU 温度 API，因此按可用性从高到低探测：
/// ① LibreHardwareMonitor / OpenHardwareMonitor 的 WMI 传感器（最接近核心温度）；
/// ② 性能计数器 <c>Win32_PerfFormattedData_Counters_ThermalZoneInformation</c>（普通权限即可读 ACPI 热区温度）；
/// ③ WMI <c>MSAcpi_ThermalZoneTemperature</c>（兜底，需要管理员权限）。
/// 全部不可用时显示"不可用"，并在工具提示中说明原因与解决办法。
/// </para>
/// </summary>
public sealed class HardwareInfo : ObservableObject
{
    private const string HelpText =
        "本程序依次尝试读取 CPU 温度：\n" +
        "  1. LibreHardwareMonitor / OpenHardwareMonitor 的 WMI 传感器（最接近 CPU 核心温度，需安装并运行）；\n" +
        "  2. 性能计数器 Win32_PerfFormattedData_Counters_ThermalZoneInformation（普通权限即可读 ACPI 热区温度）；\n" +
        "  3. WMI 的 MSAcpi_ThermalZoneTemperature（需要管理员权限）。\n" +
        "ACPI 热区温度通常接近 CPU 温度，但不等于核心温度。";

    private double? _cpuTemperatureC;
    public double? CpuTemperatureC
    {
        get => _cpuTemperatureC;
        private set
        {
            if (SetProperty(ref _cpuTemperatureC, value))
            {
                RaiseDerived();
            }
        }
    }

    private string? _cpuTemperatureName;
    public string? CpuTemperatureName
    {
        get => _cpuTemperatureName;
        private set
        {
            if (SetProperty(ref _cpuTemperatureName, value))
            {
                RaiseDerived();
            }
        }
    }

    private string _source = "未检测";
    public string Source
    {
        get => _source;
        private set
        {
            if (SetProperty(ref _source, value))
            {
                RaiseDerived();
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

    /// <summary>是否取到有效温度。</summary>
    public bool IsAvailable => CpuTemperatureC is > 0;

    /// <summary>形如 "64.1 °C"；不可用时为 "不可用"。</summary>
    public string TemperatureText => CpuTemperatureC is > 0
        ? $"{CpuTemperatureC.Value:F1} °C"
        : "不可用";

    /// <summary>副行文案：给出数据来源，便于判断数值可信度。</summary>
    public string SourceShortText => IsAvailable ? $"来源：{Source}" : "系统未提供温度";

    public string SourceText => $"数据来源：{Source}";

    public string SensorName => string.IsNullOrWhiteSpace(CpuTemperatureName) ? "温度传感器" : CpuTemperatureName!;

    public string ToolTipText =>
        $"CPU 温度：{(IsAvailable ? $"{TemperatureText}（{SensorName}）" : "不可用")}\n{SourceText}\n" +
        (Diagnostic.Length > 0 ? $"\n探测记录：{Diagnostic}\n\n" : "\n") +
        HelpText;

    private void RaiseDerived()
    {
        foreach (string name in new[]
                 {
                     nameof(IsAvailable), nameof(TemperatureText), nameof(SourceShortText),
                     nameof(SourceText), nameof(SensorName), nameof(ToolTipText),
                 })
        {
            OnPropertyChanged(name);
        }
    }

    public void Apply(HardwareReadings readings)
    {
        CpuTemperatureC = readings.CpuTemperatureC;
        CpuTemperatureName = readings.CpuTemperatureName;
        Source = readings.Source;
        Diagnostic = readings.Diagnostic;
        RaiseDerived();
    }
}
