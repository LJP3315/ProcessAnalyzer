using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProcessAnalyzer.Models;

/// <summary>
/// 需要跨会话保存的界面状态。
/// 保存位置：<c>%LOCALAPPDATA%\ProcessAnalyzer\settings.json</c>。
/// 特意不保存列宽：表格使用星号列宽以自适应窗口大小，固定像素列宽反而会破坏响应式布局。
/// </summary>
public sealed class AppSettings
{
    public bool IsDarkTheme { get; set; }

    public double RefreshIntervalSeconds { get; set; } = 1.5;

    public string ViewMode { get; set; } = nameof(ProcessAnalyzer.ViewModels.ViewMode.List);

    public string SortKey { get; set; } = "Name";

    public bool SortDescending { get; set; }

    public bool OnlyWindowed { get; set; }

    public bool OnlyHighMemory { get; set; }

    public bool OnlyActiveCpu { get; set; }

    public double WindowWidth { get; set; } = 1200;

    public double WindowHeight { get; set; } = 760;

    public double? WindowLeft { get; set; }

    public double? WindowTop { get; set; }

    public bool WindowMaximized { get; set; }

    /// <summary>底部详情面板高度。</summary>
    public double DetailsHeight { get; set; } = 270;

    [JsonIgnore]
    public bool HasWindowPosition => WindowLeft is not null && WindowTop is not null;
}
