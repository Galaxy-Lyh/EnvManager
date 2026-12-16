using System;
using System.Linq;
using System.Windows;
using Microsoft.Win32;

namespace EnvManager.App.Services;

/// <summary>运行时切换主题与语言资源字典,并广播语言变更。</summary>
public static class UiResources
{
    private static readonly Uri DarkUri = new("Themes/Dark.xaml", UriKind.Relative);
    private static readonly Uri LightUri = new("Themes/Light.xaml", UriKind.Relative);
    private static readonly Uri ZhUri = new("Languages/zh.xaml", UriKind.Relative);
    private static readonly Uri EnUri = new("Languages/en.xaml", UriKind.Relative);

    /// <summary>用户设置的主题:"dark" / "light" / "system"。</summary>
    public static string Theme { get; private set; } = "dark";

    /// <summary>实际生效的主题:"dark" / "light"(system 已解析)。</summary>
    public static string EffectiveTheme { get; private set; } = "dark";

    public static string Language { get; private set; } = "zh";

    /// <summary>语言资源变化后触发(导航项等绑定值需要重建的场景监听此事件)。</summary>
    public static event Action? LanguageChanged;

    public static void Apply(string theme, string language)
    {
        Theme = theme is "light" or "system" ? theme : "dark";
        EffectiveTheme = Theme == "system" ? (IsSystemLightTheme() ? "light" : "dark") : Theme;
        Language = language == "en" ? "en" : "zh";

        var dicts = Application.Current.Resources.MergedDictionaries;
        // App.xaml 只合并 Shell.xaml;索引 1/2 依次是主题、语言字典
        while (dicts.Count > 1)
        {
            dicts.RemoveAt(dicts.Count - 1);
        }

        dicts.Add(new ResourceDictionary { Source = EffectiveTheme == "light" ? LightUri : DarkUri });
        dicts.Add(new ResourceDictionary { Source = Language == "en" ? EnUri : ZhUri });

        LanguageChanged?.Invoke();
    }

    /// <summary>读交互用户(而非提权管理员账户)的 AppsUseLightTheme。</summary>
    private static bool IsSystemLightTheme()
    {
        const string sub = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        try
        {
            var sid = App.InteractiveUser is { Success: true } ? App.InteractiveUser.Sid : null;
            using var key = sid is not null
                ? Registry.Users.OpenSubKey($@"{sid}\{sub}")
                : Registry.CurrentUser.OpenSubKey(sub);
            return key?.GetValue("AppsUseLightTheme") is not int v || v != 0;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>按资源键取当前语言的字符串。</summary>
    public static string T(string key) => Application.Current.Resources[key] as string ?? key;
}
