using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using ProcessAnalyzer.Models;

namespace ProcessAnalyzer.Services;

/// <summary>进程操作结果。</summary>
public readonly record struct ProcessActionResult(bool Success, int AffectedCount, string Message)
{
    public static ProcessActionResult Ok(int count, string message) => new(true, count, message);

    public static ProcessActionResult Fail(string message) => new(false, 0, message);
}

/// <summary>
/// 进程干预操作（结束进程 / 结束进程树 / 打开文件位置）。
/// 面向 System / Registry 等不可终止进程时返回失败结果而不是抛出异常。
/// </summary>
public sealed class ProcessActionService
{
    /// <summary>系统保留 PID，不允许干预。</summary>
    private static readonly HashSet<int> ReservedPids = new() { 0, 4 };

    /// <summary>Windows 关键进程：强制结束后系统会立即崩溃，一律阻止。</summary>
    private static readonly HashSet<string> CriticalNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe",
        "smss.exe", "System", "Registry", "Memory Compression", "System Idle Process",
    };

    /// <summary>该进程是否被保护（界面据此给出风险提示）。</summary>
    public static bool IsCritical(string name, int pid) => pid <= 4 || CriticalNames.Contains(name);

    public ProcessActionResult Kill(ProcessInfo info)
    {
        int pid = info.Pid;
        string name = info.Name;

        if (IsCritical(name, pid))
        {
            return ProcessActionResult.Fail(
                pid <= 4
                    ? $"PID {pid}（{name}）是系统保留进程，无法结束。"
                    : $"{name} 是 Windows 关键系统进程，强制结束会导致系统立即崩溃重启，已阻止该操作。");
        }

        if (pid == Environment.ProcessId)
        {
            return ProcessActionResult.Fail("不能结束本程序自身。");
        }

        try
        {
            using Process process = Process.GetProcessById(pid);
            process.Kill();
            process.WaitForExit(3000);
            return ProcessActionResult.Ok(1, $"已结束进程 {name}（PID {pid}）。");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return ProcessActionResult.Fail($"结束进程失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 结束整棵进程树：先由 Toolhelp32 进程表建立父子关系，再从最深的子进程开始逐级结束，
    /// 避免父进程先退出导致子进程被孤儿化。
    /// </summary>
    public ProcessActionResult KillTree(ProcessInfo root)
    {
        if (IsCritical(root.Name, root.Pid))
        {
            return ProcessActionResult.Fail($"{root.Name}（PID {root.Pid}）是系统关键进程，已阻止结束进程树操作。");
        }

        if (root.Pid == Environment.ProcessId)
        {
            return ProcessActionResult.Fail("不能结束本程序自身。");
        }

        List<int> order = BuildKillOrder(root.Pid);
        int killed = 0;
        var failures = new List<string>();

        foreach (int pid in order)
        {
            if (pid == Environment.ProcessId || ReservedPids.Contains(pid))
            {
                continue;
            }

            try
            {
                using Process process = Process.GetProcessById(pid);
                process.Kill();
                killed++;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
            {
                failures.Add($"PID {pid}: {ex.Message}");
            }
        }

        if (killed == 0)
        {
            return ProcessActionResult.Fail($"结束进程树失败：{string.Join("；", failures.DefaultIfEmpty("未找到可终止的进程"))}");
        }

        string message = $"已结束进程树，共终止 {killed} 个进程（根进程 {root.Name}）。";
        if (failures.Count > 0)
        {
            message += $" 另有 {failures.Count} 个进程因权限不足被跳过。";
        }

        return ProcessActionResult.Ok(killed, message);
    }

    /// <summary>返回"子进程优先"的终止顺序（根进程在最后）。</summary>
    public static List<int> BuildKillOrder(int rootPid)
    {
        Dictionary<int, ToolhelpProcessEntry> table = NativeQuery.ReadProcessTable();

        var childrenByParent = new Dictionary<int, List<int>>(table.Count);
        foreach (KeyValuePair<int, ToolhelpProcessEntry> pair in table)
        {
            if (pair.Key == pair.Value.ParentPid)
            {
                continue;
            }

            if (!childrenByParent.TryGetValue(pair.Value.ParentPid, out List<int>? children))
            {
                childrenByParent[pair.Value.ParentPid] = children = new List<int>();
            }

            children.Add(pair.Key);
        }

        // 广度优先收集全部后代，最后整体反转得到"叶子先行、根最后"的顺序。
        var order = new List<int> { rootPid };
        var visited = new HashSet<int> { rootPid };
        var queue = new Queue<int>();
        queue.Enqueue(rootPid);

        while (queue.Count > 0)
        {
            int current = queue.Dequeue();
            if (!childrenByParent.TryGetValue(current, out List<int>? children))
            {
                continue;
            }

            foreach (int child in children)
            {
                if (visited.Add(child))
                {
                    order.Add(child);
                    queue.Enqueue(child);
                }
            }
        }

        order.Reverse();
        return order;
    }

    /// <summary>在资源管理器中选中该文件。</summary>
    public bool OpenFileLocation(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
            {
                UseShellExecute = true,
            };
            Process.Start(startInfo);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
