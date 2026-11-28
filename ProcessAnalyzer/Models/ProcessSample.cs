namespace ProcessAnalyzer.Models;

/// <summary>
/// 单次采样得到的进程"快照"（不可变 DTO）。
/// 采集发生在后台线程，UI 线程只负责把快照映射到持久的 <see cref="ProcessInfo"/> 实例上，
/// 从而彻底避免跨线程访问 <c>System.Diagnostics.Process</c> 对象。
/// </summary>
public sealed record ProcessSample
{
    public required int Pid { get; init; }

    public required string Name { get; init; }
    public int ParentPid { get; init; }

    public int SessionId { get; init; }

    /// <summary>进程架构：x64 / x86 / ARM64 / —（无法查询时）。</summary>
    public string Architecture { get; init; } = "—";

    /// <summary>CPU 占用率（%，已按逻辑处理器核心数归一化，0~100）。</summary>
    public double CpuPercent { get; init; }

    /// <summary>工作集内存（MB）。</summary>
    public double WorkingSetMB { get; init; }

    /// <summary>专用工作集内存（MB）。</summary>
    public double PrivateMemoryMB { get; init; }

    public int ThreadCount { get; init; }

    public int HandleCount { get; init; }

    public string PriorityClass { get; init; } = "—";

    public DateTime? StartTime { get; init; }

    /// <summary>是否响应消息（仅对有主窗口的进程有意义，无窗口进程恒为 true）。</summary>
    public bool IsResponding { get; init; } = true;

    public bool HasWindow { get; init; }

    public string? ImagePath { get; init; }

    /// <summary>进程可执行文件的图标（已冻结，可跨线程绑定；取不到时为 null）。</summary>
    public System.Windows.Media.ImageSource? Icon { get; init; }

    /// <summary>是否属于系统保护 / 权限受限进程（无法取得映像路径或属于关键系统进程）。</summary>
    public bool IsProtected { get; init; }
}

/// <summary>某一次完整采样得到的系统级汇总指标（不可变）。</summary>
public readonly record struct SystemMetricsSnapshot(
    int TotalProcesses,
    int TotalThreads,
    long TotalHandles,
    double CpuPercent,
    ulong MemoryUsedBytes,
    ulong MemoryTotalBytes,
    ulong MemoryAvailableBytes)
{
    /// <summary>物理内存占用百分比（0~100）。</summary>
    public double MemoryPercent => MemoryTotalBytes == 0 ? 0 : MemoryUsedBytes * 100.0 / MemoryTotalBytes;
}

/// <summary>一次采样周期的完整结果。</summary>
public sealed record ProcessCaptureResult(
    IReadOnlyList<ProcessSample> Processes,
    SystemMetricsSnapshot Metrics,
    double ElapsedMs);
