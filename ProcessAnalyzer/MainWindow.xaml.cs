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
        await _viewModel.InitializeAsync();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        ThemeService.ThemeChanged -= OnThemeChanged;
        _viewModel.Dispose();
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
