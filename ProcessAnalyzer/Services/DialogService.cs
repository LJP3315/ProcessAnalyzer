using System.Windows;
using Microsoft.Win32;

namespace ProcessAnalyzer.Services;

/// <summary>
/// 对话框服务抽象。ViewModel 通过它弹窗，从而保持可测试、不直接依赖 <see cref="MessageBox"/>。
/// </summary>
public interface IDialogService
{
    bool Confirm(string title, string message, bool danger = false);

    void Info(string message, string title = "提示");

    void Error(string message, string title = "错误");

    /// <summary>弹出"另存为"对话框；用户取消时返回 <c>null</c>。</summary>
    string? PickSaveFile(string defaultFileName, string filter);
}

/// <inheritdoc />
public sealed class DialogService : IDialogService
{
    public bool Confirm(string title, string message, bool danger = false)
    {
        MessageBoxResult result = MessageBox.Show(
            Application.Current.MainWindow,
            message,
            title,
            MessageBoxButton.OKCancel,
            danger ? MessageBoxImage.Warning : MessageBoxImage.Question,
            MessageBoxResult.Cancel);

        return result == MessageBoxResult.OK;
    }

    public void Info(string message, string title = "提示")
        => Show(message, title, MessageBoxImage.Information);

    public void Error(string message, string title = "错误")
        => Show(message, title, MessageBoxImage.Error);

    public string? PickSaveFile(string defaultFileName, string filter)
    {
        var dialog = new SaveFileDialog
        {
            FileName = defaultFileName,
            Filter = filter,
            AddExtension = true,
            OverwritePrompt = true,
            DefaultExt = System.IO.Path.GetExtension(defaultFileName),
        };

        bool? result = dialog.ShowDialog(Application.Current.MainWindow);
        return result == true ? dialog.FileName : null;
    }

    private static void Show(string message, string title, MessageBoxImage image)
    {
        Window? owner = Application.Current?.MainWindow;
        if (owner is null)
        {
            MessageBox.Show(message, title, MessageBoxButton.OK, image);
            return;
        }

        MessageBox.Show(owner, message, title, MessageBoxButton.OK, image);
    }
}
