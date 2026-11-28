using System.Globalization;

namespace ProcessAnalyzer.Models;

/// <summary>进程已加载模块（.exe / .dll）信息。</summary>
public sealed class ModuleInfo : ObservableObject
{
    private string _name = string.Empty;
    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    private ulong _baseAddress;
    public ulong BaseAddress
    {
        get => _baseAddress;
        set
        {
            if (SetProperty(ref _baseAddress, value))
            {
                OnPropertyChanged(nameof(BaseAddressText));
            }
        }
    }

    /// <summary>模块大小（字节）。</summary>
    private long _sizeBytes;
    public long SizeBytes
    {
        get => _sizeBytes;
        set
        {
            if (SetProperty(ref _sizeBytes, value))
            {
                OnPropertyChanged(nameof(SizeKbText));
            }
        }
    }

    private string? _path;
    public string? Path
    {
        get => _path;
        set => SetProperty(ref _path, value);
    }

    /// <summary>十六进制基地址，例如 0x00007FFA12300000。</summary>
    public string BaseAddressText => $"0x{BaseAddress:X16}";

    /// <summary>模块大小（KB），带千分位。</summary>
    public string SizeKbText => (SizeBytes / 1024.0).ToString("N0", CultureInfo.CurrentCulture);

    public override string ToString() => $"{Name} @ {BaseAddressText}";
}
