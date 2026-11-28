using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ProcessAnalyzer.Models;

namespace ProcessAnalyzer.Services;

/// <summary>
/// 快照导出服务：把当前时刻的进程列表 + 系统资源摘要写成 CSV / JSON 分析报告。
/// CSV 使用 UTF-8 BOM，保证 Excel 打开中文不乱码；JSON 关闭中文转义便于人工阅读。
/// </summary>
public static class ExportService
{
    private static readonly string[] CsvColumns =
    {
        "进程名", "PID", "PPID", "会话ID", "架构", "CPU(%)", "工作集(MB)", "专用内存(MB)",
        "线程数", "句柄数", "优先级", "状态", "启动时间", "运行时长", "映像路径",
    };

    public static void ExportCsv(string filePath, IReadOnlyList<ProcessInfo> processes, SystemMetrics metrics)
    {
        var builder = new StringBuilder(processes.Count * 160 + 512);

        // 报告头：以 # 开头，既保留摘要又不破坏表格结构（Excel 中可直接筛选进程行）。
        builder.AppendLine("# Windows 进程分析器 - 系统快照报告");
        builder.AppendLine($"# 导出时间,{Escape(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))}");
        builder.AppendLine($"# 总进程数,{metrics.TotalProcesses}");
        builder.AppendLine($"# 总线程数,{metrics.TotalThreads}");
        builder.AppendLine($"# 总句柄数,{metrics.TotalHandles}");
        builder.AppendLine($"# 系统CPU(%),{metrics.CpuPercent.ToString("F1", CultureInfo.InvariantCulture)}");
        builder.AppendLine($"# 物理内存占用(%),{metrics.MemoryPercent.ToString("F1", CultureInfo.InvariantCulture)}");
        builder.AppendLine($"# 物理内存(GB),{metrics.MemoryUsedBytes / 1024d / 1024 / 1024:F2}/{metrics.MemoryTotalBytes / 1024d / 1024 / 1024:F2}");
        builder.AppendLine();
        builder.AppendLine(string.Join(',', CsvColumns));

        foreach (ProcessInfo process in processes)
        {
            builder.Append(Escape(process.Name)).Append(',')
                .Append(process.Pid).Append(',')
                .Append(process.ParentPid).Append(',')
                .Append(process.SessionId).Append(',')
                .Append(Escape(process.Architecture)).Append(',')
                .Append(process.CpuPercent.ToString("F1", CultureInfo.InvariantCulture)).Append(',')
                .Append(process.WorkingSetMB.ToString("F1", CultureInfo.InvariantCulture)).Append(',')
                .Append(process.PrivateMemoryMB.ToString("F1", CultureInfo.InvariantCulture)).Append(',')
                .Append(process.ThreadCount).Append(',')
                .Append(process.HandleCount).Append(',')
                .Append(Escape(process.PriorityClass)).Append(',')
                .Append(Escape(process.StatusText)).Append(',')
                .Append(Escape(process.StartTimeFullText)).Append(',')
                .Append(Escape(process.UptimeText)).Append(',')
                .Append(Escape(process.ImagePath ?? string.Empty))
                .AppendLine();
        }

        File.WriteAllText(filePath, builder.ToString(), new UTF8Encoding(true));
    }

    public static void ExportJson(string filePath, IReadOnlyList<ProcessInfo> processes, SystemMetrics metrics)
    {
        var payload = new
        {
            tool = "ProcessAnalyzer",
            version = "1.0.0",
            exportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            system = new
            {
                totalProcesses = metrics.TotalProcesses,
                totalThreads = metrics.TotalThreads,
                totalHandles = metrics.TotalHandles,
                cpuPercent = Math.Round(metrics.CpuPercent, 1),
                memoryPercent = Math.Round(metrics.MemoryPercent, 1),
                memoryUsedGB = Math.Round(metrics.MemoryUsedBytes / 1024d / 1024 / 1024, 2),
                memoryTotalGB = Math.Round(metrics.MemoryTotalBytes / 1024d / 1024 / 1024, 2),
                memoryAvailableGB = Math.Round(metrics.MemoryAvailableBytes / 1024d / 1024 / 1024, 2),
            },
            processes = processes
                .OrderBy(static p => p.Pid)
                .Select(static p => new
                {
                    name = p.Name,
                    pid = p.Pid,
                    parentPid = p.ParentPid,
                    sessionId = p.SessionId,
                    architecture = p.Architecture,
                    cpuPercent = Math.Round(p.CpuPercent, 1),
                    workingSetMB = Math.Round(p.WorkingSetMB, 1),
                    privateMemoryMB = Math.Round(p.PrivateMemoryMB, 1),
                    threadCount = p.ThreadCount,
                    handleCount = p.HandleCount,
                    priorityClass = p.PriorityClass,
                    status = p.StatusText,
                    startTime = p.StartTime?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    uptime = p.UptimeText,
                    imagePath = p.ImagePath,
                    isProtected = p.IsProtected,
                })
                .ToArray(),
        };

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        File.WriteAllText(filePath, JsonSerializer.Serialize(payload, options), new UTF8Encoding(false));
    }

    private static string Escape(string value)
    {
        if (value.Length == 0)
        {
            return string.Empty;
        }

        bool needsQuotes = value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0;
        if (!needsQuotes)
        {
            return value;
        }

        return '"' + value.Replace("\"", "\"\"") + '"';
    }
}
