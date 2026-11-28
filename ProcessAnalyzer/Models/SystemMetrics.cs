using System.Globalization;

namespace ProcessAnalyzer.Models;

/// <summary>全局系统资源摘要（顶部状态概览栏），随每次采样就地更新。</summary>
public sealed class SystemMetrics : ObservableObject
{
    private const double BytesPerGb = 1024d * 1024 * 1024;

    private int _totalProcesses;
    public int TotalProcesses
    {
        get => _totalProcesses;
        set => SetProperty(ref _totalProcesses, value);
    }

    private int _totalThreads;
    public int TotalThreads
    {
        get => _totalThreads;
        set => SetProperty(ref _totalThreads, value);
    }

    private long _totalHandles;
    public long TotalHandles
    {
        get => _totalHandles;
        set
        {
            if (SetProperty(ref _totalHandles, value))
            {
                OnPropertyChanged(nameof(TotalHandlesText));
            }
        }
    }

    private double _cpuPercent;
    public double CpuPercent
    {
        get => _cpuPercent;
        set
        {
            if (SetProperty(ref _cpuPercent, value))
            {
                OnPropertyChanged(nameof(CpuPercentText));
            }
        }
    }

    private ulong _memoryUsedBytes;
    public ulong MemoryUsedBytes
    {
        get => _memoryUsedBytes;
        set
        {
            if (SetProperty(ref _memoryUsedBytes, value))
            {
                OnPropertyChanged(nameof(MemoryPercent));
                OnPropertyChanged(nameof(MemoryPercentText));
                OnPropertyChanged(nameof(MemorySummary));
            }
        }
    }

    private ulong _memoryTotalBytes;
    public ulong MemoryTotalBytes
    {
        get => _memoryTotalBytes;
        set
        {
            if (SetProperty(ref _memoryTotalBytes, value))
            {
                OnPropertyChanged(nameof(MemoryPercent));
                OnPropertyChanged(nameof(MemoryPercentText));
                OnPropertyChanged(nameof(MemorySummary));
            }
        }
    }

    private ulong _memoryAvailableBytes;
    public ulong MemoryAvailableBytes
    {
        get => _memoryAvailableBytes;
        set => SetProperty(ref _memoryAvailableBytes, value);
    }

    public double MemoryPercent => MemoryTotalBytes == 0 ? 0 : MemoryUsedBytes * 100.0 / MemoryTotalBytes;

    public string CpuPercentText => CpuPercent.ToString("F1", CultureInfo.CurrentCulture) + "%";

    public string MemoryPercentText => MemoryPercent.ToString("F0", CultureInfo.CurrentCulture) + "%";

    /// <summary>形如 "62% (9.9/16.0 GB)"。</summary>
    public string MemorySummary =>
        $"{MemoryPercent:F0}% ({MemoryUsedBytes / BytesPerGb:F1}/{MemoryTotalBytes / BytesPerGb:F1} GB)";

    public string TotalHandlesText => TotalHandles.ToString("N0", CultureInfo.CurrentCulture);

    public void Apply(SystemMetricsSnapshot snapshot)
    {
        TotalProcesses = snapshot.TotalProcesses;
        TotalThreads = snapshot.TotalThreads;
        TotalHandles = snapshot.TotalHandles;
        CpuPercent = snapshot.CpuPercent;
        MemoryUsedBytes = snapshot.MemoryUsedBytes;
        MemoryTotalBytes = snapshot.MemoryTotalBytes;
        MemoryAvailableBytes = snapshot.MemoryAvailableBytes;
    }
}
