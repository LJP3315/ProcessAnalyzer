using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ProcessAnalyzer.Services;

/// <summary>
/// 进程图标提取服务：用 Shell 的 <c>SHGetFileInfo</c> 取可执行文件图标，并按路径缓存。
/// 采集在后台线程完成，产出的 <see cref="ImageSource"/> 已冻结，可安全跨线程交给界面绑定。
/// </summary>
public sealed class ProcessIconService
{
    private const uint SHGFI_ICON = 0x00000100;
    private const uint SHGFI_LARGEICON = 0x00000000;

    private readonly Dictionary<string, ImageSource?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfoW(
        string pszPath,
        uint dwFileAttributes,
        ref SHFILEINFO psfi,
        uint cbFileInfo,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    /// <summary>取图标（32×32，交给界面缩放到 16 DIP，在高 DPI 下依然清晰）。</summary>
    public ImageSource? GetIcon(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return null;
        }

        lock (_gate)
        {
            if (_cache.TryGetValue(imagePath, out ImageSource? cached))
            {
                return cached;
            }
        }

        ImageSource? icon = Extract(imagePath);

        lock (_gate)
        {
            // 缓存上限：防止长时间运行后无限增长。
            if (_cache.Count < 4096)
            {
                _cache[imagePath] = icon;
            }
        }

        return icon;
    }

    private static ImageSource? Extract(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var info = new SHFILEINFO();
            IntPtr result = SHGetFileInfoW(
                path,
                0,
                ref info,
                (uint)Marshal.SizeOf<SHFILEINFO>(),
                SHGFI_ICON | SHGFI_LARGEICON);

            if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(
                    info.hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());

                source.Freeze();
                return source;
            }
            finally
            {
                DestroyIcon(info.hIcon);
            }
        }
        catch (Exception ex) when (ex is Win32Exception or ExternalException or FileNotFoundException or NotSupportedException)
        {
            // 图标提取失败不影响主功能：界面会退化为"无图标"。
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
