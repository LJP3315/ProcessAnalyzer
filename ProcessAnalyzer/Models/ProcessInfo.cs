using System.Globalization;
using System.Windows;

namespace ProcessAnalyzer.Models;

/// <summary>
/// 主列表中的一行进程数据（可绑定、可增量就地更新）。
/// 实例以 PID 为键长期存活，刷新时只更新属性而不重建对象，
/// 因此用户的选中项、滚动位置和 Tree 展开状态都不会因为刷新而丢失。
/// </summary>
public sealed class ProcessInfo : ObservableObject
{
    /// <summary>低于该 CPU 阈值不显示高亮。</summary>
    public const double HighCpuThreshold = 20.0;

    /// <summary>高于该内存阈值（MB）显示高亮。</summary>
    public const double HighMemoryThreshold = 500.0;

    public ProcessInfo(int pid) => Pid = pid;

    /// <summary>进程树的展开状态被用户改变时触发（由 ViewModel 重新压平树）。</summary>
    public event EventHandler<ProcessInfo>? ExpansionChanged;

    #region 身份字段

    public int Pid { get; }

    private string _name = string.Empty;
    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    private int _parentPid;
    public int ParentPid
    {
        get => _parentPid;
        set => SetProperty(ref _parentPid, value);
    }

    private int _sessionId;
    public int SessionId
    {
        get => _sessionId;
        set => SetProperty(ref _sessionId, value);
    }

    private string _architecture = "—";
    public string Architecture
    {
        get => _architecture;
        set => SetProperty(ref _architecture, value);
    }

    private string? _imagePath;
    public string? ImagePath
    {
        get => _imagePath;
        set
        {
            if (SetProperty(ref _imagePath, value))
            {
                OnPropertyChanged(nameof(PathToolTip));
            }
        }
    }

    private System.Windows.Media.ImageSource? _icon;
    /// <summary>进程图标（来自可执行文件的 Shell 图标，取不到时为 null）。</summary>
    public System.Windows.Media.ImageSource? Icon
    {
        get => _icon;
        set
        {
            if (SetProperty(ref _icon, value))
            {
                OnPropertyChanged(nameof(HasIcon));
            }
        }
    }

    public bool HasIcon => Icon is not null;

    public string PathToolTip => string.IsNullOrEmpty(ImagePath) ? "映像路径不可访问（权限受限或系统保护进程）" : ImagePath!;

    #endregion

    #region 资源字段

    private double _cpuPercent;
    public double CpuPercent
    {
        get => _cpuPercent;
        set
        {
            if (SetProperty(ref _cpuPercent, value))
            {
                OnPropertyChanged(nameof(IsHighCpu));
            }
        }
    }

    private double _workingSetMB;
    public double WorkingSetMB
    {
        get => _workingSetMB;
        set
        {
            if (SetProperty(ref _workingSetMB, value))
            {
                OnPropertyChanged(nameof(IsHighMemory));
            }
        }
    }

    private double _privateMemoryMB;
    public double PrivateMemoryMB
    {
        get => _privateMemoryMB;
        set => SetProperty(ref _privateMemoryMB, value);
    }

    private int _threadCount;
    public int ThreadCount
    {
        get => _threadCount;
        set => SetProperty(ref _threadCount, value);
    }

    private int _handleCount;
    public int HandleCount
    {
        get => _handleCount;
        set => SetProperty(ref _handleCount, value);
    }

    private string _priorityClass = "—";
    public string PriorityClass
    {
        get => _priorityClass;
        set
        {
            if (SetProperty(ref _priorityClass, value))
            {
                OnPropertyChanged(nameof(PriorityText));
            }
        }
    }

    /// <summary>优先级类别的中文显示名。</summary>
    public string PriorityText => PriorityNames.ToDisplay(PriorityClass);

    private DateTime? _startTime;
    public DateTime? StartTime
    {
        get => _startTime;
        set
        {
            if (SetProperty(ref _startTime, value))
            {
                OnPropertyChanged(nameof(StartTimeText));
                OnPropertyChanged(nameof(UptimeText));
            }
        }
    }

    private bool _isResponding = true;
    public bool IsResponding
    {
        get => _isResponding;
        set
        {
            if (SetProperty(ref _isResponding, value))
            {
                OnPropertyChanged(nameof(IsNotResponding));
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    private bool _hasWindow;
    public bool HasWindow
    {
        get => _hasWindow;
        set
        {
            if (SetProperty(ref _hasWindow, value))
            {
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    private bool _isProtected;
    public bool IsProtected
    {
        get => _isProtected;
        set => SetProperty(ref _isProtected, value);
    }

    #endregion

    #region 派生只读属性（供界面直接绑定）

    public bool IsHighCpu => CpuPercent >= HighCpuThreshold;

    public bool IsHighMemory => WorkingSetMB >= HighMemoryThreshold;

    /// <summary>无响应（有主窗口但 120ms 内未处理 WM_NULL）。</summary>
    public bool IsNotResponding => !IsResponding;

    public string StatusText => IsResponding ? "运行中" : "无响应";

    public string StartTimeText => StartTime is { } start
        ? start.Date == DateTime.Today
            ? start.ToString("HH:mm:ss", CultureInfo.CurrentCulture)
            : start.ToString("MM-dd HH:mm:ss", CultureInfo.CurrentCulture)
        : "—";

    /// <summary>完整时间文本（导出报告用，不受列表列宽限制）。</summary>
    public string StartTimeFullText => StartTime?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture) ?? "—";

    public string UptimeText
    {
        get
        {
            if (StartTime is null)
            {
                return "—";
            }

            var span = DateTime.Now - StartTime.Value;
            if (span < TimeSpan.Zero)
            {
                span = TimeSpan.Zero;
            }

            return span.TotalDays >= 1
                ? $"{(int)span.TotalDays} 天 {span.Hours:00}:{span.Minutes:00}:{span.Seconds:00}"
                : $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
        }
    }

    /// <summary>进程树缩进（每层 16 像素）。</summary>
    public Thickness Indent => new(Depth * 16, 0, 0, 0);

    #endregion

    #region 视图状态（树视图）

    private int _depth;
    public int Depth
    {
        get => _depth;
        set
        {
            if (SetProperty(ref _depth, value))
            {
                OnPropertyChanged(nameof(Indent));
            }
        }
    }

    private bool _hasChildren;
    public bool HasChildren
    {
        get => _hasChildren;
        set => SetProperty(ref _hasChildren, value);
    }

    private bool _isExpanded;
    /// <summary>树视图展开状态，与界面的 ToggleButton 双向绑定。</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                ExpansionChanged?.Invoke(this, this);
            }
        }
    }

    #endregion

    /// <summary>把一次采样快照就地写入本实例（不产生新对象、不打断界面绑定）。</summary>
    public void Apply(ProcessSample sample)
    {
        Name = sample.Name;
        ParentPid = sample.ParentPid;
        SessionId = sample.SessionId;
        Architecture = sample.Architecture;
        CpuPercent = sample.CpuPercent;
        WorkingSetMB = sample.WorkingSetMB;
        PrivateMemoryMB = sample.PrivateMemoryMB;
        ThreadCount = sample.ThreadCount;
        HandleCount = sample.HandleCount;
        PriorityClass = sample.PriorityClass;
        StartTime = sample.StartTime;
        IsResponding = sample.IsResponding;
        HasWindow = sample.HasWindow;
        ImagePath = sample.ImagePath;
        Icon = sample.Icon;
        IsProtected = sample.IsProtected;
    }

    public override string ToString() => $"{Name} ({Pid})";
}
