using System;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Media;
using Sts2Launcher.Models;

namespace Sts2Launcher;

/// <summary>
/// PCL2 风格的六款主题色。
///
/// 换色＝改绑定源 → 三个共享 brush 的 Color 一起变 —— 不重建窗口、不重启进程、窗口位置不动。
///
/// 踩过的坑（本机 WPF 实测）：
///   1. brush 放进 ResourceDictionary 会被立刻 Freeze；冻结后改 Color 抛「对象处于只读状态」，
///      而替换字典条目又会破坏 BAML 的 DeferredResourceReference，模板里的
///      {StaticResource Accent} 抛 XamlParseException「无法找到名为 Accent 的资源」。
///   2. 改用 {x:Static} 引用代码里的静态 brush，窗口能正常渲染，但 WPF 封存 Style / 解析
///      BAML 时仍会 Freeze 这个 Freezable，一样改不了 Color。
///   3. SolidColorBrush 是 sealed，不能靠子类覆写 FreezeCore 拒绝冻结。
///
/// 最终方案：给每个 brush 的 ColorProperty 挂一条到 ThemeColors 的绑定。带绑定的 Freezable
/// 的 CanFreeze=false，WPF 不会再冻结它；换色时只改 ThemeColors 的三个属性，绑定把新 Color
/// 推给 brush，所有已创建的窗口 / ControlTemplate / Style 立即刷新。
/// AccentOnText 是各主题共用的浅色文字，留在 App.xaml 不变。
/// </summary>
public static class ThemePalette
{
    public static readonly (string Key, string Name, string Accent, string Dark, string Soft)[] All =
    {
        ("blue",   "龙猫蓝", "#1B7AD6", "#1467B8", "#E9F3FD"),
        ("teal",   "甜柠青", "#0E9A9A", "#0B7E7E", "#E4F6F5"),
        ("green",  "小草绿", "#2E9E5B", "#248049", "#E7F6EC"),
        ("amber",  "菠萝黄", "#B8791B", "#98630F", "#FBF2DF"),
        ("brown",  "橡木棕", "#8B5E3C", "#724B2F", "#F5EDE6"),
        ("indigo", "极客蓝", "#5A4FCF", "#483EB0", "#EEEBFA"),
    };

    /// <summary>XAML 通过 {x:Static} 引用；这三个 brush 从不进资源字典，且因带绑定而不可冻结。</summary>
    public static SolidColorBrush AccentBrush { get; } = Bind(nameof(ThemeColors.Accent));
    public static SolidColorBrush AccentDarkBrush { get; } = Bind(nameof(ThemeColors.AccentDark));
    public static SolidColorBrush AccentSoftBrush { get; } = Bind(nameof(ThemeColors.AccentSoft));

    private static SolidColorBrush Bind(string path)
    {
        var brush = new SolidColorBrush();
        BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty,
            new Binding(path) { Source = ThemeColors.Instance, Mode = BindingMode.OneWay });
        return brush;
    }

    public static (string Key, string Name, string Accent, string Dark, string Soft) Find(string? key)
    {
        foreach (var t in All)
            if (t.Key == key) return t;
        return All[0];
    }

    /// <summary>启动期调用：把绑定源设成配置中的主题色。</summary>
    public static void Initialize(string? key) => SetAccent(key);

    /// <summary>运行时换色：只改绑定源，三个 brush 与整个界面即时刷新。</summary>
    public static void SetAccent(string? key)
    {
        var t = Find(key);
        try
        {
            var c = ThemeColors.Instance;
            c.Accent = Parse(t.Accent);
            c.AccentDark = Parse(t.Dark);
            c.AccentSoft = Parse(t.Soft);
        }
        catch (Exception ex)
        {
            Log.Write("主题换色失败: " + ex.Message + " (frozen=" + AccentBrush.IsFrozen + ")");
        }
    }

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}

/// <summary>主题色绑定源：属性变化通过 INotifyPropertyChanged 推给三个共享 brush。</summary>
public sealed class ThemeColors : INotifyPropertyChanged
{
    public static ThemeColors Instance { get; } = new();

    private Color _accent = (Color)ColorConverter.ConvertFromString("#1B7AD6");
    private Color _accentDark = (Color)ColorConverter.ConvertFromString("#1467B8");
    private Color _accentSoft = (Color)ColorConverter.ConvertFromString("#E9F3FD");

    public Color Accent
    {
        get => _accent;
        set { if (_accent != value) { _accent = value; OnPropertyChanged(nameof(Accent)); } }
    }

    public Color AccentDark
    {
        get => _accentDark;
        set { if (_accentDark != value) { _accentDark = value; OnPropertyChanged(nameof(AccentDark)); } }
    }

    public Color AccentSoft
    {
        get => _accentSoft;
        set { if (_accentSoft != value) { _accentSoft = value; OnPropertyChanged(nameof(AccentSoft)); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
