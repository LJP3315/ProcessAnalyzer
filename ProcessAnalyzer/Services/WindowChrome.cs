using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ProcessAnalyzer.Services;

/// <summary>
/// 窗口外观辅助：让系统标题栏跟随浅色 / 深色主题（Windows 10 20H1+ 的沉浸式深色标题栏）。
/// 老版本 Windows 上调用失败时静默忽略，仅保留系统默认标题栏。
/// </summary>
internal static class WindowChrome
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;

    [DllImport("dwmapi.dll", SetLastError = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RedrawWindow(IntPtr hWnd, IntPtr rect, IntPtr region, uint flags);

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint RdwFrame = 0x0400;
    private const uint RdwInvalidate = 0x0001;
    private const uint RdwUpdateNow = 0x0100;

    /// <summary>应用标题栏明暗。返回是否成功（便于调用方决定是否需要兜底处理）。</summary>
    internal static bool ApplyDarkTitleBar(Window window, bool dark)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        int value = dark ? 1 : 0;
        int result = DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref value, sizeof(int));
        if (result != 0)
        {
            result = DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkModeBefore20H1, ref value, sizeof(int));
        }

        // 强制重绘非客户区，使标题栏颜色立即生效。
        SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        RedrawWindow(handle, IntPtr.Zero, IntPtr.Zero, RdwFrame | RdwInvalidate | RdwUpdateNow);

        return result == 0;
    }
}
