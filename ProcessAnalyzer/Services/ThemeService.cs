using System.Collections.ObjectModel;
using System.Windows;

namespace ProcessAnalyzer.Services;

/// <summary>
/// 主题服务：在 <c>Themes/Light.xaml</c> 与 <c>Themes/Dark.xaml</c> 之间切换。
/// 两个字典定义完全相同的资源键，所有界面元素通过 <c>DynamicResource</c> 引用，
/// 因此换肤是"替换资源字典"级别的瞬时操作，无需重建界面。
/// </summary>
public static class ThemeService
{
    private const string LightSource = "Themes/Light.xaml";
    private const string DarkSource = "Themes/Dark.xaml";

    public static bool IsDark { get; private set; }

    public static event EventHandler<bool>? ThemeChanged;

    public static void Apply(bool dark)
    {
        Application? app = Application.Current;
        if (app is null)
        {
            return;
        }

        string target = dark ? DarkSource : LightSource;

        try
        {
            Collection<ResourceDictionary> dictionaries = app.Resources.MergedDictionaries;
            ResourceDictionary? existing = dictionaries.FirstOrDefault(static d =>
                d.Source is not null &&
                (d.Source.OriginalString.EndsWith("Light.xaml", StringComparison.OrdinalIgnoreCase) ||
                 d.Source.OriginalString.EndsWith("Dark.xaml", StringComparison.OrdinalIgnoreCase)) &&
                d.Source.OriginalString.Contains("Themes", StringComparison.OrdinalIgnoreCase));

            var replacement = new ResourceDictionary { Source = new Uri(target, UriKind.Relative) };

            if (existing is not null)
            {
                int index = dictionaries.IndexOf(existing);
                dictionaries.RemoveAt(index);
                dictionaries.Insert(index, replacement);
            }
            else
            {
                dictionaries.Insert(0, replacement);
            }

            IsDark = dark;
            ThemeChanged?.Invoke(null, dark);
        }
        catch (Exception)
        {
            // 主题切换失败不应该影响主功能。
        }
    }

    public static void Toggle() => Apply(!IsDark);
}
