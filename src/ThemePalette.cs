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
    /// <summary>自定义颜色的配置键（RGB 由配置里的 CustomAccentR/G/B 决定）。</summary>
    public const string CustomKey = "custom";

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

    /// <summary>启动期调用：把绑定源设成配置中的主题色（支持内置主题与自定义 RGB）。</summary>
    public static void Initialize(string? key, int customR = 27, int customG = 122, int customB = 214)
        => SetAccent(key, customR, customG, customB);

    /// <summary>运行时换色：只改绑定源，三个 brush 与整个界面即时刷新。</summary>
    public static void SetAccent(string? key, int customR = 27, int customG = 122, int customB = 214)
    {
        if (key == CustomKey)
        {
            SetCustom(customR, customG, customB);
            return;
        }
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

    /// <summary>自定义颜色：按 RGB 生成主题色、深色（用于强调文字）与浅色底（用于标签/高亮）。</summary>
    public static void SetCustom(int r, int g, int b)
    {
        try
        {
            var (accent, dark, soft) = DeriveCustomColors(r, g, b);
            var c = ThemeColors.Instance;
            c.Accent = accent;
            c.AccentDark = dark;
            c.AccentSoft = soft;
        }
        catch (Exception ex)
        {
            Log.Write("自定义主题色失败: " + ex.Message);
        }
    }

    /// <summary>由 RGB 推导自定义主题的三个颜色（纯计算，便于测试）。</summary>
    public static (Color Accent, Color Dark, Color Soft) DeriveCustomColors(int r, int g, int b)
    {
        r = Math.Clamp(r, 0, 255);
        g = Math.Clamp(g, 0, 255);
        b = Math.Clamp(b, 0, 255);
        var accent = Color.FromRgb((byte)r, (byte)g, (byte)b);

        // 深色：常规压暗到 82%；颜色很浅时再压到亮度 150，保证在浅底上的文字可读
        double lum = 0.299 * r + 0.587 * g + 0.114 * b;
        double factor = lum > 150 ? 150.0 / Math.Max(1, lum) : 0.82;
        var dark = Color.FromRgb(
            (byte)Math.Round(r * factor),
            (byte)Math.Round(g * factor),
            (byte)Math.Round(b * factor));

        // 浅色底：向白色混入 10% 主题色
        var soft = Color.FromRgb(
            (byte)Math.Round(255 - (255 - r) * 0.10),
            (byte)Math.Round(255 - (255 - g) * 0.10),
            (byte)Math.Round(255 - (255 - b) * 0.10));

        return (accent, dark, soft);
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
