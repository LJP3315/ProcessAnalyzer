using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ProcessAnalyzer.Models;
using ProcessAnalyzer.Services;
using ProcessAnalyzer.ViewModels;

namespace ProcessAnalyzer;

/// <summary>
/// 主窗口（View 层）。
/// 只保留必须由视图承担的职责：排序事件转发、键盘快捷键、焦点管理；
/// 所有业务逻辑位于 <see cref="MainViewModel"/>。
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;

        InitializeComponent();

        DataContext = viewModel;
        Loaded += OnLoaded;
        Closed += OnClosed;
        ThemeService.ThemeChanged += OnThemeChanged;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;

        // 同步初始排序指示器（默认按进程名升序）。
        ApplySortIndicator();
        ApplyTitleBarTheme();
        RestoreWindowState();
        await _viewModel.InitializeAsync();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        PersistWindowState();
        ThemeService.ThemeChanged -= OnThemeChanged;
        _viewModel.Dispose();
    }

    /// <summary>恢复上次关闭时的窗口大小、位置、最大化状态与详情面板高度。</summary>
    private void RestoreWindowState()
    {
        AppSettings settings = _viewModel.Settings;

        Width = Math.Max(MinWidth, settings.WindowWidth);
        Height = Math.Max(MinHeight, settings.WindowHeight);

        if (settings.HasWindowPosition)
        {
            Left = ClampToVirtualScreen(settings.WindowLeft!.Value, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenWidth, 240);
            Top = ClampToVirtualScreen(settings.WindowTop!.Value, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenHeight, 160);
        }

        if (settings.WindowMaximized)
        {
            WindowState = WindowState.Maximized;
        }

        if (settings.DetailsHeight > 0)
        {
            DetailsRow.Height = new GridLength(settings.DetailsHeight);
        }
    }

    /// <summary>把窗口位置限制在虚拟屏幕范围内，避免换显示器后窗口跑到屏幕外。</summary>
    private static double ClampToVirtualScreen(double value, double origin, double extent, double visibleMinimum)
        => Math.Clamp(value, origin, origin + Math.Max(0, extent - visibleMinimum));

    /// <summary>关闭时把界面状态写回 settings.json。</summary>
    private void PersistWindowState()
    {
        AppSettings settings = _viewModel.Settings;

        if (WindowState == WindowState.Maximized)
        {
            settings.WindowMaximized = true;
            Rect bounds = RestoreBounds;
            settings.WindowWidth = bounds.Width > 0 ? bounds.Width : Width;
            settings.WindowHeight = bounds.Height > 0 ? bounds.Height : Height;
            settings.WindowLeft = bounds.Left;
            settings.WindowTop = bounds.Top;
        }
        else
        {
            settings.WindowMaximized = false;
            settings.WindowWidth = Width;
            settings.WindowHeight = Height;
            settings.WindowLeft = Left;
            settings.WindowTop = Top;
        }

        if (DetailsRow.Height.IsAbsolute)
        {
            settings.DetailsHeight = DetailsRow.Height.Value;
        }

        _viewModel.PersistSettings();
    }

    private void OnThemeChanged(object? sender, bool dark) => ApplyTitleBarTheme();

    private void ApplyTitleBarTheme() =>
        WindowChrome.ApplyDarkTitleBar(this, ThemeService.IsDark);

    /// <summary>
    /// 接管 DataGrid 的排序：由 ViewModel 自行排序，
    /// 才能在"进程树"模式下保持父子缩进顺序（父节点必须先于子节点出现）。
    /// </summary>
    private void ProcessGrid_OnSorting(object sender, DataGridSortingEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel || string.IsNullOrEmpty(e.Column.SortMemberPath))
        {
            return;
        }

        e.Handled = true;
        viewModel.SortBy(e.Column.SortMemberPath);

        foreach (DataGridColumn column in ProcessGrid.Columns)
        {
            column.SortDirection = null;
        }

        e.Column.SortDirection = viewModel.SortDirection;
    }

    private void ProcessGrid_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && _viewModel.KillCommand.CanExecute(null))
        {
            _viewModel.KillCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Space && ProcessGrid.SelectedItem is ProcessInfo { HasChildren: true } process)
        {
            process.IsExpanded = !process.IsExpanded;
            e.Handled = true;
        }
    }

    /// <summary>双击有子进程的行，展开 / 折叠该子树。</summary>
    private void ProcessGrid_OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ProcessGrid.SelectedItem is ProcessInfo { HasChildren: true } process)
        {
            process.IsExpanded = !process.IsExpanded;
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    private void ApplySortIndicator()
    {
        foreach (DataGridColumn column in ProcessGrid.Columns)
        {
            column.SortDirection = string.Equals(column.SortMemberPath, _viewModel.SortMemberPath, StringComparison.Ordinal)
                ? _viewModel.SortDirection
                : null;
        }
    }
}
