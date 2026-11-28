using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using ProcessAnalyzer.Models;

namespace ProcessAnalyzer.Services;

/// <summary>
/// 设置持久化：把界面状态读写到 <c>%LOCALAPPDATA%\ProcessAnalyzer\settings.json</c>。
/// 任何读写失败（磁盘只读、文件损坏、并发占用）都退化为默认值，绝不阻断程序启动。
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public SettingsService(string? filePath = null)
    {
        FilePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ProcessAnalyzer",
            "settings.json");
    }

    public string FilePath { get; }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return new AppSettings();
            }

            string json = File.ReadAllText(FilePath);
            AppSettings? settings = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);
            if (settings is null)
            {
                return new AppSettings();
            }

            return Sanitize(settings);
        }
        catch (Exception)
        {
            return new AppSettings();
        }
    }

    public bool Save(AppSettings settings)
    {
        try
        {
            string? directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, SerializerOptions));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>把不可能的数值收敛到合法范围，避免手改配置文件导致界面异常。</summary>
    private static AppSettings Sanitize(AppSettings settings)
    {
        settings.RefreshIntervalSeconds = Math.Clamp(settings.RefreshIntervalSeconds, 0.3, 10);
        settings.WindowWidth = Math.Clamp(settings.WindowWidth, 960, 8000);
        settings.WindowHeight = Math.Clamp(settings.WindowHeight, 600, 8000);
        settings.DetailsHeight = Math.Clamp(settings.DetailsHeight, 120, 1200);

        if (!Enum.TryParse(settings.ViewMode, ignoreCase: true, out ViewModels.ViewMode _))
        {
            settings.ViewMode = nameof(ViewModels.ViewMode.List);
        }

        if (string.IsNullOrWhiteSpace(settings.SortKey))
        {
            settings.SortKey = "Name";
        }

        return settings;
    }
}
