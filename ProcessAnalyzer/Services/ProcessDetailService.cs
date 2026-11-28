using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using ProcessAnalyzer.Models;

namespace ProcessAnalyzer.Services;

/// <summary>
/// 进程深度透视服务：为选中进程加载映像信息、命令行、所属用户、模块（DLL）与线程列表。
/// 全部在后台线程执行，任何权限异常都被降级为"受限"标记而不是崩溃。
/// </summary>
public sealed class ProcessDetailService
{
    /// <summary>加载指定进程的详情。进程已退出或完全不可访问时返回 <c>null</c>。</summary>
    public ProcessDetailResult? Load(int pid, string fallbackName, string fallbackArchitecture)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(pid);
        }
        catch (Exception ex) when (NativeQuery.IsRecoverable(ex))
        {
            return null;
        }

        using (process)
        {
            try
            {
                return LoadCore(process, pid, fallbackName, fallbackArchitecture);
            }
            catch (Exception ex) when (NativeQuery.IsRecoverable(ex))
            {
                return null;
            }
        }
    }

    private static ProcessDetailResult LoadCore(Process process, int pid, string fallbackName, string fallbackArchitecture)
    {
        string name = NativeQuery.TryGet(() => process.ProcessName) is { Length: > 0 } managedName
            ? managedName + ".exe"
            : fallbackName;

        IntPtr handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        string? imagePath = null;
        string architecture = fallbackArchitecture;
        string? owner = null;
        bool isElevated = false;
        string? commandLine = null;

        if (handle != IntPtr.Zero)
        {
            try
            {
                imagePath = NativeQuery.QueryImagePath(handle);
                architecture = NativeQuery.QueryArchitecture(handle);
                owner = NativeQuery.QueryOwner(handle);
                isElevated = NativeQuery.QueryIsElevated(handle);
                commandLine = NativeQuery.QueryCommandLine(handle, pid);
            }
            finally
            {
                NativeMethods.CloseHandle(handle);
            }
        }

        imagePath ??= NativeQuery.TryGet(() => process.MainModule?.FileName);

        // 文件版本信息（文件描述 / 厂商 / 版本），失败不影响其他字段。
        string? description = null;
        string? company = null;
        string? fileVersion = null;
        string? productName = null;

        if (!string.IsNullOrEmpty(imagePath))
        {
            try
            {
                var versionInfo = FileVersionInfo.GetVersionInfo(imagePath);
                description = NullIfEmpty(versionInfo.FileDescription);
                company = NullIfEmpty(versionInfo.CompanyName);
                fileVersion = NullIfEmpty(versionInfo.FileVersion);
                productName = NullIfEmpty(versionInfo.ProductName);
            }
            catch (Exception ex) when (NativeQuery.IsRecoverable(ex) || ex is IOException)
            {
                // 忽略：部分系统文件没有版本资源。
            }
        }

        TimeSpan? processorTime = null;
        DateTime? startTime = null;
        try
        {
            processorTime = process.TotalProcessorTime;
            startTime = process.StartTime;
        }
        catch (Exception ex) when (NativeQuery.IsRecoverable(ex))
        {
        }

        List<ModuleInfo>? modules = null;
        bool modulesAccessible;
        try
        {
            modules = NativeQuery.ReadModules(pid);
        }
        catch (Exception ex) when (NativeQuery.IsRecoverable(ex))
        {
            modules = null;
        }

        modulesAccessible = modules is not null;

        // 降序排列便于查看最大的模块；同时保证刷新时顺序稳定（增量合并依赖它）。
        modules?.Sort(static (a, b) => b.SizeBytes.CompareTo(a.SizeBytes));

        List<ThreadInfo>? threads = null;
        bool threadsAccessible;
        try
        {
            threads = ReadThreads(process);
            threadsAccessible = true;
        }
        catch (Exception ex) when (NativeQuery.IsRecoverable(ex))
        {
            threadsAccessible = false;
        }

        threads?.Sort(static (a, b) => a.ThreadId.CompareTo(b.ThreadId));

        return new ProcessDetailResult
        {
            Pid = pid,
            Name = name,
            ImagePath = imagePath,
            CommandLine = commandLine,
            Owner = owner,
            Description = description,
            CompanyName = company,
            FileVersion = fileVersion,
            ProductName = productName,
            StartTime = startTime,
            TotalProcessorTime = processorTime,
            PriorityClass = ReadPriorityClass(process),
            SessionId = NativeQuery.TryGet(() => process.SessionId),
            Architecture = architecture,
            ThreadCount = NativeQuery.TryGet(() => process.Threads.Count),
            HandleCount = NativeQuery.TryGet(() => process.HandleCount),
            WorkingSetMB = Math.Round(SafeMegaBytes(() => process.WorkingSet64), 1),
            PrivateMemoryMB = Math.Round(SafeMegaBytes(() => process.PrivateMemorySize64), 1),
            ModulesAccessible = modulesAccessible,
            ThreadsAccessible = threadsAccessible,
            Modules = modules ?? new List<ModuleInfo>(),
            Threads = threads ?? new List<ThreadInfo>(),
            IsElevated = isElevated,
        };
    }

    private static List<ThreadInfo> ReadThreads(Process process)
    {
        var list = new List<ThreadInfo>(32);
        ProcessThreadCollection threads = process.Threads;
        foreach (ProcessThread thread in threads)
        {
            try
            {
                var info = new ThreadInfo(thread.Id)
                {
                    CurrentPriority = thread.CurrentPriority,
                    BasePriority = thread.BasePriority,
                    StartTime = NativeQuery.TryGet<DateTime?>(() => thread.StartTime),
                };

                // 线程状态与等待原因必须成对读取：状态不是 Wait 时 WaitReason 无意义且可能抛异常。
                try
                {
                    info.StateText = thread.ThreadState.ToString();
                    info.WaitReasonText = thread.ThreadState == System.Diagnostics.ThreadState.Wait
                        ? thread.WaitReason.ToString()
                        : "—";
                }
                catch (Exception ex) when (NativeQuery.IsRecoverable(ex))
                {
                    info.StateText = "Unknown";
                    info.WaitReasonText = "—";
                }

                info.CpuMilliseconds = Math.Round(NativeQuery.TryGet(() => thread.TotalProcessorTime).TotalMilliseconds, 1);
                list.Add(info);
            }
            catch (Exception ex) when (NativeQuery.IsRecoverable(ex))
            {
                // 线程枚举过程中进程可能已退出，跳过该线程。
            }
        }

        return list;
    }

    private static string ReadPriorityClass(Process process)
    {
        try
        {
            return process.PriorityClass.ToString();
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

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
