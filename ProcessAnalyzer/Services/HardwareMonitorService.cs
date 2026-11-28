using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using ProcessAnalyzer.Models;

namespace ProcessAnalyzer.Services;

/// <summary>
/// CPU 温度探测服务。
/// <para>
/// Windows 没有统一的 CPU 温度 API，因此按可用性从高到低依次尝试：
/// <list type="number">
///   <item>LibreHardwareMonitor / OpenHardwareMonitor 的 WMI 传感器 —— 最接近核心温度（需用户安装并运行该工具）；</item>
///   <item>性能计数器 <c>Win32_PerfFormattedData_Counters_ThermalZoneInformation</c> —— 普通权限即可读取 ACPI 热区温度；</item>
///   <item>WMI <c>MSAcpi_ThermalZoneTemperature</c>（root\wmi）—— 兜底，需要管理员权限。</item>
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

    /// <summary>读取 CPU 温度（带缓存）。</summary>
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
        double? temperature = null;
        string? sensorName = null;
        string source = "不可用";

        // 1) LibreHardwareMonitor / OpenHardwareMonitor（最接近核心温度）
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

            if (ReadFromMonitorNamespace(ns) is not { } reading)
            {
                notes.Add($"{name}（未发现温度传感器）");
                continue;
            }

            temperature = reading.Value;
            sensorName = reading.SensorName;
            source = name;
            notes.Add($"{name}（成功，{reading.Value:F1} °C）");
            break;
        }

        // 2) 性能计数器：ACPI 热区温度（普通权限可读）
        if (temperature is null)
        {
            double? zone = ReadThermalZoneCounters(out string zoneNote);
            notes.Add(zoneNote);
            if (zone is not null)
            {
                temperature = zone;
                sensorName = "ACPI 热区";
                source = "热区计数器";
            }
        }

        // 3) ACPI 热区（root\wmi，需管理员）
        if (temperature is null)
        {
            double? acpi = ReadAcpiThermalZone(out string acpiNote);
            notes.Add(acpiNote);
            if (acpi is not null)
            {
                temperature = acpi;
                sensorName = "ACPI 热区";
                source = "ACPI 热区";
            }
        }

        return new HardwareReadings(temperature, sensorName, source, string.Join("；", notes));
    }

    /// <summary>从 LibreHardwareMonitor 风格的 WMI 命名空间里取一个"像 CPU"的温度读数。</summary>
    private static (double Value, string? SensorName)? ReadFromMonitorNamespace(string @namespace)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                new ManagementScope(@namespace),
                new ObjectQuery("SELECT Name, SensorType, Value FROM Sensor"));

            double? best = null;
            string? bestName = null;

            foreach (ManagementBaseObject item in searcher.Get())
            {
                using (item)
                {
                    if (!string.Equals(item["SensorType"] as string, "Temperature", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    double? value = ToDouble(item["Value"]);
                    if (value is not (> -20 and < 150))
                    {
                        continue;
                    }

                    string? name = item["Name"] as string;

                    // 优先取名字里带 CPU / Package / Core 的传感器
                    bool looksLikeCpu = name is not null &&
                                        (name.Contains("CPU", StringComparison.OrdinalIgnoreCase) ||
                                         name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                                         name.Contains("Core", StringComparison.OrdinalIgnoreCase));

                    if (looksLikeCpu)
                    {
                        if (best is null || value > best)
                        {
                            best = value;
                            bestName = name;
                        }
                    }
                    else if (best is null)
                    {
                        best = value;
                        bestName = name;
                    }
                }
            }

            return best is null ? null : (best.Value, bestName);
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
