using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using ProcessAnalyzer.Models;

namespace ProcessAnalyzer.Services;

/// <summary>Toolhelp32 进程表条目。</summary>
internal readonly record struct ToolhelpProcessEntry(string Name, int ParentPid, int ThreadCount);

/// <summary>
/// 对 <see cref="NativeMethods"/> 的高层封装：把原生调用包装成"永不抛出"的查询方法，
/// 任何权限问题都退化为 <c>null</c> / 默认值，由上层决定如何展示。
/// </summary>
internal static class NativeQuery
{
    /// <summary>系统关键进程名称（即使能拿到路径也按"系统保护"标识展示）。</summary>
    private static readonly HashSet<string> CriticalProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "System Idle Process", "Idle", "Registry", "Memory Compression",
        "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe",
        "lsass.exe", "lsaiso.exe", "svchost.exe", "fontdrvhost.exe", "dwm.exe",
        "MsMpEng.exe", "SecurityHealthService.exe", "SgrmBroker.exe", "WmiPrvSE.exe",
    };

    internal static bool IsCriticalProcess(string name) => CriticalProcessNames.Contains(name);

    #region Toolhelp32 - 进程表

    /// <summary>
    /// 读取全系统进程表（PID → 父 PID / 名称 / 线程数）。
    /// 这是获取父进程 ID（PPID）的唯一可靠途径：托管的 <see cref="Process"/> 类并不暴露父进程。
    /// </summary>
    internal static Dictionary<int, ToolhelpProcessEntry> ReadProcessTable()
    {
        var table = new Dictionary<int, ToolhelpProcessEntry>(512);
        IntPtr snapshot = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
        if (snapshot == NativeMethods.INVALID_HANDLE_VALUE)
        {
            return table;
        }

        try
        {
            var entry = new NativeMethods.PROCESSENTRY32W
            {
                dwSize = (uint)Marshal.SizeOf<NativeMethods.PROCESSENTRY32W>(),
                szExeFile = string.Empty,
            };

            if (!NativeMethods.Process32FirstW(snapshot, ref entry))
            {
                return table;
            }

            do
            {
                int pid = (int)entry.th32ProcessID;
                table[pid] = new ToolhelpProcessEntry(
                    entry.szExeFile ?? string.Empty,
                    (int)entry.th32ParentProcessID,
                    (int)entry.cntThreads);
            }
            while (NativeMethods.Process32NextW(snapshot, ref entry));
        }
        finally
        {
            NativeMethods.CloseHandle(snapshot);
        }

        return table;
    }

    #endregion

    #region Toolhelp32 - 模块表

    /// <summary>
    /// 枚举指定进程加载的模块。返回 <c>null</c> 表示权限受限（例如受保护进程）。
    /// 优先使用 Toolhelp32（可同时覆盖 WOW64 进程），失败时回退到托管 <see cref="Process.Modules"/>。
    /// </summary>
    internal static List<ModuleInfo>? ReadModules(int pid)
    {
        List<ModuleInfo>? modules = ReadModulesViaToolhelp(pid);
        if (modules is { Count: > 0 })
        {
            return modules;
        }

        return ReadModulesViaManaged(pid);
    }

    private static List<ModuleInfo>? ReadModulesViaToolhelp(int pid)
    {
        // 目标进程在枚举过程中可能正在加载 / 卸载 DLL，快照会返回 ERROR_BAD_LENGTH，重试若干次。
        for (int attempt = 0; attempt < 4; attempt++)
        {
            IntPtr snapshot = NativeMethods.CreateToolhelp32Snapshot(
                NativeMethods.TH32CS_SNAPMODULE | NativeMethods.TH32CS_SNAPMODULE32,
                (uint)pid);

            if (snapshot == NativeMethods.INVALID_HANDLE_VALUE)
            {
                if (Marshal.GetLastWin32Error() == NativeMethods.ERROR_BAD_LENGTH)
                {
                    Thread.Sleep(15);
                    continue;
                }

                return null;
            }

            try
            {
                var entry = new NativeMethods.MODULEENTRY32W
                {
                    dwSize = (uint)Marshal.SizeOf<NativeMethods.MODULEENTRY32W>(),
                    szModule = string.Empty,
                    szExePath = string.Empty,
                };

                var list = new List<ModuleInfo>(128);
                if (!NativeMethods.Module32FirstW(snapshot, ref entry))
                {
                    return list;
                }

                do
                {
                    list.Add(new ModuleInfo
                    {
                        Name = entry.szModule ?? string.Empty,
                        BaseAddress = (ulong)entry.modBaseAddr.ToInt64(),
                        SizeBytes = entry.modBaseSize,
                        Path = string.IsNullOrEmpty(entry.szExePath) ? null : entry.szExePath,
                    });
                }
                while (NativeMethods.Module32NextW(snapshot, ref entry));

                return list;
            }
            finally
            {
                NativeMethods.CloseHandle(snapshot);
            }
        }

        return null;
    }

    private static List<ModuleInfo>? ReadModulesViaManaged(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            var modules = new List<ModuleInfo>(128);
            foreach (ProcessModule module in process.Modules)
            {
                try
                {
                    modules.Add(new ModuleInfo
                    {
                        Name = module.ModuleName,
                        BaseAddress = (ulong)module.BaseAddress.ToInt64(),
                        SizeBytes = module.ModuleMemorySize,
                        Path = TryGet(() => module.FileName),
                    });
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    // 单个模块信息不可读时跳过，不影响整体列表。
                }
            }

            return modules;
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            return null;
        }
    }

    #endregion

    #region 进程属性查询

    /// <summary>通过 <c>QueryFullProcessImageName</c> 取得完整映像路径（需要的权限最低）。</summary>
    internal static string? QueryImagePath(IntPtr processHandle)
    {
        if (processHandle == IntPtr.Zero)
        {
            return null;
        }

        var buffer = new StringBuilder(1024);
        uint size = (uint)buffer.Capacity;
        if (NativeMethods.QueryFullProcessImageNameW(processHandle, 0, buffer, ref size))
        {
            return buffer.ToString();
        }

        return null;
    }

    /// <summary>
    /// 判断进程架构：优先 <c>IsWow64Process2</c>（Win10 1709+），
    /// 失败时退回"是否运行于 WOW64" + 操作系统位数推断。
    /// </summary>
    internal static string QueryArchitecture(IntPtr processHandle)
    {
        if (processHandle == IntPtr.Zero)
        {
            return "—";
        }

        try
        {
            if (NativeMethods.IsWow64Process2(processHandle, out ushort processMachine, out ushort nativeMachine))
            {
                if (processMachine == NativeMethods.IMAGE_FILE_MACHINE_UNKNOWN)
                {
                    // 与操作系统架构一致
                    return nativeMachine switch
                    {
                        NativeMethods.IMAGE_FILE_MACHINE_AMD64 => "x64",
                        NativeMethods.IMAGE_FILE_MACHINE_ARM64 => "ARM64",
                        NativeMethods.IMAGE_FILE_MACHINE_I386 => "x86",
                        _ => "—",
                    };
                }

                return processMachine switch
                {
                    NativeMethods.IMAGE_FILE_MACHINE_I386 => "x86",
                    NativeMethods.IMAGE_FILE_MACHINE_AMD64 => "x64",
                    NativeMethods.IMAGE_FILE_MACHINE_ARM64 => "ARM64",
                    NativeMethods.IMAGE_FILE_MACHINE_ARM64EC => "ARM64EC",
                    NativeMethods.IMAGE_FILE_MACHINE_ARMNT => "ARM",
                    _ => "—",
                };
            }
        }
        catch (EntryPointNotFoundException)
        {
            // 老版本 Windows：走 IsWow64Process 分支。
        }

        try
        {
            if (NativeMethods.IsWow64Process(processHandle, out bool isWow64))
            {
                if (isWow64)
                {
                    return "x86";
                }

                return Environment.Is64BitOperatingSystem ? "x64" : "x86";
            }
        }
        catch (EntryPointNotFoundException)
        {
        }

        return "—";
    }

    /// <summary>进程是否为 32 位（用于选择 PEB 结构布局）。</summary>
    internal static bool IsWow64Process(IntPtr processHandle)
    {
        try
        {
            return NativeMethods.IsWow64Process(processHandle, out bool isWow64) && isWow64;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>进程令牌是否被提升（管理员）。</summary>
    internal static bool QueryIsElevated(IntPtr processHandle)
    {
        if (!NativeMethods.OpenProcessToken(processHandle, NativeMethods.TOKEN_QUERY, out IntPtr token))
        {
            return false;
        }

        try
        {
            int size = sizeof(int);
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (NativeMethods.GetTokenInformation(token, NativeMethods.TokenElevation, buffer, size, ref size))
                {
                    return Marshal.ReadInt32(buffer) != 0;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            NativeMethods.CloseHandle(token);
        }

        return false;
    }

    /// <summary>查询进程所属用户，形如 <c>DOMAIN\user</c>；失败返回 <c>null</c>。</summary>
    internal static string? QueryOwner(IntPtr processHandle)
    {
        if (!NativeMethods.OpenProcessToken(processHandle, NativeMethods.TOKEN_QUERY, out IntPtr token))
        {
            return null;
        }

        try
        {
            int size = 0;
            NativeMethods.GetTokenInformation(token, NativeMethods.TokenUser, IntPtr.Zero, 0, ref size);
            if (size <= 0)
            {
                return null;
            }

            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!NativeMethods.GetTokenInformation(token, NativeMethods.TokenUser, buffer, size, ref size))
                {
                    return null;
                }

                // TOKEN_USER { SID_AND_ATTRIBUTES { PSID Sid; DWORD Attributes; } }
                IntPtr sid = Marshal.ReadIntPtr(buffer);
                return LookupAccountName(sid);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            NativeMethods.CloseHandle(token);
        }
    }

    private static string? LookupAccountName(IntPtr sid)
    {
        int nameLength = 0;
        int domainLength = 0;
        NativeMethods.LookupAccountSidW(null, sid, null, ref nameLength, null, ref domainLength, out _);
        if (nameLength <= 0)
        {
            return null;
        }

        var name = new StringBuilder(nameLength);
        var domain = new StringBuilder(Math.Max(domainLength, 1));
        if (!NativeMethods.LookupAccountSidW(null, sid, name, ref nameLength, domain, ref domainLength, out _))
        {
            return null;
        }

        return domain.Length > 0 ? $"{domain}\\{name}" : name.ToString();
    }

    /// <summary>
    /// 取得完整命令行。优先 <c>ProcessCommandLineInformation</c>（Win8.1+，需要 QUERY_LIMITED 权限），
    /// 失败时回退到直接读取目标进程 PEB 中的 <c>RTL_USER_PROCESS_PARAMETERS</c>（需要 VM_READ 权限）。
    /// </summary>
    internal static string? QueryCommandLine(IntPtr processHandle, int pid)
    {
        if (processHandle == IntPtr.Zero)
        {
            return null;
        }

        string? commandLine = QueryCommandLineViaInformationClass(processHandle);
        if (commandLine is not null)
        {
            return commandLine;
        }

        // PEB 回退需要读取目标进程内存，单独申请一个权限更高的句柄。
        IntPtr vmHandle = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_QUERY_INFORMATION | NativeMethods.PROCESS_VM_READ,
            false,
            pid);

        if (vmHandle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return QueryCommandLineViaPeb(vmHandle);
        }
        finally
        {
            NativeMethods.CloseHandle(vmHandle);
        }
    }

    private static string? QueryCommandLineViaInformationClass(IntPtr processHandle)
    {
        int required = 0;
        int status = NativeMethods.NtQueryInformationProcess(
            processHandle,
            NativeMethods.ProcessCommandLineInformation,
            IntPtr.Zero,
            0,
            ref required);

        if (status == 0 || required <= 0 || required > 0x100000)
        {
            return null;
        }

        IntPtr buffer = Marshal.AllocHGlobal(required);
        try
        {
            status = NativeMethods.NtQueryInformationProcess(
                processHandle,
                NativeMethods.ProcessCommandLineInformation,
                buffer,
                required,
                ref required);

            if (status < 0)
            {
                return null;
            }

            var unicode = Marshal.PtrToStructure<NativeMethods.UNICODE_STRING>(buffer);
            return ReadUnicodeString(unicode, buffer, required);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? QueryCommandLineViaPeb(IntPtr processHandle)
    {
        bool isWow64 = IsWow64Process(processHandle);
        int pointerSize = isWow64 ? 4 : IntPtr.Size;

        // PROCESS_BASIC_INFORMATION：取 PEB 基址（x64 偏移 0x08，x86 偏移 0x04）
        int pbiSize = isWow64 ? 24 : (IntPtr.Size == 8 ? 48 : 24);
        IntPtr pbi = Marshal.AllocHGlobal(pbiSize);
        try
        {
            int returned = 0;
            if (NativeMethods.NtQueryInformationProcess(processHandle, NativeMethods.ProcessBasicInformation, pbi, pbiSize, ref returned) < 0)
            {
                return null;
            }

            IntPtr pebAddress = pointerSize == 8
                ? Marshal.ReadIntPtr(pbi, 0x08)
                : new IntPtr(Marshal.ReadInt32(pbi, 0x04));

            if (pebAddress == IntPtr.Zero)
            {
                return null;
            }

            // PEB.ProcessParameters：x64 偏移 0x20，x86 偏移 0x10
            IntPtr parametersPointer = pebAddress + (pointerSize == 8 ? 0x20 : 0x10);
            if (!TryReadIntPtr(processHandle, parametersPointer, pointerSize, out IntPtr parameters) || parameters == IntPtr.Zero)
            {
                return null;
            }

            // RTL_USER_PROCESS_PARAMETERS.CommandLine：x64 偏移 0x70，x86 偏移 0x40
            IntPtr commandLineAddress = parameters + (pointerSize == 8 ? 0x70 : 0x40);
            if (!TryReadUnicodeString(processHandle, commandLineAddress, out ushort length, out IntPtr stringAddress) || length == 0)
            {
                return null;
            }

            if (!TryReadProcessMemory(processHandle, stringAddress, length, out byte[]? bytes) || bytes is null)
            {
                return null;
            }

            string text = Encoding.Unicode.GetString(bytes).TrimEnd('\0');
            return IsPlausibleCommandLine(text) ? text : null;
        }
        finally
        {
            Marshal.FreeHGlobal(pbi);
        }
    }

    private static bool TryReadIntPtr(IntPtr processHandle, IntPtr address, int pointerSize, out IntPtr value)
    {
        value = IntPtr.Zero;
        if (!TryReadProcessMemory(processHandle, address, pointerSize, out byte[]? bytes) || bytes is null)
        {
            return false;
        }

        value = pointerSize == 8
            ? new IntPtr(BitConverter.ToInt64(bytes, 0))
            : new IntPtr(BitConverter.ToInt32(bytes, 0));
        return true;
    }

    private static bool TryReadUnicodeString(IntPtr processHandle, IntPtr address, out ushort length, out IntPtr buffer)
    {
        length = 0;
        buffer = IntPtr.Zero;
        // UNICODE_STRING { USHORT Length; USHORT MaximumLength; PWSTR Buffer; }
        int size = IntPtr.Size == 8 ? 16 : 8;
        if (!TryReadProcessMemory(processHandle, address, size, out byte[]? bytes) || bytes is null)
        {
            return false;
        }

        length = BitConverter.ToUInt16(bytes, 0);
        buffer = IntPtr.Size == 8
            ? new IntPtr(BitConverter.ToInt64(bytes, 8))
            : new IntPtr(BitConverter.ToInt32(bytes, 4));
        return length > 0 && length <= 0x8000;
    }

    private static bool TryReadProcessMemory(IntPtr processHandle, IntPtr address, int size, out byte[]? bytes)
    {
        bytes = null;
        if (size <= 0 || size > 0x10000)
        {
            return false;
        }

        // 需要 PROCESS_VM_READ 权限；调用方用 QUERY_LIMITED 打开的句柄无法读取内存，这里单独申请。
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (NativeMethods.ReadProcessMemory(processHandle, address, buffer, (IntPtr)size, out IntPtr read) && read.ToInt64() == size)
            {
                bytes = new byte[size];
                Marshal.Copy(buffer, bytes, 0, size);
                return true;
            }

            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? ReadUnicodeString(NativeMethods.UNICODE_STRING unicode, IntPtr bufferBase, int bufferLength)
    {
        if (unicode.Length == 0 || unicode.Length > 0x8000 || unicode.Buffer == IntPtr.Zero)
        {
            return null;
        }

        long start = bufferBase.ToInt64();
        long end = start + bufferLength;
        long pointer = unicode.Buffer.ToInt64();

        // 内核通常把字符串放在同一块返回缓冲区中紧随结构体之后。
        if (pointer < start || pointer + unicode.Length > end)
        {
            return null;
        }

        string text = Marshal.PtrToStringUni(unicode.Buffer, unicode.Length / 2) ?? string.Empty;
        text = text.TrimEnd('\0');
        return IsPlausibleCommandLine(text) ? text : null;
    }

    private static bool IsPlausibleCommandLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (char ch in text)
        {
            if (char.IsControl(ch) && ch is not ('\t' or '\r' or '\n'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 用 <c>SendMessageTimeout(WM_NULL, 120ms)</c> 判断拥有窗口的进程是否响应，
    /// 比 <see cref="Process.Responding"/> 的 5 秒超时安全得多。
    /// </summary>
    internal static bool IsWindowResponding(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero)
        {
            return true;
        }

        try
        {
            IntPtr result = NativeMethods.SendMessageTimeoutW(
                windowHandle,
                NativeMethods.WM_NULL,
                IntPtr.Zero,
                IntPtr.Zero,
                NativeMethods.SMTO_ABORTIFHUNG | NativeMethods.SMTO_BLOCK,
                120,
                out _);

            return result != IntPtr.Zero;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>
    /// 一次性枚举所有顶层可见窗口，建立 PID → 主窗口句柄映射。
    /// 相比逐进程访问 <see cref="Process.MainWindowHandle"/>（每次都全量枚举窗口），开销低得多。
    /// </summary>
    internal static Dictionary<int, IntPtr> ReadTopLevelWindows()
    {
        var map = new Dictionary<int, IntPtr>(256);
        try
        {
            NativeMethods.EnumWindows((hwnd, _) =>
            {
                if (!NativeMethods.IsWindowVisible(hwnd))
                {
                    return true;
                }

                // 只认无属主的顶层窗口，行为与 Process.MainWindowHandle 一致。
                if (NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER) != IntPtr.Zero)
                {
                    return true;
                }

                NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != 0)
                {
                    map.TryAdd((int)pid, hwnd);
                }

                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            // 枚举失败不影响主流程（仅退化为"无窗口"）。
        }

        return map;
    }

    #endregion

    /// <summary>统一的"可恢复异常"判断：权限不足、进程已退出、API 不支持均视为可恢复。</summary>
    internal static bool IsRecoverable(Exception ex) => ex switch
    {
        Win32Exception => true,
        UnauthorizedAccessException => true,
        InvalidOperationException => true,
        NotSupportedException => true,
        ArgumentException => true,
        _ => false,
    };

    internal static T? TryGet<T>(Func<T> getter)
    {
        try
        {
            return getter();
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            return default;
        }
    }
}
