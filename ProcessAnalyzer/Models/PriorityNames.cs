namespace ProcessAnalyzer.Models;

/// <summary>
/// 进程优先级类别的中文显示名。
/// 模型内部保留 <see cref="System.Diagnostics.ProcessPriorityClass"/> 的英文名（便于排序 / 导出），
/// 界面展示使用中文，避免 "AboveNormal" 之类在窄列中被截断。
/// </summary>
public static class PriorityNames
{
    public static string ToDisplay(string? priorityClass) => priorityClass switch
    {
        "Idle" => "空闲",
        "BelowNormal" => "低于正常",
        "Normal" => "正常",
        "AboveNormal" => "高于正常",
        "High" => "高",
        "RealTime" => "实时",
        _ => "—",
    };
}
