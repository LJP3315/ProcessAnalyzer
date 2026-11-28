using System.IO;
using System.Windows;
using System.Windows.Threading;
using ProcessAnalyzer.Models;
using ProcessAnalyzer.Services;
using ProcessAnalyzer.ViewModels;

namespace ProcessAnalyzer;

/// <summary>
/// 应用入口：组装依赖（手工构造函数注入）、注册全局异常处理、创建主窗口。
/// </summary>
public partial class App : Application
{
    private const string ProductFolder = "ProcessAnalyzer";

    private MainViewModel? _viewModel;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        RegisterGlobalExceptionHandlers();

        // 读取上次保存的界面设置（主题、刷新间隔、视图模式、窗口位置等）。
        var settingsService = new SettingsService();
        AppSettings settings = settingsService.Load();

        // 默认/上次的主题必须在创建窗口之前应用，避免启动时闪烁。
        ThemeService.Apply(settings.IsDarkTheme);

        var snapshotService = new ProcessSnapshotService();
        var detailService = new ProcessDetailService();
        var actionService = new ProcessActionService();
        var dialogService = new DialogService();

        _viewModel = new MainViewModel(
            snapshotService,
            detailService,
            actionService,
            dialogService,
            settingsService,
            settings);

        var window = new MainWindow(_viewModel);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _viewModel?.Dispose();
        base.OnExit(e);
    }

    #region 全局异常处理

    private void RegisterGlobalExceptionHandlers()
    {
        // 1) UI 线程异常：弹出提示并标记为已处理，保证界面不崩溃。
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        // 2) 非 UI 线程的未处理异常：只记录日志（进程即将退出，避免再弹窗）。
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogException(args.ExceptionObject as Exception);

        // 3) 被丢弃的 Task 异常：标记为已观察，避免终结器线程再次抛出。
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogException(args.Exception);
            args.SetObserved();
        };
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        LogException(e.Exception);

        MessageBox.Show(
            $"程序遇到一个未处理的异常，已阻止其导致崩溃：\n\n{e.Exception.Message}\n\n详细信息已记录到：\n{LogFilePath}",
            "进程分析器 - 未处理异常",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private static string LogFilePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ProductFolder,
            "logs",
            "error.log");

    private static void LogException(Exception? exception)
    {
        if (exception is null)
        {
            return;
        }

        try
        {
            string path = LogFilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(
                path,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {exception.GetType().Name}: {exception.Message}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // 日志写入失败不能再次引发异常。
        }
    }

    #endregion
}
