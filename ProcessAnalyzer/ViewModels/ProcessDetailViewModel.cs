using System.Collections.ObjectModel;
using System.Globalization;
using ProcessAnalyzer.Models;
using ProcessAnalyzer.Services;

namespace ProcessAnalyzer.ViewModels;

/// <summary>
/// 底部详情面板的 ViewModel：常规概览 / 已加载模块 / 活动线程 三个 Tab。
/// 刷新时对模块与线程集合做增量合并（不整体重建），保持用户滚动位置。
/// </summary>
public sealed class ProcessDetailViewModel : ObservableObject
{
    /// <summary>进程 CPU 迷你折线图保留的采样点数（60 × 1.5s ≈ 90 秒）。</summary>
    public const int HistoryCapacity = 60;

    public ProcessDetailViewModel()
    {
        Modules.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasModules));
            OnPropertyChanged(nameof(ModuleHeader));
        };

        Threads.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasThreads));
            OnPropertyChanged(nameof(ThreadHeader));
        };
    }

    public ObservableCollection<ModuleInfo> Modules { get; } = new();

    public ObservableCollection<ThreadInfo> Threads { get; } = new();

    /// <summary>该进程的 CPU 使用率历史（供详情面板折线图使用）。</summary>
    public ObservableCollection<double> CpuHistory { get; } = new();

    private double _cpuChartMaximum = 10;
    /// <summary>
    /// 进程 CPU 折线图的纵轴上限。
    /// 采用自适应刻度：进程通常只占几个百分点，固定 0~100 会把它压成一条贴底的直线，
    /// 看上去"没有任何变化"；这里按窗口内峰值自动选取 1/2/5/10/20/25/50/100 的刻度。
    /// </summary>
    public double CpuChartMaximum
    {
        get => _cpuChartMaximum;
        private set => SetProperty(ref _cpuChartMaximum, value);
    }

    private string _cpuChartLabel = "当前 — · 峰值 —";
    /// <summary>折线图右上角文字：当前值 / 窗口内峰值。</summary>
    public string CpuChartLabel
    {
        get => _cpuChartLabel;
        private set => SetProperty(ref _cpuChartLabel, value);
    }

    private int _pid = -1;
    public int Pid
    {
        get => _pid;
        private set
        {
            if (SetProperty(ref _pid, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(ModulesEmptyHint));
                OnPropertyChanged(nameof(ThreadsEmptyHint));
            }
        }
    }

    public bool HasSelection => Pid > 0;

    public bool HasModules => Modules.Count > 0;

    public bool HasThreads => Threads.Count > 0;

    public string ModuleHeader => $"加载模块 (DLL: {Modules.Count})";

    public string ThreadHeader => $"线程列表 (Threads: {Threads.Count})";

    #region 常规概览字段

    private string _name = "—";
    public string Name
    {
        get => _name;
        private set
        {
            if (SetProperty(ref _name, value))
            {
                OnPropertyChanged(nameof(Title));
            }
        }
    }

    public string Title => Pid > 0 ? $"{Name}   ·   PID {Pid}" : "未选择进程";

    private string _imagePath = "—";
    public string ImagePath
    {
        get => _imagePath;
        private set => SetProperty(ref _imagePath, value);
    }

    private string _commandLine = "—";
    public string CommandLine
    {
        get => _commandLine;
        private set => SetProperty(ref _commandLine, value);
    }

    private string _owner = "—";
    /// <summary>所属用户（DOMAIN\user），受权限限制时可能不可读。</summary>
    public string Owner
    {
        get => _owner;
        private set => SetProperty(ref _owner, value);
    }

    private string _description = "—";
    public string Description
    {
        get => _description;
        private set => SetProperty(ref _description, value);
    }

    private string _company = "—";
    public string Company
    {
        get => _company;
        private set => SetProperty(ref _company, value);
    }

    private string _fileVersion = "—";
    public string FileVersion
    {
        get => _fileVersion;
        private set => SetProperty(ref _fileVersion, value);
    }

    private string _startTimeText = "—";
    public string StartTimeText
    {
        get => _startTimeText;
        private set => SetProperty(ref _startTimeText, value);
    }

    private string _uptimeText = "—";
    public string UptimeText
    {
        get => _uptimeText;
        private set => SetProperty(ref _uptimeText, value);
    }

    private string _cpuTimeText = "—";
    public string CpuTimeText
    {
        get => _cpuTimeText;
        private set => SetProperty(ref _cpuTimeText, value);
    }

    private string _priorityClass = "—";
    public string PriorityClass
    {
        get => _priorityClass;
        private set => SetProperty(ref _priorityClass, value);
    }

    private string _architecture = "—";
    public string Architecture
    {
        get => _architecture;
        private set => SetProperty(ref _architecture, value);
    }

    private string _sessionId = "—";
    public string SessionId
    {
        get => _sessionId;
        private set => SetProperty(ref _sessionId, value);
    }

    private string _threadsAndHandles = "—";
    public string ThreadsAndHandles
    {
        get => _threadsAndHandles;
        private set => SetProperty(ref _threadsAndHandles, value);
    }

    private string _memoryText = "—";
    public string MemoryText
    {
        get => _memoryText;
        private set => SetProperty(ref _memoryText, value);
    }

    private bool _isElevated;
    public bool IsElevated
    {
        get => _isElevated;
        private set => SetProperty(ref _isElevated, value);
    }

    private bool _modulesAccessible = true;
    private bool _threadsAccessible = true;

    private string _accessWarning = string.Empty;
    /// <summary>模块 / 线程不可读时的提示文案，为空表示无警告。</summary>
    public string AccessWarning
    {
        get => _accessWarning;
        private set
        {
            if (SetProperty(ref _accessWarning, value))
            {
                OnPropertyChanged(nameof(HasAccessWarning));
            }
        }
    }

    public bool HasAccessWarning => AccessWarning.Length > 0;

    /// <summary>模块列表为空时的占位提示（区分"未选择进程"与"权限受限"）。</summary>
    public string ModulesEmptyHint => Pid <= 0
        ? "请在上方列表中选择一个进程，以查看其加载的模块。"
        : _modulesAccessible
            ? "该进程没有加载任何模块。"
            : "权限受限：无法枚举该进程加载的模块（受保护进程或需要管理员权限）。";

    /// <summary>线程列表为空时的占位提示。</summary>
    public string ThreadsEmptyHint => Pid <= 0
        ? "请在上方列表中选择一个进程，以查看其活动线程。"
        : _threadsAccessible
            ? "该进程没有活动线程。"
            : "权限受限：无法枚举该进程的线程（受保护进程或需要管理员权限）。";

    private string _message = string.Empty;
    /// <summary>兼容旧绑定：等同于模块空状态提示。</summary>
    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    #endregion

    /// <summary>清空详情（未选择进程时）。</summary>
    public void Clear()
    {
        Pid = -1;
        Name = "—";
        ImagePath = "—";
        CommandLine = "—";
        Owner = "—";
        Description = "—";
        Company = "—";
        FileVersion = "—";
        StartTimeText = "—";
        UptimeText = "—";
        CpuTimeText = "—";
        PriorityClass = "—";
        Architecture = "—";
        SessionId = "—";
        ThreadsAndHandles = "—";
        MemoryText = "—";
        IsElevated = false;
        AccessWarning = string.Empty;
        Message = string.Empty;
        _modulesAccessible = true;
        _threadsAccessible = true;
        CpuChartMaximum = 10;
        CpuChartLabel = "当前 — · 峰值 —";
        Modules.Clear();
        Threads.Clear();
        CpuHistory.Clear();
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(ModulesEmptyHint));
        OnPropertyChanged(nameof(ThreadsEmptyHint));
    }

    /// <summary>把一次详情采样合并进当前面板。</summary>
    public void Update(ProcessDetailResult result, double cpuPercent)
    {
        bool processChanged = Pid != result.Pid;

        Pid = result.Pid;
        Name = result.Name;
        ImagePath = OrDash(result.ImagePath);
        CommandLine = OrDash(result.CommandLine);
        Owner = OrDash(result.Owner);
        Description = OrDash(result.Description);
        Company = OrDash(result.CompanyName);
        FileVersion = OrDash(result.FileVersion);
        StartTimeText = result.StartTime?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture) ?? "—";
        UptimeText = FormatUptime(result.StartTime);
        CpuTimeText = result.TotalProcessorTime is { } total
            ? $"{total.TotalHours:F2} 小时（{total.TotalSeconds:N0} 秒）"
            : "—";
        PriorityClass = PriorityNames.ToDisplay(result.PriorityClass);
        Architecture = result.Architecture;
        SessionId = result.SessionId.ToString(CultureInfo.CurrentCulture);
        ThreadsAndHandles = $"{result.ThreadCount} 线程 / {result.HandleCount} 句柄";
        MemoryText = $"{result.WorkingSetMB:F1} MB（专用 {result.PrivateMemoryMB:F1} MB）";
        IsElevated = result.IsElevated;

        // ---- 模块列表：以基地址为键增量合并 ----
        CollectionSync.Sync(
            Modules,
            result.Modules,
            static m => m.BaseAddress,
            static (target, fresh) =>
            {
                target.Name = fresh.Name;
                target.BaseAddress = fresh.BaseAddress;
                target.SizeBytes = fresh.SizeBytes;
                target.Path = fresh.Path;
            });

        // ---- 线程列表：以 TID 为键增量合并 ----
        CollectionSync.Sync(
            Threads,
            result.Threads,
            static t => t.ThreadId,
            static (target, fresh) =>
            {
                target.CurrentPriority = fresh.CurrentPriority;
                target.BasePriority = fresh.BasePriority;
                target.StateText = fresh.StateText;
                target.WaitReasonText = fresh.WaitReasonText;
                target.CpuMilliseconds = fresh.CpuMilliseconds;
                target.StartTime = fresh.StartTime;
            });

        if (processChanged)
        {
            // 切换到另一个进程时不沿用上一条曲线。
            CpuHistory.Clear();
        }

        CpuHistory.Add(cpuPercent);
        while (CpuHistory.Count > HistoryCapacity)
        {
            CpuHistory.RemoveAt(0);
        }

        UpdateCpuChartScale(cpuPercent);

        var warnings = new List<string>();
        _modulesAccessible = result.ModulesAccessible;
        _threadsAccessible = result.ThreadsAccessible;

        if (!result.ModulesAccessible)
        {
            warnings.Add("模块列表");
        }

        if (!result.ThreadsAccessible)
        {
            warnings.Add("线程列表");
        }

        AccessWarning = warnings.Count == 0
            ? string.Empty
            : $"无法读取{warnings.Count switch { 1 => warnings[0], _ => string.Join("与", warnings) }}：该进程可能受系统保护，请尝试以管理员身份运行本程序。";

        Message = ModulesEmptyHint;
        OnPropertyChanged(nameof(ModulesEmptyHint));
        OnPropertyChanged(nameof(ThreadsEmptyHint));
    }

    /// <summary>该 PID 的详情完全不可用时（进程已退出 / 无法访问）。</summary>
    public void SetUnavailable(int pid, string name, string message)
    {
        if (Pid != pid)
        {
            Modules.Clear();
            Threads.Clear();
            CpuHistory.Clear();
        }

        Pid = pid;
        Name = name;
        Message = message;
        AccessWarning = message;
        _modulesAccessible = false;
        _threadsAccessible = false;
        OnPropertyChanged(nameof(ModulesEmptyHint));
        OnPropertyChanged(nameof(ThreadsEmptyHint));
    }

    private static string OrDash(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value!;

    /// <summary>按窗口内峰值选取"好看"的纵轴上限，让几个百分点的波动也能看清。</summary>
    private void UpdateCpuChartScale(double current)
    {
        double peak = 0;
        foreach (double value in CpuHistory)
        {
            if (value > peak)
            {
                peak = value;
            }
        }

        double target = peak * 1.15;
        double[] steps = { 1, 2, 5, 10, 20, 25, 50, 100 };
        double maximum = 100;
        foreach (double step in steps)
        {
            if (target <= step)
            {
                maximum = step;
                break;
            }
        }

        CpuChartMaximum = maximum;
        CpuChartLabel = $"当前 {current:F1}% · 峰值 {peak:F1}%";
    }

    private static string FormatUptime(DateTime? startTime)
    {
        if (startTime is null)
        {
            return "—";
        }

        TimeSpan span = DateTime.Now - startTime.Value;
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        return span.TotalDays >= 1
            ? $"{(int)span.TotalDays} 天 {span.Hours:00}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
    }
}
