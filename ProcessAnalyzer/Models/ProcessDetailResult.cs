namespace ProcessAnalyzer.Models;

/// <summary>
/// 选中进程的深度透视结果（不可变 DTO）。由后台线程采集，
/// 由 <c>ProcessDetailViewModel</c> 在 UI 线程增量合并到可观察集合。
/// </summary>
public sealed record ProcessDetailResult
{
    public required int Pid { get; init; }

    public string Name { get; init; } = string.Empty;

    public string? ImagePath { get; init; }

    public string? CommandLine { get; init; }

    public string? Owner { get; init; }

    public string? Description { get; init; }

    public string? CompanyName { get; init; }

    public string? FileVersion { get; init; }

    public string? ProductName { get; init; }

    public DateTime? StartTime { get; init; }

    public TimeSpan? TotalProcessorTime { get; init; }

    public string PriorityClass { get; init; } = "—";

    public int SessionId { get; init; }

    public string Architecture { get; init; } = "—";

    public int ThreadCount { get; init; }

    public int HandleCount { get; init; }

    public double WorkingSetMB { get; init; }

    public double PrivateMemoryMB { get; init; }

    /// <summary>进程令牌是否被提升（以管理员身份运行）。</summary>
    public bool IsElevated { get; init; }

    /// <summary>是否成功取得模块列表（否则通常是权限受限）。</summary>
    public bool ModulesAccessible { get; init; }

    /// <summary>是否成功取得线程列表。</summary>
    public bool ThreadsAccessible { get; init; }

    public IReadOnlyList<ModuleInfo> Modules { get; init; } = Array.Empty<ModuleInfo>();

    public IReadOnlyList<ThreadInfo> Threads { get; init; } = Array.Empty<ThreadInfo>();
}
