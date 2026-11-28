using System.Diagnostics;
using System.Security.Principal;

namespace ProcessAnalyzer.Services;

/// <summary>管理员权限检测与"以管理员身份重启"。</summary>
public static class ElevationService
{
    /// <summary>当前进程是否以管理员（已提升）令牌运行。</summary>
    public static bool IsElevated { get; } = DetectElevation();

    private static bool DetectElevation()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 以管理员身份重新启动本程序。成功返回 <c>true</c>，调用方应随后关闭当前实例；
    /// 用户在 UAC 提示中点击"否"时返回 <c>false</c>。
    /// </summary>
    public static bool TryRestartElevated(out string? error)
    {
        error = null;

        try
        {
            string? executable = Environment.ProcessPath;
            if (string.IsNullOrEmpty(executable))
            {
                error = "无法确定当前可执行文件路径。";
                return false;
            }

            var startInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory,
            };

            Process? started = Process.Start(startInfo);
            return started is not null;
        }
        catch (Exception ex)
        {
            // 用户取消 UAC 时抛出 Win32Exception(1223)。
            error = ex.Message;
            return false;
        }
    }
}
