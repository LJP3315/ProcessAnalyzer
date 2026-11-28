using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using ProcessAnalyzer.Models;
using ProcessAnalyzer.Services;

namespace ProcessAnalyzer.ViewModels;

/// <summary>主视图展示模式。</summary>
public enum ViewMode
{
    /// <summary>平铺表格。</summary>
    List,

    /// <summary>父子拓扑进程树（以缩进 + 展开箭头呈现，仍使用 DataGrid 以保留虚拟化性能）。</summary>
    Tree,
}

/// <summary>
/// 主窗口 ViewModel：负责定时调度、增量刷新、过滤排序、进程树构建、命令绑定与状态汇总。
/// </summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private const int HistoryCapacity = 60;

    private readonly ProcessSnapshotService _snapshotService;
    private readonly ProcessDetailService _detailService;
    private readonly ProcessActionService _actionService;
    private readonly IDialogService _dialogService;
    private readonly SettingsService? _settingsService;
    private readonly HardwareMonitorService _hardwareService = new();
    private readonly DispatcherTimer _timer;

    /// <summary>PID → 长期存活的 ProcessInfo 实例（增量刷新的核心数据结构）。</summary>
    private readonly Dictionary<int, ProcessInfo> _processCache = new(512);

    /// <summary>用户展开过的进程 PID 集合（刷新后保持展开状态）。</summary>
    private readonly HashSet<int> _expandedPids = new();

    private bool _refreshing;
    private bool _detailRefreshing;
    private bool _hardwareRefreshing;
    private bool _applyingView;
    private bool _syncingRows;
    private ProcessInfo? _selectedProcess;

    /// <summary>
    /// 选中进程的 PID。选中状态以它为准：列表因刷新/筛选/重排而发生增删移动时，
    /// 只要该进程还活着就自动恢复选中，避免"选中的进程没多久就消失"。
    /// </summary>
    private int? _selectedPid;

    private string _sortKey = nameof(ProcessInfo.Name);
    private ListSortDirection _sortDirection = ListSortDirection.Ascending;

    public MainViewModel(
        ProcessSnapshotService snapshotService,
        ProcessDetailService detailService,
        ProcessActionService actionService,
        IDialogService dialogService,
        SettingsService? settingsService = null,
        AppSettings? settings = null)
    {
        _snapshotService = snapshotService;
        _detailService = detailService;
        _actionService = actionService;
        _dialogService = dialogService;
        _settingsService = settingsService;
        Settings = settings ?? new AppSettings();

        // 从持久化设置恢复初始状态（主题由 App 在创建窗口前应用，这里只同步字段）。
        _isDarkTheme = Settings.IsDarkTheme;
        _refreshIntervalSeconds = Math.Clamp(Settings.RefreshIntervalSeconds, 0.3, 10);
        _viewMode = Enum.TryParse(Settings.ViewMode, ignoreCase: true, out ViewMode restoredMode)
            ? restoredMode
            : ViewMode.List;
        _sortKey = string.IsNullOrWhiteSpace(Settings.SortKey) ? nameof(ProcessInfo.Name) : Settings.SortKey;
        _sortDirection = Settings.SortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        _onlyWindowed = Settings.OnlyWindowed;
        _onlyHighMemory = Settings.OnlyHighMemory;
        _onlyActiveCpu = Settings.OnlyActiveCpu;

        MemoryRing.Add(new PieSegment { Label = "已用内存", Color = MemoryUsedColor });
        MemoryRing.Add(new PieSegment { Label = "可用内存", Color = MemoryFreeColor });

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(RefreshIntervalSeconds),
        };
        _timer.Tick += OnTimerTick;

        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync());
        KillCommand = new RelayCommand(
            p => KillProcess(p as ProcessInfo ?? SelectedProcess, killTree: false),
            p => (p as ProcessInfo ?? SelectedProcess) is not null);
        KillTreeCommand = new RelayCommand(
            p => KillProcess(p as ProcessInfo ?? SelectedProcess, killTree: true),
            p => (p as ProcessInfo ?? SelectedProcess) is not null);
        OpenLocationCommand = new RelayCommand(
            p => OpenFileLocation(p as ProcessInfo ?? SelectedProcess),
            p => (p as ProcessInfo ?? SelectedProcess) is not null);
        CopyPidCommand = new RelayCommand(
            p => CopyPid(p as ProcessInfo ?? SelectedProcess),
            p => (p as ProcessInfo ?? SelectedProcess) is not null);
        ExportCsvCommand = new RelayCommand(_ => ExportSnapshot(asJson: false));
        ExportJsonCommand = new RelayCommand(_ => ExportSnapshot(asJson: true));
        ToggleThemeCommand = new RelayCommand(_ => IsDarkTheme = !IsDarkTheme);
        RestartElevatedCommand = new RelayCommand(_ => RestartElevated());
        ClearSearchCommand = new RelayCommand(_ => SearchText = string.Empty);
        ExpandAllCommand = new RelayCommand(_ => ExpandAll(), _ => IsTreeMode);
        CollapseAllCommand = new RelayCommand(_ => CollapseAll(), _ => IsTreeMode);

        IsElevated = ElevationService.IsElevated;
        StatusText = "就绪";
    }

    #region 集合与状态

    /// <summary>当前展示的行（过滤 + 排序 / 树形压平后的结果）。增量同步，不清空。</summary>
    public ObservableCollection<ProcessInfo> Rows { get; } = new();

    public ProcessDetailViewModel Detail { get; } = new();

    public SystemMetrics Metrics { get; } = new();

    /// <summary>整机 CPU 使用率历史（顶部折线图）。</summary>
    public ObservableCollection<double> CpuHistory { get; } = new();

    /// <summary>物理内存占用百分比历史（顶部折线图）。</summary>
    public ObservableCollection<double> MemoryHistory { get; } = new();

    /// <summary>顶部状态栏"内存占用"环形图对应的两段：已用 / 可用。</summary>
    public ObservableCollection<PieSegment> MemoryRing { get; } = new();

    /// <summary>"系统资源"页的内存构成饼图：占用最大的若干进程 + 其他进程 + 可用内存。</summary>
    public ObservableCollection<PieSegment> MemoryComposition { get; } = new();

    /// <summary>风扇转速与温度（多源探测，无法获取时明确显示"不可用"）。</summary>
    public HardwareInfo Hardware { get; } = new();

    /// <summary>需要跨会话保存的界面设置（由 App 与主窗口读写）。</summary>
    public AppSettings Settings { get; }

    public ProcessInfo? SelectedProcess
    {
        get => _selectedProcess;
        set
        {
            if (!SetProperty(ref _selectedProcess, value))
            {
                return;
            }

            if (value is not null)
            {
                _selectedPid = value.Pid;
            }

            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(SelectionSummary));
            RaiseInterventionCanExecuteChanged();

            if (value is null)
            {
                // 列表刷新（增删移动）时 DataGrid 会把 SelectedItem 短暂置空。
                // 这种"临时清空"不算用户取消选择：保留 _selectedPid 与详情面板，
                // 由 ApplyView 末尾的 RestoreSelection() 恢复选中，避免每 1.5 秒闪一下。
                if (_syncingRows)
                {
                    return;
                }

                _selectedPid = null;
                Detail.Clear();
            }
            else
            {
                _ = RefreshDetailAsync();
            }
        }
    }

    public bool HasSelection => SelectedProcess is not null;

    private bool CanIntervene => SelectedProcess is not null;

    public string SelectionSummary => SelectedProcess is { } p
        ? $"{p.Name}  ·  PID {p.Pid}  ·  PPID {p.ParentPid}"
        : "未选择进程";

    #endregion

    #region 工具栏状态

    private ViewMode _viewMode = ViewMode.List;
    public ViewMode ViewMode
    {
        get => _viewMode;
        set
        {
            if (!SetProperty(ref _viewMode, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsTreeMode));
            OnPropertyChanged(nameof(IsListMode));
            OnPropertyChanged(nameof(SortMemberPath));
            ExpandAllCommand.RaiseCanExecuteChanged();
            CollapseAllCommand.RaiseCanExecuteChanged();
            ApplyView();
            PersistSettings();
        }
    }

    public bool IsTreeMode => ViewMode == ViewMode.Tree;

    public bool IsListMode => ViewMode == ViewMode.List;

    private double _refreshIntervalSeconds = 1.5;
    /// <summary>刷新间隔（秒），界面下拉框直接绑定；变更立即生效。</summary>
    public double RefreshIntervalSeconds
    {
        get => _refreshIntervalSeconds;
        set
        {
            double clamped = Math.Clamp(value, 0.3, 10);
            if (!SetProperty(ref _refreshIntervalSeconds, clamped))
            {
                return;
            }

            if (_timer is not null)
            {
                _timer.Interval = TimeSpan.FromSeconds(clamped);
            }

            OnPropertyChanged(nameof(RefreshIntervalText));
            PersistSettings();
        }
    }

    public string RefreshIntervalText => $"{RefreshIntervalSeconds:F1} 秒";

    public IReadOnlyList<double> RefreshIntervalOptions { get; } = new[] { 0.5, 1.0, 1.5, 2.0, 3.0, 5.0 };

    private string _searchText = string.Empty;
    /// <summary>搜索关键字：进程名模糊匹配或 PID 精确/前缀匹配。</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasSearchText));
                ApplyView();
            }
        }
    }

    public bool HasSearchText => SearchText.Length > 0;

    private bool _onlyWindowed;
    /// <summary>仅显示有可见主窗口的用户进程。</summary>
    public bool OnlyWindowed
    {
        get => _onlyWindowed;
        set
        {
            if (SetProperty(ref _onlyWindowed, value))
            {
                ApplyView();
                PersistSettings();
            }
        }
    }

    private bool _onlyHighMemory;
    /// <summary>仅显示内存占用 &gt; 200MB 的进程。</summary>
    public bool OnlyHighMemory
    {
        get => _onlyHighMemory;
        set
        {
            if (SetProperty(ref _onlyHighMemory, value))
            {
                ApplyView();
                PersistSettings();
            }
        }
    }

    private bool _onlyActiveCpu;
    /// <summary>仅显示 CPU 活跃（&gt; 0.5%）的进程。</summary>
    public bool OnlyActiveCpu
    {
        get => _onlyActiveCpu;
        set
        {
            if (SetProperty(ref _onlyActiveCpu, value))
            {
                ApplyView();
                PersistSettings();
            }
        }
    }

    private bool _isDarkTheme;
    public bool IsDarkTheme
    {
        get => _isDarkTheme;
        set
        {
            if (!SetProperty(ref _isDarkTheme, value))
            {
                return;
            }

            OnPropertyChanged(nameof(ThemeButtonText));
            ThemeService.Apply(value);
            PersistSettings();
        }
    }

    /// <summary>主题按钮文案随当前主题变化。</summary>
    public string ThemeButtonText => IsDarkTheme ? "浅色模式" : "深色模式";

    public bool IsElevated { get; }

    public string ElevationText => IsElevated
        ? "管理员权限"
        : "普通用户权限（部分系统进程数据不可读）";

    private string _statusText = "就绪";
    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    /// <summary>操作提示的保留截止时间：期间自动刷新不会覆盖状态栏文字。</summary>
    private DateTime _statusHoldUntil = DateTime.MinValue;

    /// <summary>写入一条需要保留片刻的提示（例如"已结束进程 X"），避免被下一次自动刷新覆盖。</summary>
    private void SetStatus(string message, double holdSeconds = 4)
    {
        StatusText = message;
        _statusHoldUntil = DateTime.UtcNow.AddSeconds(holdSeconds);
    }

    private double _lastSampleMs;
    public double LastSampleMs
    {
        get => _lastSampleMs;
        set
        {
            if (SetProperty(ref _lastSampleMs, value))
            {
                OnPropertyChanged(nameof(LastSampleText));
            }
        }
    }

    public string LastSampleText => $"上次采样耗时: {LastSampleMs:F0} ms";

    public int VisibleCount => Rows.Count;

    public string SortMemberPath => _sortKey;

    public ListSortDirection SortDirection => _sortDirection;

    #endregion

    #region 命令

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand KillCommand { get; }

    public RelayCommand KillTreeCommand { get; }

    public RelayCommand OpenLocationCommand { get; }

    public RelayCommand CopyPidCommand { get; }

    public RelayCommand ExportCsvCommand { get; }

    public RelayCommand ExportJsonCommand { get; }

    public RelayCommand ToggleThemeCommand { get; }

    public RelayCommand RestartElevatedCommand { get; }

    public RelayCommand ClearSearchCommand { get; }

    public RelayCommand ExpandAllCommand { get; }

    public RelayCommand CollapseAllCommand { get; }

    #endregion

    #region 生命周期与刷新调度

    /// <summary>首次加载：立即采样一次，然后启动定时刷新。</summary>
    public async Task InitializeAsync()
    {
        await RefreshAsync();
        _timer.Start();
    }

    private async void OnTimerTick(object? sender, EventArgs e)
    {
        try
        {
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            StatusText = "刷新异常：" + ex.Message;
        }
    }

    /// <summary>
    /// 一次完整刷新：后台线程采样 → UI 线程增量更新。
    /// 通过 <see cref="_refreshing"/> 防止重入（保证 <see cref="ProcessSnapshotService"/> 的基线状态一致）。
    /// </summary>
    public async Task RefreshAsync()
    {
        if (_refreshing)
        {
            return;
        }

        _refreshing = true;
        try
        {
            ProcessCaptureResult capture = await Task.Run(_snapshotService.Capture);
            ApplyCapture(capture);

            // 只在没有待展示的操作提示时才更新状态文字。
            if (DateTime.UtcNow >= _statusHoldUntil)
            {
                StatusText = $"已采样 {capture.Metrics.TotalProcesses} 个进程";
            }

            _ = RefreshHardwareAsync();
            await RefreshDetailAsync();
        }
        catch (Exception ex)
        {
            StatusText = "采样失败：" + ex.Message;
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void ApplyCapture(ProcessCaptureResult capture)
    {
        var alive = new HashSet<int>(capture.Processes.Count);

        foreach (ProcessSample sample in capture.Processes)
        {
            alive.Add(sample.Pid);

            if (_processCache.TryGetValue(sample.Pid, out ProcessInfo? info))
            {
                // 就地更新：不产生新对象，绑定、选中项与滚动位置全部保留。
                info.Apply(sample);
            }
            else
            {
                info = new ProcessInfo(sample.Pid);
                info.ExpansionChanged += OnProcessExpansionChanged;
                info.Apply(sample);
                _processCache[sample.Pid] = info;
            }
        }

        if (_processCache.Count != alive.Count)
        {
            var dead = new List<int>();
            foreach (int pid in _processCache.Keys)
            {
                if (!alive.Contains(pid))
                {
                    dead.Add(pid);
                }
            }

            foreach (int pid in dead)
            {
                ProcessInfo removed = _processCache[pid];
                removed.ExpansionChanged -= OnProcessExpansionChanged;
                _processCache.Remove(pid);
                _expandedPids.Remove(pid);
            }
        }

        Metrics.Apply(capture.Metrics);
        LastSampleMs = capture.ElapsedMs;
        AppendHistory(CpuHistory, capture.Metrics.CpuPercent);
        AppendHistory(MemoryHistory, capture.Metrics.MemoryPercent);
        UpdateMemoryCharts();

        ApplyView();
    }

    #region 内存图表（环形图 + 构成饼图）

    private static readonly System.Windows.Media.Color MemoryUsedColor =
        System.Windows.Media.Color.FromRgb(0x25, 0x63, 0xEB);

    /// <summary>半透明灰：在浅色和深色主题下都能自然融合。</summary>
    private static readonly System.Windows.Media.Color MemoryFreeColor =
        System.Windows.Media.Color.FromArgb(0x55, 0x94, 0xA3, 0xB8);

    private static readonly System.Windows.Media.Color OtherProcessColor =
        System.Windows.Media.Color.FromArgb(0xBB, 0x94, 0xA3, 0xB8);

    /// <summary>内存构成饼图的定性色板（在浅色/深色背景上均有足够对比度）。</summary>
    private static readonly System.Windows.Media.Color[] CompositionPalette =
    {
        System.Windows.Media.Color.FromRgb(0x25, 0x63, 0xEB),
        System.Windows.Media.Color.FromRgb(0x7C, 0x3A, 0xED),
        System.Windows.Media.Color.FromRgb(0x0E, 0xA5, 0xE9),
        System.Windows.Media.Color.FromRgb(0x10, 0xB9, 0x81),
        System.Windows.Media.Color.FromRgb(0xF5, 0x9E, 0x0B),
        System.Windows.Media.Color.FromRgb(0xEF, 0x44, 0x44),
        System.Windows.Media.Color.FromRgb(0xEC, 0x48, 0x99),
        System.Windows.Media.Color.FromRgb(0x14, 0xB8, 0xA6),
    };

    /// <summary>每次采样后刷新环形图与内存构成饼图。</summary>
    private void UpdateMemoryCharts()
    {
        const double bytesPerMb = 1024d * 1024d;

        double totalMb = Metrics.MemoryTotalBytes / bytesPerMb;
        double usedMb = Metrics.MemoryUsedBytes / bytesPerMb;
        double percent = Math.Clamp(Metrics.MemoryPercent, 0, 100);

        // 1) 顶部环形图：已用 / 可用
        if (MemoryRing.Count == 2)
        {
            MemoryRing[0].Value = percent;
            MemoryRing[1].Value = Math.Max(0, 100 - percent);
        }

        // 2) 内存构成：按进程名聚合，取占用最大的 8 个，其余归入"其他进程"，最后是"可用内存"
        List<(string Name, double Mb)> topGroups = _processCache.Values
            .GroupBy(static p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static g => (Name: g.First().Name, Mb: g.Sum(static p => p.WorkingSetMB)))
            .OrderByDescending(static g => g.Mb)
            .Take(8)
            .ToList();

        double topSum = topGroups.Sum(static g => g.Mb);
        double othersMb = Math.Max(0, usedMb - topSum);
        double freeMb = Math.Max(0, totalMb - usedMb);

        var desired = new List<PieSegment>(topGroups.Count + 2);
        for (int i = 0; i < topGroups.Count; i++)
        {
            desired.Add(new PieSegment
            {
                Label = topGroups[i].Name,
                Value = topGroups[i].Mb,
                Share = totalMb > 0 ? topGroups[i].Mb / totalMb * 100 : 0,
                Color = CompositionPalette[i % CompositionPalette.Length],
            });
        }

        if (othersMb >= 1)
        {
            desired.Add(new PieSegment
            {
                Label = "其他进程",
                Value = othersMb,
                Share = totalMb > 0 ? othersMb / totalMb * 100 : 0,
                Color = OtherProcessColor,
            });
        }

        desired.Add(new PieSegment
        {
            Label = "可用内存",
            Value = freeMb,
            Share = totalMb > 0 ? freeMb / totalMb * 100 : 0,
            Color = MemoryFreeColor,
        });

        CollectionSync.Sync(MemoryComposition, desired, static s => s.Label, static (target, fresh) =>
        {
            target.Value = fresh.Value;
            target.Share = fresh.Share;
            target.Color = fresh.Color;
        });
    }

    #endregion

    private static void AppendHistory(ObservableCollection<double> history, double value)
    {
        history.Add(value);
        while (history.Count > HistoryCapacity)
        {
            history.RemoveAt(0);
        }
    }

    private async Task RefreshHardwareAsync()
    {
        if (_hardwareRefreshing)
        {
            return;
        }

        _hardwareRefreshing = true;
        try
        {
            // 服务内部有 8 秒缓存，这里只是把可能较慢的 WMI 查询挪到后台线程。
            HardwareReadings readings = await Task.Run(() => _hardwareService.Read());
            Hardware.Apply(readings);
        }
        catch (Exception)
        {
            // 硬件信息属于辅助信息，任何失败都不影响主功能。
        }
        finally
        {
            _hardwareRefreshing = false;
        }
    }

    #region 设置持久化

    private void SyncSettings()
    {
        Settings.IsDarkTheme = IsDarkTheme;
        Settings.RefreshIntervalSeconds = RefreshIntervalSeconds;
        Settings.ViewMode = ViewMode.ToString();
        Settings.SortKey = _sortKey;
        Settings.SortDescending = _sortDirection == ListSortDirection.Descending;
        Settings.OnlyWindowed = OnlyWindowed;
        Settings.OnlyHighMemory = OnlyHighMemory;
        Settings.OnlyActiveCpu = OnlyActiveCpu;
    }

    /// <summary>
    /// 把当前界面状态写入 settings.json。
    /// 未注入 <see cref="SettingsService"/> 时为空操作（便于无界面的验收测试）。
    /// </summary>
    public void PersistSettings()
    {
        SyncSettings();
        _settingsService?.Save(Settings);
    }

    #endregion

    private async Task RefreshDetailAsync()
    {
        // 防止"选中进程"与"定时刷新"同时触发详情采集（重复枚举模块代价较高，且会并发改动集合）。
        if (_detailRefreshing)
        {
            return;
        }

        ProcessInfo? selected = SelectedProcess;
        if (selected is null)
        {
            return;
        }

        _detailRefreshing = true;
        try
        {
            int pid = selected.Pid;
            string name = selected.Name;
            string architecture = selected.Architecture;
            double cpuPercent = selected.CpuPercent;

            ProcessDetailResult? result = null;
            try
            {
                result = await Task.Run(() => _detailService.Load(pid, name, architecture));
            }
            catch (Exception)
            {
                result = null;
            }

            // 采集期间用户可能已经切换到别的进程。
            if (SelectedProcess is null || SelectedProcess.Pid != pid)
            {
                return;
            }

            if (result is null)
            {
                Detail.SetUnavailable(pid, name, $"无法读取 PID {pid} 的详细信息：进程可能已退出，或权限不足。");
                return;
            }

            try
            {
                Detail.Update(result, cpuPercent);
            }
            catch (Exception)
            {
                // 详情面板的数据合并失败绝不能冒泡成未观察的任务异常（否则会被终结器线程重新抛出）。
                Detail.SetUnavailable(pid, name, "刷新详情时出现异常，请重试或重新选择该进程。");
            }
        }
        finally
        {
            _detailRefreshing = false;
        }
    }

    #endregion

    #region 过滤 / 排序 / 进程树

    /// <summary>重新计算"应当显示的行"，并增量同步到 <see cref="Rows"/>。</summary>
    private void ApplyView()
    {
        _applyingView = true;
        try
        {
            List<ProcessInfo> filtered = Filter();
            List<ProcessInfo> desired = IsTreeMode ? BuildTreeRows(filtered) : BuildFlatRows(filtered);

            // 同步行集合期间 DataGrid 可能把 SelectedItem 置空，用这个标记区分"重排导致"与"用户取消选中"
            _syncingRows = true;
            try
            {
                CollectionSync.Sync(Rows, desired, static p => p.Pid);
            }
            finally
            {
                _syncingRows = false;
            }

            RestoreSelection();

            OnPropertyChanged(nameof(VisibleCount));
            OnPropertyChanged(nameof(EmptyHint));
            OnPropertyChanged(nameof(IsEmpty));
        }
        finally
        {
            _applyingView = false;
        }
    }

    /// <summary>
    /// 列表重排后恢复选中：以 <see cref="_selectedPid"/> 为准，
    /// 进程仍存在则重新指向缓存中的同一个实例（不重新加载详情），已退出则清空。
    /// </summary>
    private void RestoreSelection()
    {
        if (_selectedPid is not { } pid)
        {
            return;
        }

        if (!_processCache.TryGetValue(pid, out ProcessInfo? info))
        {
            _selectedPid = null;
            if (_selectedProcess is not null)
            {
                _selectedProcess = null;
                OnPropertyChanged(nameof(SelectedProcess));
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(SelectionSummary));
                RaiseInterventionCanExecuteChanged();
            }

            Detail.Clear();
            return;
        }

        if (ReferenceEquals(_selectedProcess, info))
        {
            return;
        }

        // 直接改字段：详情面板本来就在显示这个进程，不必再触发一次加载
        _selectedProcess = info;
        OnPropertyChanged(nameof(SelectedProcess));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionSummary));
        RaiseInterventionCanExecuteChanged();
    }

    public bool IsEmpty => Rows.Count == 0;

    public string EmptyHint => _processCache.Count == 0
        ? "正在采集进程信息…"
        : "没有符合条件的进程，请调整搜索关键字或筛选条件。";

    private List<ProcessInfo> Filter()
    {
        string query = SearchText.Trim();
        bool hasQuery = query.Length > 0;
        var result = new List<ProcessInfo>(_processCache.Count);

        foreach (ProcessInfo process in _processCache.Values)
        {
            // 选中的进程始终保留在列表里：
            // 像「CPU 活跃」这类动态筛选条件会随采样不断变化，若把选中行过滤掉，
            // 用户刚点中的进程就会"没多久又消失"。保留它可保证可以持续观察同一个进程。
            if (_selectedPid == process.Pid)
            {
                result.Add(process);
                continue;
            }

            if (OnlyWindowed && !process.HasWindow)
            {
                continue;
            }

            if (OnlyHighMemory && process.WorkingSetMB < 200)
            {
                continue;
            }

            if (OnlyActiveCpu && process.CpuPercent < 0.5)
            {
                continue;
            }

            if (hasQuery &&
                !process.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !process.Pid.ToString().Contains(query, StringComparison.Ordinal))
            {
                continue;
            }

            result.Add(process);
        }

        return result;
    }

    private List<ProcessInfo> BuildFlatRows(List<ProcessInfo> filtered)
    {
        foreach (ProcessInfo process in filtered)
        {
            process.Depth = 0;
            process.HasChildren = false;
        }

        filtered.Sort(Comparison);
        if (_sortDirection == ListSortDirection.Descending)
        {
            filtered.Reverse();
        }

        return filtered;
    }

    /// <summary>
    /// 构建进程树（多叉树 → 先序遍历压平为带缩进的行）：
    /// 依据 PID / PPID 建立父子关系，父进程已退出或不在当前过滤结果中的进程自动挂到根节点。
    /// </summary>
    private List<ProcessInfo> BuildTreeRows(List<ProcessInfo> filtered)
    {
        var visible = new HashSet<int>(filtered.Count);
        foreach (ProcessInfo process in filtered)
        {
            visible.Add(process.Pid);
        }

        var childrenByParent = new Dictionary<int, List<ProcessInfo>>(filtered.Count);
        var roots = new List<ProcessInfo>(16);

        foreach (ProcessInfo process in filtered)
        {
            bool hasParent = process.ParentPid != 0
                             && process.ParentPid != process.Pid
                             && visible.Contains(process.ParentPid);

            if (!hasParent)
            {
                roots.Add(process);
                continue;
            }

            if (!childrenByParent.TryGetValue(process.ParentPid, out List<ProcessInfo>? children))
            {
                childrenByParent[process.ParentPid] = children = new List<ProcessInfo>();
            }

            children.Add(process);
        }

        Comparison<ProcessInfo> comparison = Comparison;
        roots.Sort(comparison);
        foreach (List<ProcessInfo> children in childrenByParent.Values)
        {
            children.Sort(comparison);
        }

        // ---- 环检测 ----
        // 正常情况下"父进程存在"的进程都能从某个根节点走到；只有父子关系成环（PID 复用等极端情况）
        // 才会出现走不到的节点。注意不能把"因折叠而不可见"的子进程误判成孤儿。
        var reachable = new HashSet<int>(filtered.Count);
        var markStack = new Stack<ProcessInfo>(roots);
        while (markStack.Count > 0)
        {
            ProcessInfo current = markStack.Pop();
            if (!reachable.Add(current.Pid))
            {
                continue;
            }

            if (childrenByParent.TryGetValue(current.Pid, out List<ProcessInfo>? currentChildren))
            {
                foreach (ProcessInfo child in currentChildren)
                {
                    markStack.Push(child);
                }
            }
        }

        var cycleRoots = new List<ProcessInfo>();
        foreach (ProcessInfo process in filtered)
        {
            if (reachable.Contains(process.Pid))
            {
                continue;
            }

            // 成环的节点：取其中一个作为根，把它整条链标记为可达，避免重复挂载。
            cycleRoots.Add(process);
            var chain = new Stack<ProcessInfo>();
            chain.Push(process);
            while (chain.Count > 0)
            {
                ProcessInfo current = chain.Pop();
                if (!reachable.Add(current.Pid))
                {
                    continue;
                }

                if (childrenByParent.TryGetValue(current.Pid, out List<ProcessInfo>? kids))
                {
                    foreach (ProcessInfo kid in kids)
                    {
                        chain.Push(kid);
                    }
                }
            }
        }

        var rows = new List<ProcessInfo>(filtered.Count);
        var visited = new HashSet<int>(filtered.Count);

        // 选中进程的祖先链强制展开：树视图下也要保证"选中的进程一直在列表里"
        var forcedExpanded = new HashSet<int>();
        if (_selectedPid is { } selectedPid)
        {
            var guard = new HashSet<int>();
            int cursor = selectedPid;
            while (guard.Add(cursor) && _processCache.TryGetValue(cursor, out ProcessInfo? node) &&
                   node.ParentPid != 0 && node.ParentPid != node.Pid && visible.Contains(node.ParentPid))
            {
                if (!forcedExpanded.Add(node.ParentPid))
                {
                    break;
                }

                cursor = node.ParentPid;
            }
        }

        void Walk(ProcessInfo node, int depth)
        {
            // 防止环导致无限递归。
            if (!visited.Add(node.Pid))
            {
                return;
            }

            node.Depth = depth;
            node.HasChildren = childrenByParent.TryGetValue(node.Pid, out List<ProcessInfo>? kids) && kids.Count > 0;

            bool expanded = _expandedPids.Contains(node.Pid) || forcedExpanded.Contains(node.Pid);
            if (node.HasChildren)
            {
                node.IsExpanded = expanded;
            }

            rows.Add(node);

            if (!node.HasChildren || !expanded)
            {
                return;
            }

            foreach (ProcessInfo child in kids!)
            {
                Walk(child, depth + 1);
            }
        }

        foreach (ProcessInfo root in roots)
        {
            Walk(root, 0);
        }

        foreach (ProcessInfo root in cycleRoots)
        {
            Walk(root, 0);
        }

        return rows;
    }

    private Comparison<ProcessInfo> Comparison => _sortKey switch
    {
        nameof(ProcessInfo.Pid) => static (a, b) => a.Pid.CompareTo(b.Pid),
        nameof(ProcessInfo.ParentPid) => static (a, b) => a.ParentPid.CompareTo(b.ParentPid),
        nameof(ProcessInfo.SessionId) => static (a, b) => a.SessionId.CompareTo(b.SessionId),
        nameof(ProcessInfo.Architecture) => static (a, b) => string.Compare(a.Architecture, b.Architecture, StringComparison.OrdinalIgnoreCase),
        nameof(ProcessInfo.CpuPercent) => static (a, b) => a.CpuPercent.CompareTo(b.CpuPercent),
        nameof(ProcessInfo.WorkingSetMB) => static (a, b) => a.WorkingSetMB.CompareTo(b.WorkingSetMB),
        nameof(ProcessInfo.PrivateMemoryMB) => static (a, b) => a.PrivateMemoryMB.CompareTo(b.PrivateMemoryMB),
        nameof(ProcessInfo.ThreadCount) => static (a, b) => a.ThreadCount.CompareTo(b.ThreadCount),
        nameof(ProcessInfo.HandleCount) => static (a, b) => a.HandleCount.CompareTo(b.HandleCount),
        nameof(ProcessInfo.PriorityClass) => static (a, b) => string.Compare(a.PriorityClass, b.PriorityClass, StringComparison.OrdinalIgnoreCase),
        nameof(ProcessInfo.IsResponding) => static (a, b) => a.IsResponding.CompareTo(b.IsResponding),
        nameof(ProcessInfo.StartTime) => static (a, b) => Nullable.Compare(a.StartTime, b.StartTime),
        _ => static (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
    };

    /// <summary>点击表头排序：同一列再次点击时切换升降序。</summary>
    public void SortBy(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return;
        }

        if (string.Equals(_sortKey, key, StringComparison.Ordinal))
        {
            _sortDirection = _sortDirection == ListSortDirection.Ascending
                ? ListSortDirection.Descending
                : ListSortDirection.Ascending;
        }
        else
        {
            _sortKey = key;
            _sortDirection = ListSortDirection.Ascending;
        }

        OnPropertyChanged(nameof(SortMemberPath));
        OnPropertyChanged(nameof(SortDirection));
        ApplyView();
        PersistSettings();
    }

    private void OnProcessExpansionChanged(object? sender, ProcessInfo process)
    {
        if (_applyingView)
        {
            return;
        }

        if (process.IsExpanded)
        {
            _expandedPids.Add(process.Pid);
        }
        else
        {
            _expandedPids.Remove(process.Pid);
        }

        ApplyView();
    }

    private void ExpandAll()
    {
        // 展开所有"有子进程"的节点：展开状态以 PID 集合保存，刷新后依然有效。
        var parents = new HashSet<int>();
        foreach (ProcessInfo process in _processCache.Values)
        {
            if (process.ParentPid != 0 && process.ParentPid != process.Pid)
            {
                parents.Add(process.ParentPid);
            }
        }

        foreach (int pid in parents)
        {
            _expandedPids.Add(pid);
        }

        ApplyView();
    }

    private void CollapseAll()
    {
        _expandedPids.Clear();
        ApplyView();
    }

    #endregion

    #region 进程干预 / 导出 / 主题

    private void KillProcess(ProcessInfo? process, bool killTree)
    {
        if (process is null)
        {
            SetStatus("请先选择一个进程。", 2);
            return;
        }

        if (ProcessActionService.IsCritical(process.Name, process.Pid))
        {
            _dialogService.Error(
                $"{process.Name}（PID {process.Pid}）属于 Windows 关键系统进程，强制结束会导致系统崩溃重启。\n本程序不允许对其实施结束操作。",
                "已阻止危险操作");
            SetStatus("已阻止结束关键系统进程", 4);
            return;
        }

        string action = killTree ? "结束进程树" : "结束进程";
        string detail = killTree
            ? $"将同时终止其所有子进程（共 {Math.Max(0, ProcessActionService.BuildKillOrder(process.Pid).Count - 1)} 个）。\n\n未保存的数据会丢失，确定继续吗？"
            : $"{process.Name}\nPID {process.Pid}\n\n未保存的数据会丢失，确定继续吗？";

        if (!_dialogService.Confirm($"{action}确认", detail, danger: true))
        {
            SetStatus("已取消操作", 2);
            return;
        }

        ProcessActionResult result = killTree ? _actionService.KillTree(process) : _actionService.Kill(process);
        SetStatus(result.Message);

        if (!result.Success)
        {
            _dialogService.Error(result.Message, $"{action}失败");
            return;
        }

        _ = RefreshAsync();
    }

    private void OpenFileLocation(ProcessInfo? process)
    {
        string? path = process?.ImagePath;
        if (process is null)
        {
            SetStatus("请先选择一个进程。", 2);
            return;
        }

        if (string.IsNullOrEmpty(path))
        {
            _dialogService.Error("该进程的映像路径不可访问（可能是受保护进程），无法定位文件。", "无法打开位置");
            return;
        }

        if (!_actionService.OpenFileLocation(path))
        {
            _dialogService.Error($"无法打开资源管理器定位：\n{path}", "打开失败");
            return;
        }

        SetStatus("已在资源管理器中定位文件");
    }

    private void CopyPid(ProcessInfo? process)
    {
        if (process is null)
        {
            return;
        }

        try
        {
            Clipboard.SetText(process.Pid.ToString());
            SetStatus($"已复制 PID {process.Pid}", 3);
        }
        catch (Exception)
        {
            SetStatus("复制失败：剪贴板被其他程序占用", 3);
        }
    }

    private void ExportSnapshot(bool asJson)
    {
        var rows = Rows.ToList();
        if (rows.Count == 0)
        {
            _dialogService.Info("当前没有可导出的进程数据。");
            return;
        }

        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string fileName = $"ProcessSnapshot_{stamp}.{(asJson ? "json" : "csv")}";
        string filter = asJson ? "JSON 报告 (*.json)|*.json" : "CSV 报告 (*.csv)|*.csv";

        string? path = _dialogService.PickSaveFile(fileName, filter);
        if (path is null)
        {
            return;
        }

        try
        {
            if (asJson)
            {
                ExportService.ExportJson(path, rows, Metrics);
            }
            else
            {
                ExportService.ExportCsv(path, rows, Metrics);
            }

            SetStatus($"已导出 {rows.Count} 条进程记录");
            _dialogService.Info($"已导出当前视图的 {rows.Count} 条进程记录。\n\n{path}", "导出成功");
        }
        catch (Exception ex)
        {
            SetStatus("导出失败：" + ex.Message);
            _dialogService.Error("导出失败：" + ex.Message, "导出失败");
        }
    }

    private void RestartElevated()
    {
        if (IsElevated)
        {
            _dialogService.Info("当前已经以管理员权限运行。", "提示");
            return;
        }

        if (!_dialogService.Confirm(
                "以管理员身份重启",
                "将以管理员身份重新启动本程序（会弹出 UAC 确认框）。\n重启后可读取系统保护进程的模块、线程与命令行等完整底层数据。\n\n继续吗？"))
        {
            return;
        }

        if (ElevationService.TryRestartElevated(out string? error))
        {
            Application.Current?.Shutdown();
        }
        else
        {
            _dialogService.Error($"以管理员身份重启失败：{error}", "重启失败");
        }
    }

    private void RaiseInterventionCanExecuteChanged()
    {
        KillCommand.RaiseCanExecuteChanged();
        KillTreeCommand.RaiseCanExecuteChanged();
        OpenLocationCommand.RaiseCanExecuteChanged();
        CopyPidCommand.RaiseCanExecuteChanged();
    }

    #endregion

    public void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= OnTimerTick;

        foreach (ProcessInfo process in _processCache.Values)
        {
            process.ExpansionChanged -= OnProcessExpansionChanged;
        }

        _processCache.Clear();
        Rows.Clear();
    }
}
