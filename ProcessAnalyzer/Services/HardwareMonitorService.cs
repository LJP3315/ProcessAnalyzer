using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using ProcessAnalyzer.Models;

namespace ProcessAnalyzer.Services;

/// <summary>
/// 硬件监控服务：读取风扇转速、CPU 温度与 GPU 温度。
/// <para>
/// Windows 本身没有风扇转速与 GPU 温度的标准 API，因此按可用性从高到低依次尝试：
/// <list type="number">
///   <item>LibreHardwareMonitor / OpenHardwareMonitor 的 WMI 命名空间 —— 能拿到真实 RPM 与 GPU 温度（需安装并运行）；</item>
///   <item>性能计数器 <c>Win32_PerfFormattedData_Counters_ThermalZoneInformation</c> —— 普通权限即可读取 CPU/热区温度；</item>
///   <item>WMI <c>Win32_Fan</c> —— 少数主板/整机会上报 DesiredSpeed；</item>
///   <item>WMI <c>MSAcpi_ThermalZoneTemperature</c>（root\wmi）—— 温度兜底，需要管理员权限。</item>
/// </list>
/// 全部不可用时返回"不可用"并附带逐项探测记录，界面据此给出解释而不是显示假数据。
/// </para>
/// 每次探测都要走 WMI（几十毫秒），因此结果带缓存，默认 8 秒内复用。
/// </summary>
public sealed class HardwareMonitorService
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(8);

    private readonly object _gate = new();
    private HardwareReadings _last = HardwareReadings.Unavailable;
    private DateTime _lastReadUtc = DateTime.MinValue;

    /// <summary>读取硬件状态（带缓存）。</summary>
    public HardwareReadings Read(bool force = false)
    {
        lock (_gate)
        {
            if (!force && DateTime.UtcNow - _lastReadUtc < CacheDuration)
            {
                return _last;
            }

            _last = Probe();
            _lastReadUtc = DateTime.UtcNow;
            return _last;
        }
    }

    private static HardwareReadings Probe()
    {
        var notes = new List<string>();
        var sources = new List<string>();

        double? fanRpm = null;
        string? fanName = null;
        double? cpuTemperature = null;
        string? cpuTemperatureName = null;
        double? gpuTemperature = null;
        string? gpuTemperatureName = null;

        // 1) LibreHardwareMonitor / OpenHardwareMonitor（唯一能同时给出风扇与 GPU 温度的来源）
        foreach ((string ns, string name) in new[]
                 {
                     ("root\\LibreHardwareMonitor", "LibreHardwareMonitor"),
                     ("root\\OpenHardwareMonitor", "OpenHardwareMonitor"),
                 })
        {
            if (!NamespaceExists(ns))
            {
                notes.Add($"{name}（未安装）");
                continue;
            }

            MonitorReadings? candidate = ReadFromMonitorNamespace(ns);
            if (candidate is not { } readings)
            {
                notes.Add($"{name}（未发现风扇/温度传感器）");
                continue;
            }

            fanRpm ??= readings.FanRpm;
            fanName ??= readings.FanName;
            cpuTemperature ??= readings.CpuTemperature;
            cpuTemperatureName ??= readings.CpuTemperatureName;
            gpuTemperature ??= readings.GpuTemperature;
            gpuTemperatureName ??= readings.GpuTemperatureName;
            sources.Add(name);
            notes.Add($"{name}（成功）");
        }

        // 2) 性能计数器：热区温度（普通权限可读）
        if (cpuTemperature is null)
        {
            double? zone = ReadThermalZoneCounters(out string zoneNote);
            notes.Add(zoneNote);
            if (zone is not null)
            {
                cpuTemperature = zone;
                cpuTemperatureName = "ACPI 热区";
                sources.Add("热区计数器");
            }
        }

        // 3) Win32_Fan
        if (fanRpm is null)
        {
            (double? rpm, string? name, string note) = ReadWin32Fan();
            notes.Add(note);
            if (rpm is not null)
            {
                fanRpm = rpm;
                fanName = name;
                sources.Add("Win32_Fan");
            }
        }

        // 4) ACPI 热区（root\wmi，需管理员）
        if (cpuTemperature is null)
        {
            double? acpi = ReadAcpiThermalZone(out string acpiNote);
            notes.Add(acpiNote);
            if (acpi is not null)
            {
                cpuTemperature = acpi;
                cpuTemperatureName = "ACPI 热区（WMI）";
                sources.Add("ACPI 热区");
            }
        }

        return new HardwareReadings(
            fanRpm,
            fanName,
            cpuTemperature,
            cpuTemperatureName,
            gpuTemperature,
            gpuTemperatureName,
            sources.Count > 0 ? string.Join(" + ", sources) : "不可用",
            string.Join("；", notes));
    }

    private readonly record struct MonitorReadings(
        double? FanRpm,
        string? FanName,
        double? CpuTemperature,
        string? CpuTemperatureName,
        double? GpuTemperature,
        string? GpuTemperatureName);

    private static MonitorReadings? ReadFromMonitorNamespace(string @namespace)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                new ManagementScope(@namespace),
                new ObjectQuery("SELECT Name, SensorType, Value FROM Sensor"));

            double? fan = null;
            string? fanName = null;
            double? cpu = null;
            string? cpuName = null;
            double? gpu = null;
            string? gpuName = null;

            foreach (ManagementBaseObject item in searcher.Get())
            {
                using (item)
                {
                    string? type = item["SensorType"] as string;
                    double? value = ToDouble(item["Value"]);
                    string? name = item["Name"] as string;
                    if (value is not > 0 || type is null)
                    {
                        continue;
                    }

                    if (type.Equals("Fan", StringComparison.OrdinalIgnoreCase) && fan is null)
                    {
                        fan = value;
                        fanName = name;
                    }
                    else if (type.Equals("Temperature", StringComparison.OrdinalIgnoreCase) && value is > -20 and < 150)
                    {
                        // GPU 温度（Name 形如 "GPU Core"）与 CPU 温度分开收集
                        if (name?.Contains("GPU", StringComparison.OrdinalIgnoreCase) == true)
                        {
                            if (gpu is null || gpu < value)
                            {
                                gpu = value;
                                gpuName = name;
                            }
                        }
                        else if (cpu is null || name?.Contains("CPU", StringComparison.OrdinalIgnoreCase) == true || name?.Contains("Package", StringComparison.OrdinalIgnoreCase) == true)
                        {
                            cpu = value;
                            cpuName = name;
                        }
                    }
                }
            }

            if (fan is null && cpu is null && gpu is null)
            {
                return null;
            }

            return new MonitorReadings(fan, fanName, cpu, cpuName, gpu, gpuName);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>性能计数器形式的热区温度：单位是 0.1 K（HighPrecisionTemperature）或 K（Temperature）。</summary>
    private static double? ReadThermalZoneCounters(out string note)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                new ManagementScope(@"root\cimv2"),
                new ObjectQuery("SELECT Name, HighPrecisionTemperature, Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation"));

            double best = 0;
            foreach (ManagementBaseObject item in searcher.Get())
            {
                using (item)
                {
                    double? tenthKelvin = ToDouble(item["HighPrecisionTemperature"]);
                    double? kelvin = ToDouble(item["Temperature"]);

                    double? celsius = tenthKelvin is > 0
                        ? tenthKelvin.Value / 10.0 - 273.15
                        : kelvin is > 0
                            ? kelvin.Value - 273.15
                            : null;

                    if (celsius is > -20 and < 150 && celsius > best)
                    {
                        best = celsius.Value;
                    }
                }
            }

            if (best <= 0)
            {
                note = "热区计数器（无有效数据）";
                return null;
            }

            note = $"热区计数器（成功，{best:F1} °C）";
            return best;
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or COMException)
        {
            note = $"热区计数器（{DescribeError(ex)}）";
            return null;
        }
    }

    private static (double? Rpm, string? Name, string Note) ReadWin32Fan()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                new ManagementScope(@"root\cimv2"),
                new ObjectQuery("SELECT Name, DesiredSpeed FROM Win32_Fan"));

            foreach (ManagementBaseObject item in searcher.Get())
            {
                using (item)
                {
                    double? speed = ToDouble(item["DesiredSpeed"]);
                    if (speed is > 0)
                    {
                        return (speed, item["Name"] as string, "Win32_Fan（成功）");
                    }
                }
            }

            return (null, null, "Win32_Fan（无实例）");
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or COMException)
        {
            return (null, null, $"Win32_Fan（{DescribeError(ex)}）");
        }
    }

    private static double? ReadAcpiThermalZone(out string note)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                new ManagementScope(@"root\wmi"),
                new ObjectQuery("SELECT InstanceName, CurrentTemperature FROM MSAcpi_ThermalZoneTemperature"));

            double best = 0;
            foreach (ManagementBaseObject item in searcher.Get())
            {
                using (item)
                {
                    double? tenthKelvin = ToDouble(item["CurrentTemperature"]);
                    if (tenthKelvin is > 0)
                    {
                        double celsius = tenthKelvin.Value / 10.0 - 273.15;
                        if (celsius is > -20 and < 150 && celsius > best)
                        {
                            best = celsius;
                        }
                    }
                }
            }

            if (best <= 0)
            {
                note = "ACPI 热区（无有效数据）";
                return null;
            }

            note = $"ACPI 热区（成功，{best:F1} °C）";
            return best;
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or COMException)
        {
            note = $"ACPI 热区（{DescribeError(ex)}）";
            return null;
        }
    }

    private static bool NamespaceExists(string @namespace)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                new ManagementScope(@namespace),
                new ObjectQuery("SELECT * FROM __Namespace"));

            using ManagementObjectCollection results = searcher.Get();
            return results.Count >= 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static double? ToDouble(object? value)
    {
        if (value is null)
        {
            return null;
        }

        try
        {
            return Convert.ToDouble(value, CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string DescribeError(Exception exception) => exception switch
    {
        UnauthorizedAccessException => "拒绝访问，需管理员权限",
        ManagementException => "WMI 查询失败",
        COMException => "WMI 组件异常",
        _ => exception.GetType().Name,
    };
}
