using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ProcessAnalyzer.Models;

namespace ProcessAnalyzer.Services;

/// <summary>
/// 进程采样引擎（Service 层核心）。
/// <para>
/// 职责：<br/>
/// 1. 用 Toolhelp32 取得全系统进程表（父进程 ID 的唯一来源）；<br/>
/// 2. 用托管 <see cref="Process"/> 读取资源占用；<br/>
/// 3. 用 P/Invoke（QueryFullProcessImageName / IsWow64Process2 / EnumWindows）补全受限进程信息；<br/>
/// 4. 基于前后两次采样时间差精确计算 CPU 使用率。
/// </para>
/// 本类不抛异常：任何单个进程的失败都只影响该进程的可读字段。
/// </summary>
public sealed class ProcessSnapshotService
{
    /// <summary>单个进程的 CPU 采样基线。</summary>
    private readonly record struct CpuBaseline(ulong CpuTicks, long TimestampMs, long StartTicks);

    private readonly ProcessIconService _iconService;

    /// <summary>单调时钟，用于计算采样间隔（不受系统时间调整影响）。</summary>
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    /// <summary>上一次采样时各进程的 CPU 累计时间基线。</summary>
    private readonly Dictionary<int, CpuBaseline> _baselines = new(512);

    private ulong _previousIdle;
    private ulong _previousKernel;
    private ulong _previousUser;
    private bool _hasSystemBaseline;

    public ProcessSnapshotService(ProcessIconService? iconService = null)
        => _iconService = iconService ?? new ProcessIconService();

    /// <summary>执行一次完整采样。必须在单一后台线程上顺序调用（本类不是线程安全的）。</summary>
    public ProcessCaptureResult Capture()
    {
        var stopwatch = Stopwatch.StartNew();
        Dictionary<int, ToolhelpProcessEntry> processTable = NativeQuery.ReadProcessTable();
        Dictionary<int, IntPtr> windows = NativeQuery.ReadTopLevelWindows();

        var samples = new List<ProcessSample>(processTable.Count + 8);
        var nextBaselines = new Dictionary<int, CpuBaseline>(processTable.Count + 8);
        long nowMs = _clock.ElapsedMilliseconds;

        Process[] processes = Process.GetProcesses();
        try
        {
            foreach (Process process in processes)
            {
                ProcessSample? sample = SampleProcess(process, processTable, windows, nowMs, nextBaselines);
                if (sample is not null)
                {
                    samples.Add(sample);
                }
            }
        }
        finally
        {
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }

        // 用本次采样重建基线表：已退出进程的条目自然被丢弃，避免字典无限增长。
        _baselines.Clear();
        foreach (KeyValuePair<int, CpuBaseline> pair in nextBaselines)
        {
            _baselines[pair.Key] = pair.Value;
        }

        SystemMetricsSnapshot metrics = BuildSystemMetrics(samples);
        return new ProcessCaptureResult(samples, metrics, stopwatch.Elapsed.TotalMilliseconds);
    }

    private ProcessSample? SampleProcess(
        Process process,
        Dictionary<int, ToolhelpProcessEntry> processTable,
        Dictionary<int, IntPtr> windows,
        long nowMs,
        Dictionary<int, CpuBaseline> nextBaselines)
    {
        int pid;
        try
        {
            pid = process.Id;
        }
        catch (Exception ex) when (NativeQuery.IsRecoverable(ex))
        {
            return null;
        }

        if (pid <= 4)
        {
            // PID 0 / 4 是内核伪进程，不可能取得用户态数据，直接构造最小样本。
            return new ProcessSample
            {
                Pid = pid,
                Name = pid == 0 ? "System Idle Process" : "System",
                ParentPid = 0,
                Architecture = Environment.Is64BitOperatingSystem ? "x64" : "x86",
                SessionId = 0,
                IsProtected = true,
                ThreadCount = processTable.TryGetValue(pid, out ToolhelpProcessEntry pseudo) ? pseudo.ThreadCount : 0,
            };
        }

        processTable.TryGetValue(pid, out ToolhelpProcessEntry entry);

        string name = string.IsNullOrWhiteSpace(entry.Name) ? SafeProcessName(process) : entry.Name;
        int parentPid = entry.ParentPid;
        int threadCount = entry.ThreadCount;

        if (threadCount <= 0)
        {
            threadCount = NativeQuery.TryGet(() => process.Threads.Count);
        }

        int handleCount = NativeQuery.TryGet(() => process.HandleCount);
        double workingSetMb = SafeMegaBytes(() => process.WorkingSet64);
        double privateMb = SafeMegaBytes(() => process.PrivateMemorySize64);
        int sessionId = NativeQuery.TryGet(() => process.SessionId);
        string priorityClass = ReadPriorityClass(process);

        // ---- CPU：TotalProcessorTime 增量 / 采样间隔 / 逻辑核心数 ----
        ulong cpuTicks = 0;
        DateTime? startTime = null;
        bool cpuReadable = true;

        try
        {
            cpuTicks = (ulong)process.TotalProcessorTime.Ticks;
            startTime = process.StartTime;
        }
        catch (Exception ex) when (NativeQuery.IsRecoverable(ex))
        {
            cpuReadable = false;
        }

        double cpuPercent = 0;
        if (cpuReadable && cpuTicks > 0)
        {
            long startTicks = startTime?.Ticks ?? 0;

            // 同一 PID 可能被新进程复用：启动时间不同则丢弃旧基线，避免出现荒谬的 CPU 值。
            if (_baselines.TryGetValue(pid, out CpuBaseline baseline) && baseline.StartTicks == startTicks)
            {
                double elapsedSeconds = (nowMs - baseline.TimestampMs) / 1000.0;
                if (elapsedSeconds > 0.05 && cpuTicks >= baseline.CpuTicks)
                {
                    double deltaSeconds = (cpuTicks - baseline.CpuTicks) / (double)TimeSpan.TicksPerSecond;
                    cpuPercent = Math.Clamp(deltaSeconds / elapsedSeconds / Environment.ProcessorCount * 100.0, 0, 100);
                }
            }

            nextBaselines[pid] = new CpuBaseline(cpuTicks, nowMs, startTicks);
        }

        // ---- 映像路径 / 架构：单个句柄内完成，失败不重试 ----
        string? imagePath = null;
        string architecture = "—";
        IntPtr handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle != IntPtr.Zero)
        {
            try
            {
                imagePath = NativeQuery.QueryImagePath(handle);
                architecture = NativeQuery.QueryArchitecture(handle);
            }
            finally
            {
                NativeMethods.CloseHandle(handle);
            }
        }

        if (imagePath is null)
        {
            // 回退：托管 API（对本进程、同权限进程通常可用）。
            imagePath = NativeQuery.TryGet(() => process.MainModule?.FileName);
        }

        // ---- 窗口 / 响应状态 ----
        bool hasWindow = windows.TryGetValue(pid, out IntPtr windowHandle);
        bool isResponding = !hasWindow || NativeQuery.IsWindowResponding(windowHandle);

        return new ProcessSample
        {
            Pid = pid,
            Name = name,
            ParentPid = parentPid,
            SessionId = sessionId,
            Architecture = architecture,
            CpuPercent = Math.Round(cpuPercent, 1),
            WorkingSetMB = Math.Round(workingSetMb, 1),
            PrivateMemoryMB = Math.Round(privateMb, 1),
            ThreadCount = threadCount,
            HandleCount = handleCount,
            PriorityClass = priorityClass,
            StartTime = startTime,
            IsResponding = isResponding,
            HasWindow = hasWindow,
            ImagePath = imagePath,
            IsProtected = imagePath is null || NativeQuery.IsCriticalProcess(name) || pid <= 4,
            Icon = _iconService.GetIcon(imagePath),
        };
    }

    private SystemMetricsSnapshot BuildSystemMetrics(IReadOnlyList<ProcessSample> samples)
    {
        int totalThreads = 0;
        long totalHandles = 0;
        foreach (ProcessSample sample in samples)
        {
            totalThreads += sample.ThreadCount;
            totalHandles += sample.HandleCount;
        }

        double cpuPercent = ReadSystemCpuPercent();

        ulong totalBytes = 0;
        ulong availableBytes = 0;
        ulong usedBytes = 0;
        var memory = NativeMethods.MEMORYSTATUSEX.Create();
        if (NativeMethods.GlobalMemoryStatusEx(ref memory))
        {
            totalBytes = memory.ullTotalPhys;
            availableBytes = memory.ullAvailPhys;
            usedBytes = totalBytes > availableBytes ? totalBytes - availableBytes : 0;
        }

        return new SystemMetricsSnapshot(
            samples.Count,
            totalThreads,
            totalHandles,
            Math.Round(cpuPercent, 1),
            usedBytes,
            totalBytes,
            availableBytes);
    }

    /// <summary>基于 GetSystemTimes 前后差值计算整机 CPU 占用率（kernel 时间包含 idle）。</summary>
    private double ReadSystemCpuPercent()
    {
        if (!NativeMethods.GetSystemTimes(out NativeMethods.FILETIME idle, out NativeMethods.FILETIME kernel, out NativeMethods.FILETIME user))
        {
            return 0;
        }

        ulong idleTicks = idle.ToUInt64();
        ulong kernelTicks = kernel.ToUInt64();
        ulong userTicks = user.ToUInt64();

        double percent = 0;
        if (_hasSystemBaseline)
        {
            ulong idleDelta = idleTicks >= _previousIdle ? idleTicks - _previousIdle : 0;
            ulong kernelDelta = kernelTicks >= _previousKernel ? kernelTicks - _previousKernel : 0;
            ulong userDelta = userTicks >= _previousUser ? userTicks - _previousUser : 0;
            ulong totalDelta = kernelDelta + userDelta;

            if (totalDelta > 0)
            {
                percent = (1.0 - idleDelta / (double)totalDelta) * 100.0;
                percent = Math.Clamp(percent, 0, 100);
            }
        }

        _previousIdle = idleTicks;
        _previousKernel = kernelTicks;
        _previousUser = userTicks;
        _hasSystemBaseline = true;
        return percent;
    }

    private static string SafeProcessName(Process process)
    {
        string? name = NativeQuery.TryGet(() => process.ProcessName);
        return string.IsNullOrEmpty(name) ? $"PID {process.Id}" : name + ".exe";
    }

    private static string ReadPriorityClass(Process process)
    {
        try
        {
            return process.PriorityClass switch
            {
                ProcessPriorityClass.Idle => "Idle",
                ProcessPriorityClass.BelowNormal => "BelowNormal",
                ProcessPriorityClass.Normal => "Normal",
                ProcessPriorityClass.AboveNormal => "AboveNormal",
                ProcessPriorityClass.High => "High",
                ProcessPriorityClass.RealTime => "RealTime",
                _ => "—",
            };
        }
        catch (Exception ex) when (NativeQuery.IsRecoverable(ex))
        {
            return "—";
        }
    }

    private static double SafeMegaBytes(Func<long> getter)
    {
        try
        {
            return getter() / 1024.0 / 1024.0;
        }
        catch (Exception ex) when (NativeQuery.IsRecoverable(ex))
        {
            return 0;
        }
    }
}
