using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Sts2Launcher.Models;
using Sts2Launcher.Services;

namespace Sts2Launcher;

public partial class MainWindow : Window
{
    private LauncherConfig _cfg = new();
    private GameLauncher _launcher = null!;
    private bool _busy;
    private bool _loading = true;
    // 原底部提示栏改为右下角侧边 Toast：保留 HintBar.Text = "..." 的写法，统一转成 Toast 通知
    private readonly HintBarProxy _hintBarProxy;
    private HintBarProxy HintBar => _hintBarProxy;
    private DispatcherTimer? _notifyTimer;
    private int _notifySeq;
    // 上次轮询到的游戏运行状态：外部启动/退出的游戏也要切换按钮、自动应用待生效 Mod 改动
    private bool _gameWasRunning;
    private DispatcherTimer? _gameWatcher;

    private readonly ObservableCollection<ModItem> _mods = new();
    // 右上角下载管理：只保留进行中的任务
    private readonly ObservableCollection<DownloadTask> _downloadTasks = new();
    private bool _orderDirty;
    private Point _dragStart;
    private ModItem? _dragItem;
    private bool _dragPending;

    // Mod 下载页状态
    private readonly ObservableCollection<ModCardItem> _downloadCards = new();
    // 游戏本体页：历史备份列表（单选切换版本）
    private readonly ObservableCollection<BackupItem> _backups = new();
    private ModSource _currentSource = ModSource.Apricity;
    private int _downloadPage = 1;
    private bool _downloadHasMore;
    private string _downloadKeyword = "";
    private bool _downloadLoading;
    private bool _nexusGuideOpen;

    // 下载页顶部线路自检
    private readonly ObservableCollection<LineHealthItem> _lineHealth = new();
    private DateTime _lineHealthAt = DateTime.MinValue;
    private bool _lineHealthRunning;
    /// <summary>自检结果复用时长：这段时间内重复进下载页不再重复探测。</summary>
    private static readonly TimeSpan LineHealthTtl = TimeSpan.FromMinutes(5);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public MainWindow()
    {
        InitializeComponent();
        _hintBarProxy = new HintBarProxy(msg => ShowToast(msg));

        // 关于页版本号改为运行时读程序集版本：以后只改 csproj 里的 <Version>，
        // 关于页就会自动跟着变，不会再出现写死旧版本号、发版忘改的情况。
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        AboutLauncherVersion.Text = "版本 " + (v is null ? "—" : $"{v.Major}.{v.Minor}.{v.Build}");

        // 下载页：绑定卡片列表与默认线路
        DownloadGrid.ItemsSource = _downloadCards;
        BackupList.ItemsSource = _backups;
        UpdateSourceButtons();
    }

    private void Window_SourceInitialized(object sender, EventArgs e)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
        }
        catch { /* 旧系统不支持圆角时保持方角 */ }
    }

    // ===== 标题栏 =====

    private void Minimize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize()
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Window_StateChanged(object sender, EventArgs e)
    {
        try
        {
            MaximizeIcon.Data = (Geometry)FindResource(
                WindowState == WindowState.Maximized ? "IpCopy" : "IpSquare");
        }
        catch { /* 图标切换失败不影响窗口 */ }
    }

    private static T? FindAncestor<T>(DependencyObject node) where T : DependencyObject
    {
        while (node != null)
        {
            if (node is T match) return match;
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.OriginalSource is DependencyObject d && FindAncestor<Button>(d) != null) return;
        if (e.ClickCount == 2) { ToggleMaximize(); return; }
        DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    // ===== 顶栏栏目 / 设置侧栏 =====

    private void NavTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b) SetActivePage(b.Uid);
    }

    private string _activePageKey = "start";

    private static int PageOrder(string key) => key switch
    {
        "start" => 0,
        "mods" => 1,
        "download" => 2,
        "game" => 3,
        "settings" => 4,
        _ => 0
    };

    private void SetActivePage(string key)
    {
        bool changed = key != _activePageKey;
        int direction = PageOrder(key) >= PageOrder(_activePageKey) ? 1 : -1;

        PageStart.Visibility = key == "start" ? Visibility.Visible : Visibility.Collapsed;
        PageMods.Visibility = key == "mods" ? Visibility.Visible : Visibility.Collapsed;
        PageDownload.Visibility = key == "download" ? Visibility.Visible : Visibility.Collapsed;
        PageGame.Visibility = key == "game" ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = key == "settings" ? Visibility.Visible : Visibility.Collapsed;

        TabStart.Tag = key == "start" ? "active" : "";
        TabMods.Tag = key == "mods" ? "active" : "";
        TabDownload.Tag = key == "download" ? "active" : "";
        TabGame.Tag = key == "game" ? "active" : "";
        TabSettings.Tag = key == "settings" ? "active" : "";

        _cfg.ActivePage = key;
        if (!_loading) ConfigService.Save(_cfg);
        if (key == "game") RefreshGamePage();
        if (key != "download" && ModDetailPanel.Visibility == Visibility.Visible)
        {
            _currentDetailCard = null;
            _currentDetail = null;
            ModDetailPanel.Visibility = Visibility.Collapsed;
        }
        if (key == "download")
        {
            _ = RefreshLineHealthAsync();   // 5 分钟内检测过就复用，不会每次进页面都发请求
            if (_downloadCards.Count == 0) _ = LoadDownloadsAsync();
        }

        // 页面切换动画：淡入 + 按导航顺序从右/左侧轻滑进来
        if (!_loading && changed)
        {
            FrameworkElement? page = key switch
            {
                "mods" => PageMods,
                "download" => PageDownload,
                "game" => PageGame,
                "settings" => PageSettings,
                _ => PageStart
            };
            if (page != null) AnimatePageIn(page, direction);
        }
        _activePageKey = key;
    }

    /// <summary>切换页面时的入场动画：淡入 + 轻微横向滑入（方向按导航栏左右顺序）。</summary>
    private static void AnimatePageIn(FrameworkElement page, int direction)
    {
        if (page == null) return;
        var tt = page.RenderTransform as TranslateTransform;
        if (tt == null || tt.IsFrozen)
        {
            tt = new TranslateTransform();
            page.RenderTransform = tt;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        page.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        tt.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(26 * direction, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
    }

    private void SideTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b) SetActiveSettingsTab(b.Uid);
    }

    private void SetActiveSettingsTab(string key)
    {
        PanelGeneral.Visibility = key == "general" ? Visibility.Visible : Visibility.Collapsed;
        PanelPersonal.Visibility = key == "personal" ? Visibility.Visible : Visibility.Collapsed;
        PanelAdvanced.Visibility = key == "advanced" ? Visibility.Visible : Visibility.Collapsed;
        PanelAbout.Visibility = key == "about" ? Visibility.Visible : Visibility.Collapsed;

        SideGeneral.Tag = key == "general" ? "active" : "";
        SidePersonal.Tag = key == "personal" ? "active" : "";
        SideAdvanced.Tag = key == "advanced" ? "active" : "";
        SideAbout.Tag = key == "about" ? "active" : "";

        _cfg.ActiveSettingsTab = key;
        if (!_loading) ConfigService.Save(_cfg);
        if (key == "advanced") RefreshLogView();

        // 动效：高亮块滑到新页签，内容轻微淡入上移。首次布局（_loading）时只定位不动画。
        UpdateSideIndicator(key, !_loading);
        if (!_loading)
        {
            var panel = key switch
            {
                "personal" => (FrameworkElement)PanelPersonal,
                "advanced" => PanelAdvanced,
                "about" => PanelAbout,
                _ => PanelGeneral
            };
            AnimatePanelIn(panel);
        }
    }

    /// <summary>
    /// 设置页左侧的选中高亮块滑到指定页签。
    /// 页签还没布局（ActualHeight 为 0，比如设置页还没显示过）时先不动，
    /// 等 PageSettings 可见后由 IsVisibleChanged 再定位一次。
    /// </summary>
    private void UpdateSideIndicator(string key, bool animate)
    {
        var btn = key switch
        {
            "personal" => SidePersonal,
            "advanced" => SideAdvanced,
            "about" => SideAbout,
            _ => SideGeneral
        };
        if (btn == null || SideIndicator == null || SideTabsHost == null) return;
        if (btn.ActualHeight <= 0) return;          // 还没布局，等可见后再说

        var p = btn.TranslatePoint(new Point(0, 0), SideTabsHost);
        SideIndicator.Height = btn.ActualHeight;
        SideIndicator.Opacity = 1;

        if (!animate)
        {
            SideIndicatorShift.BeginAnimation(TranslateTransform.YProperty, null);
            SideIndicatorShift.Y = p.Y;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        SideIndicatorShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(SideIndicatorShift.Y, p.Y, TimeSpan.FromMilliseconds(190))
            {
                EasingFunction = ease
            });
    }

    /// <summary>页签内容淡入 + 轻微上移，避免整块内容「啪」地换掉。</summary>
    private static void AnimatePanelIn(FrameworkElement panel)
    {
        if (panel == null) return;
        var tt = panel.RenderTransform as TranslateTransform;
        if (tt == null || tt.IsFrozen)
        {
            tt = new TranslateTransform();
            panel.RenderTransform = tt;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        panel.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        tt.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(210)) { EasingFunction = ease });
    }

    // 主题色 / 自定义颜色 / 自定义背景
    private bool _syncingCustomColor;

    private void BuildThemeSwatches()
    {
        ThemeSwatches.Children.Clear();
        foreach (var t in ThemePalette.All)
        {
            var swatch = new Button
            {
                Uid = t.Key,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(t.Accent)),
                Style = (Style)FindResource("ThemeSwatch"),
                ToolTip = t.Name,
                Margin = new Thickness(0, 0, 10, 8)
            };
            swatch.Click += ThemeSwatch_Click;
            ThemeSwatches.Children.Add(swatch);
        }

        // 彩色渐变色块：排在所有内置主题色后面，点击后展开 R/G/B 三个滑动条
        var custom = new Button
        {
            Uid = ThemePalette.CustomKey,
            Background = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop((Color)ColorConverter.ConvertFromString("#FF3B30"), 0.00),
                new GradientStop((Color)ColorConverter.ConvertFromString("#FF9500"), 0.18),
                new GradientStop((Color)ColorConverter.ConvertFromString("#FFCC00"), 0.36),
                new GradientStop((Color)ColorConverter.ConvertFromString("#34C759"), 0.54),
                new GradientStop((Color)ColorConverter.ConvertFromString("#00C7BE"), 0.68),
                new GradientStop((Color)ColorConverter.ConvertFromString("#1B7AD6"), 0.82),
                new GradientStop((Color)ColorConverter.ConvertFromString("#8E5BD9"), 1.00),
            }, new Point(0, 0), new Point(1, 1)),
            Style = (Style)FindResource("ThemeSwatch"),
            ToolTip = "自定义颜色（RGB）",
            Margin = new Thickness(0, 0, 10, 8)
        };
        custom.Click += ThemeSwatch_Click;
        ThemeSwatches.Children.Add(custom);
    }

    private void ThemeSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b) return;
        if (b.Uid == ThemePalette.CustomKey)
        {
            // 点彩色渐变色块：选中自定义颜色并展开三个 RGB 滑动条
            _cfg.ThemeAccent = ThemePalette.CustomKey;
            ThemePalette.SetCustom(_cfg.CustomAccentR, _cfg.CustomAccentG, _cfg.CustomAccentB);
            ApplyTheme(ThemePalette.CustomKey);
            ConfigService.Save(_cfg);
            HintBar.Text = $"已切换到自定义颜色（#{_cfg.CustomAccentR:X2}{_cfg.CustomAccentG:X2}{_cfg.CustomAccentB:X2}）。";
            return;
        }
        var theme = ThemePalette.Find(b.Uid);
        // 就地改共享 brush 的 Color：所有 StaticResource 引用即时刷新，
        // 不重建窗口、不重启进程，窗口位置 / 大小 / 最大化状态 / 当前页面全部保持。
        ThemePalette.SetAccent(theme.Key);
        ApplyTheme(theme.Key);
        ConfigService.Save(_cfg);
        HintBar.Text = $"主题色已切换为「{theme.Name}」。";
    }

    private void BtnResetTheme_Click(object sender, RoutedEventArgs e)
    {
        ThemePalette.SetAccent("blue");
        ApplyTheme("blue");
        ConfigService.Save(_cfg);
        HintBar.Text = "已恢复默认配色（龙猫蓝）。";
    }

    private void ApplyTheme(string key)
    {
        if (key == ThemePalette.CustomKey)
        {
            _cfg.ThemeAccent = ThemePalette.CustomKey;
            _syncingCustomColor = true;
            CustomRSlider.Value = _cfg.CustomAccentR;
            CustomGSlider.Value = _cfg.CustomAccentG;
            CustomBSlider.Value = _cfg.CustomAccentB;
            _syncingCustomColor = false;
            CustomColorPanel.Visibility = Visibility.Visible;
            ThemePalette.SetCustom(_cfg.CustomAccentR, _cfg.CustomAccentG, _cfg.CustomAccentB);
            UpdateCustomColorLabels();
            UpdateThemeSwatchActive();
            return;
        }

        var theme = ThemePalette.Find(key);
        _cfg.ThemeAccent = theme.Key;
        ThemeName.Text = theme.Name;
        CustomColorPanel.Visibility = Visibility.Collapsed;
        UpdateThemeSwatchActive();
    }

    private void UpdateThemeSwatchActive()
    {
        foreach (var child in ThemeSwatches.Children)
            if (child is Button b) b.Tag = b.Uid == _cfg.ThemeAccent ? "active" : "";
    }

    private void UpdateCustomColorLabels()
    {
        int r = _cfg.CustomAccentR, g = _cfg.CustomAccentG, b = _cfg.CustomAccentB;
        CustomRValue.Text = r.ToString();
        CustomGValue.Text = g.ToString();
        CustomBValue.Text = b.ToString();
        ThemeName.Text = $"自定义颜色（#{r:X2}{g:X2}{b:X2}）";
    }

    /// <summary>拖动任意一个 RGB 滑动条：实时改主题色并保存。</summary>
    private void CustomRgbSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _syncingCustomColor) return;
        if (CustomRSlider == null || CustomGSlider == null || CustomBSlider == null) return;

        _cfg.CustomAccentR = (int)Math.Round(CustomRSlider.Value);
        _cfg.CustomAccentG = (int)Math.Round(CustomGSlider.Value);
        _cfg.CustomAccentB = (int)Math.Round(CustomBSlider.Value);
        _cfg.ThemeAccent = ThemePalette.CustomKey;
        ThemePalette.SetCustom(_cfg.CustomAccentR, _cfg.CustomAccentG, _cfg.CustomAccentB);
        UpdateCustomColorLabels();
        UpdateThemeSwatchActive();
        ConfigService.Save(_cfg);
    }

    // ===== 自定义背景 =====

    private void ApplyCustomBackground()
    {
        try
        {
            var path = _cfg.CustomBackgroundPath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                WindowBackgroundImage.Source = null;
                WindowBackgroundLayer.Visibility = Visibility.Collapsed;
                BgPreviewImage.Source = null;
                BgPreviewHost.Visibility = Visibility.Collapsed;
                BgPathText.Text = string.IsNullOrWhiteSpace(path)
                    ? "当前未设置自定义背景"
                    : "背景图片不存在：" + path;
                BtnClearBackground.IsEnabled = !string.IsNullOrWhiteSpace(path);
                return;
            }

            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.DecodePixelWidth = 1600; // 控制内存占用，够铺满窗口即可
            bmp.EndInit();
            bmp.Freeze();

            WindowBackgroundImage.Source = bmp;
            WindowBackgroundLayer.Visibility = Visibility.Visible;
            BgPreviewImage.Source = bmp;
            BgPreviewHost.Visibility = Visibility.Visible;
            BgPathText.Text = "当前背景：" + Path.GetFileName(path);
            BtnClearBackground.IsEnabled = true;
        }
        catch (Exception ex)
        {
            Log.Write("加载自定义背景失败: " + ex.Message);
            WindowBackgroundImage.Source = null;
            WindowBackgroundLayer.Visibility = Visibility.Collapsed;
            BgPreviewImage.Source = null;
            BgPreviewHost.Visibility = Visibility.Collapsed;
            BgPathText.Text = "加载背景失败：" + ex.Message;
        }
    }

    private void BtnPickBackground_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择启动器背景图片",
            Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff|所有文件|*.*",
            CheckFileExists = true
        };
        if (!string.IsNullOrEmpty(_cfg.CustomBackgroundPath) && File.Exists(_cfg.CustomBackgroundPath))
            dlg.InitialDirectory = Path.GetDirectoryName(_cfg.CustomBackgroundPath);
        if (dlg.ShowDialog(this) != true) return;

        _cfg.CustomBackgroundPath = dlg.FileName;
        ConfigService.Save(_cfg);
        ApplyCustomBackground();
        HintBar.Text = "已设置自定义背景：" + Path.GetFileName(dlg.FileName);
    }

    private void BtnClearBackground_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_cfg.CustomBackgroundPath))
        {
            HintBar.Text = "当前没有设置自定义背景。";
            return;
        }
        _cfg.CustomBackgroundPath = "";
        ConfigService.Save(_cfg);
        ApplyCustomBackground();
        HintBar.Text = "已清除自定义背景。";
    }

    /// <summary>屏幕取色：全屏覆盖层点击任意位置取像素颜色，写入自定义 RGB 主题色。</summary>
    private void BtnPickScreenColor_Click(object sender, RoutedEventArgs e)
    {
        var picker = new ScreenColorPicker { Owner = this };
        if (picker.ShowDialog() == true && picker.PickedColor is Color c)
        {
            _syncingCustomColor = true;
            CustomRSlider.Value = c.R;
            CustomGSlider.Value = c.G;
            CustomBSlider.Value = c.B;
            _syncingCustomColor = false;

            _cfg.CustomAccentR = c.R;
            _cfg.CustomAccentG = c.G;
            _cfg.CustomAccentB = c.B;
            _cfg.ThemeAccent = ThemePalette.CustomKey;
            ThemePalette.SetCustom(c.R, c.G, c.B);
            UpdateCustomColorLabels();
            UpdateThemeSwatchActive();
            ConfigService.Save(_cfg);
            HintBar.Text = $"已从屏幕取色：#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
    }

    // ===== 右下角 Toast 通知 =====

    private enum ToastKind { Info, Success, Warning, Error }

    /// <summary>兼容原 HintBar.Text 赋值：写入后自动转成 Toast 通知。</summary>
    private sealed class HintBarProxy
    {
        private readonly Action<string> _show;
        private string _last = "";
        public HintBarProxy(Action<string> show) => _show = show;
        public string Text
        {
            get => _last;
            set
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                _last = value;
                _show(value);
            }
        }
    }

    private static ToastKind InferToastKind(string message)
    {
        if (message.Contains("请先") || message.Contains("正在运行") || message.Contains("未填写")
            || message.Contains("注意") || message.Contains("请稍候") || message.Contains("需要")
            || message.Contains("暂不可用") || message.Contains("未配置") || message.Contains("未完成")
            || message.Contains("无需") || message.Contains("没有"))
            return ToastKind.Warning;

        if (message.Contains("失败") || message.Contains("错误") || message.Contains("异常")
            || message.Contains("无效") || message.Contains("无法") || message.Contains("找不到")
            || message.Contains("未找到") || message.Contains("不可用"))
            return ToastKind.Error;

        if (message.Contains("已") || message.Contains("完成") || message.Contains("成功")
            || message.Contains("正常"))
            return ToastKind.Success;

        return ToastKind.Info;
    }

    /// <summary>显示一条右下角 Toast：深色粗竖线 + 图标 + 匹配色浅底，带弹出与离场动画。</summary>
    private void ShowToast(string message, ToastKind? kind = null, bool animate = true)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => ShowToast(message, kind, animate)));
            return;
        }

        message = message.Trim();
        var k = kind ?? InferToastKind(message);

        string barHex, bgHex, borderHex, iconKey;
        switch (k)
        {
            case ToastKind.Success:
                barHex = "#15803D"; bgHex = "#E8F7EE"; borderHex = "#B7E0C5"; iconKey = "IpCheck";
                break;
            case ToastKind.Warning:
                barHex = "#B45309"; bgHex = "#FFF5E7"; borderHex = "#F2D3A4"; iconKey = "IpCaution";
                break;
            case ToastKind.Error:
                barHex = "#B91C1C"; bgHex = "#FDECEC"; borderHex = "#F3B9B9"; iconKey = "IpCaution";
                break;
            default:
                barHex = "#1B7AD6"; bgHex = "#E9F3FD"; borderHex = "#BBD9F5"; iconKey = "IpInfo";
                break;
        }

        var barBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(barHex));
        ToastHost.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bgHex));
        ToastHost.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(borderHex));
        ToastBar.Background = barBrush;
        ToastIcon.Stroke = barBrush;
        if (TryFindResource(iconKey) is Geometry geo) ToastIcon.Data = geo;
        ToastText.Text = message;

        // 取消可能还在进行的离场动画，重新弹入
        ++_notifySeq;
        ToastHost.Visibility = Visibility.Visible;
        ToastHost.BeginAnimation(UIElement.OpacityProperty, null);
        ToastShift.BeginAnimation(TranslateTransform.XProperty, null);
        if (animate)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            ToastHost.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
            ToastShift.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(48, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        }
        else
        {
            // 仅更新已有 Toast 的文案（如下载进度）：不重播入场动画，只重置离场计时
            ToastHost.Opacity = 1;
            ToastShift.X = 0;
        }

        if (_notifyTimer == null)
        {
            _notifyTimer = new DispatcherTimer();
            _notifyTimer.Tick += (_, _) =>
            {
                _notifyTimer!.Stop();
                HideToast();
            };
        }
        _notifyTimer.Stop();
        _notifyTimer.Interval = TimeSpan.FromMilliseconds(
            k == ToastKind.Error ? 4600 : k == ToastKind.Warning ? 3800 : 3000);
        _notifyTimer.Start();
    }

    private void HideToast()
    {
        if (ToastHost.Visibility != Visibility.Visible) return;
        int seq = _notifySeq;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(ToastHost.Opacity, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (seq == _notifySeq && ToastHost.Opacity < 0.05)
                ToastHost.Visibility = Visibility.Collapsed;
        };
        ToastHost.BeginAnimation(UIElement.OpacityProperty, fade);
        ToastShift.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, 36, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
    }

    // ===== 生命周期 =====

    /// <summary>启动时修过哈希目录名时的提示，等后台初始化完再显示。</summary>
    private string? _renameNote;

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _cfg = ConfigService.Load();

        // 老版本下载会把 GUID 当 Mod 目录名，启动时一次性改成清单里的名字
        try
        {
            var renames = ModNameFixer.FixNoiseNames();
            if (renames.Count > 0)
            {
                foreach (var (from, to) in renames)
                {
                    int idx = _cfg.ModOrder.IndexOf(from);
                    if (idx >= 0) _cfg.ModOrder[idx] = to;
                }
                ConfigService.Save(_cfg);
                _renameNote = $"已把 {renames.Count} 个「一串数字/字母」的 Mod 目录改成正常名字。";
            }
        }
        catch (Exception ex) { Log.Write("修正 Mod 目录名失败: " + ex.Message); }
        ExtraArgsBox.Text = _cfg.ExtraArguments;
        LaunchCommandBox.Text = _cfg.LaunchCommand;
        _launcher = new GameLauncher(crash => Dispatcher.Invoke(() =>
        {
            // 游戏退出：先把游戏运行中记下的 Mod 改动真正写到磁盘，再刷新列表
            var applied = ApplyPendingModsQuietly();
            var msg = crash.Crashed ? "游戏异常退出，已生成崩溃分析。" : "游戏已退出，mods 目录已复原。";
            if (applied.Length > 0) msg = applied + " " + msg;
            SetBusy(false, msg);
            Refresh();
            if (crash.Crashed)
                ShowGameCrashAnalysis(crash);
        }));

        _loading = true;
        foreach (var obj in DriverCombo.Items)
            if (obj is ComboBoxItem item && item.Tag is string tag && tag == _cfg.RenderingDriver)
            { DriverCombo.SelectedItem = item; break; }
        if (DriverCombo.SelectedItem == null) DriverCombo.SelectedIndex = 0;
        ChkNoModsArg.IsChecked = _cfg.NomodsArgVerified;
        ChkWarnMissingPrereq.IsChecked = _cfg.WarnMissingPrereq;
        if (!string.IsNullOrEmpty(_cfg.NexusApiKey)) NexusKeyBox.Password = _cfg.NexusApiKey;
        UpdateNexusLoginStatus();
        ChkDownloadEnableByDefault.IsChecked = _cfg.DownloadEnableByDefault;
        foreach (var obj in DetailHeroModeCombo.Items)
            if (obj is ComboBoxItem item && item.Tag is string tag && tag == _cfg.DetailHeroMode)
            { DetailHeroModeCombo.SelectedItem = item; break; }
        if (DetailHeroModeCombo.SelectedItem == null) DetailHeroModeCombo.SelectedIndex = 0;
        ApplyDetailHeroMode();
        DownloadList.ItemsSource = _downloadTasks;
        InitLineHealth();
        LoadMemoryControls();
        RefreshOnlinePatchStatus();

        // 每 2 秒看一次游戏进程状态：外部启动 / 退出的游戏也能切换按钮状态、自动应用待生效改动
        _gameWatcher = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _gameWatcher.Tick += (_, _) => OnGameWatcherTick();
        _gameWatcher.Start();

        // 窗口尺寸 / 位置 / 状态记忆；坐标志整避免亚像素导致文字发虚
        if (_cfg.WindowWidth >= MinWidth && _cfg.WindowHeight >= MinHeight)
        {
            Width = Math.Round(_cfg.WindowWidth);
            Height = Math.Round(_cfg.WindowHeight);
        }
        if (_cfg.WindowLeft >= 0 && _cfg.WindowTop >= 0)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Math.Round(_cfg.WindowLeft);
            Top = Math.Round(_cfg.WindowTop);
        }
        if (_cfg.WindowStateName == "Maximized") WindowState = WindowState.Maximized;
        Window_StateChanged(this, EventArgs.Empty);

        BuildThemeSwatches();
        ApplyTheme(_cfg.ThemeAccent);
        ApplyCustomBackground();
        SetActivePage(_cfg.ActivePage);
        SetActiveSettingsTab(_cfg.ActiveSettingsTab);
        _loading = false;

        // 设置页第一次显示时按钮才完成布局，这时把高亮块放到正确位置（不带动画）
        PageSettings.IsVisibleChanged += (_, _) =>
        {
            if (PageSettings.IsVisible) UpdateSideIndicator(_cfg.ActiveSettingsTab, false);
        };

        // 关键：扫描磁盘/读日志/弹引导都是重活，若堵在 Loaded 里会拖住首帧绘制，
        // 表现为「窗口一片纯色，鼠标移上去触发重绘才出现按钮」（软件渲染 + overlay 注入时尤甚）。
        // 放到 Background 优先级，让窗口先把界面画出来，再做这些活。
        Dispatcher.BeginInvoke(new Action(() =>
        {
            var heal = VanillaGuard.SelfHeal();
            // 上次游戏运行中关掉了启动器：下次启动时自动补上待生效的 Mod 改动
            var applied = ApplyPendingModsQuietly();
            Refresh();

            if (!string.IsNullOrEmpty(heal))
                HintBar.Text = heal;
            else
            {
                var conflicts = ModScanner.Conflicts();
                if (conflicts.Count > 0)
                    HintBar.Text = "注意：mods 与 mods_disabled 有同名目录（" +
                                   string.Join("、", conflicts.Take(3)) + "），请手动整理，避免混淆。";
            }
            if (applied.Length > 0) HintBar.Text = applied;

            // 启动期路径自检：优先级最高，但非阻断（窗口照常可用）
            if (!string.IsNullOrEmpty(App.StartupWarning))
                HintBar.Text = App.StartupWarning;

            if (_renameNote != null) HintBar.Text = _renameNote;

            // 启动时检查更新（非阻断）：发现新版本弹窗提示，可勾选「不再显示」
            _ = CheckUpdateOnStartupAsync();
        }), DispatcherPriority.Background);
    }

    /// <summary>
    /// 首帧渲染完成后补一次强制重绘：软件渲染 + overlay 注入时首帧偶发只画背景色，
    /// 鼠标移上去才重画内容。这里在内容渲染后低优先级触发一次整体失效，确保内容被绘制。
    /// </summary>
    private void Window_ContentRendered(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            InvalidateVisual();
            // 逐个顶级子元素再失效一次，确保深层绑定控件也被重绘
            if (Content is Visual root)
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                    if (VisualTreeHelper.GetChild(root, i) is UIElement child)
                        child.InvalidateVisual();
            }
        }), DispatcherPriority.Background);
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        var bounds = WindowState == WindowState.Maximized
            ? RestoreBounds
            : new Rect(Left, Top, Width, Height);
        _cfg.WindowLeft = Math.Round(bounds.Left);
        _cfg.WindowTop = Math.Round(bounds.Top);
        _cfg.WindowWidth = Math.Round(bounds.Width);
        _cfg.WindowHeight = Math.Round(bounds.Height);
        _cfg.WindowStateName = WindowState == WindowState.Maximized ? "Maximized" : "Normal";
        _cfg.ExtraArguments = ExtraArgsBox.Text ?? "";
        ConfigService.Save(_cfg);
    }

    // ===== 状态与启动 =====

    private void Refresh()
    {
        var mods = ModScanner.Scan();
        ApplyPendingOverlay(mods);
        _mods.Clear();
        foreach (var m in mods) _mods.Add(m);
        ModList.ItemsSource = _mods;
        _orderDirty = false;
        OrderHint.Text = "";
        EmptyHint.Visibility = mods.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        int enabled = mods.Count(m => m.IsEnabled);
        int missing = mods.Count(m => !m.HasManifest);

        int problems = mods.Count(m => m.HasProblem);
        StatusLine.Text = $"{GameInfo.Version}   ·   已装 {mods.Count} 个 Mod   ·   启用 {enabled} 个" +
                          (missing > 0 ? $"   ·   {missing} 个缺少清单" : "") +
                          (problems > 0 ? $"   ·   {problems} 个缺前置" : "");
        InfoVersion.Text = GameInfo.Version;
        InfoDriver.Text = DriverLabel(_cfg.RenderingDriver);
        InfoMods.Text = $"共 {mods.Count} 个，已启用 {enabled} 个" +
                        (missing > 0 ? $"，{missing} 个缺少清单" : "");
        RefreshStartStatusTiles(mods, problems, missing);
        if (PageGame.Visibility == Visibility.Visible) RefreshGamePage();
        RefreshModDiagnostics();
        RefreshOnlinePatchStatus();
    }

    /// <summary>
    /// 把游戏运行中记下的待生效改动叠加到扫描结果上（只改 UI 显示，不动磁盘）：
    /// 启用/禁用 → 覆盖勾选状态并打「待启用 / 待禁用」标记；删除 → 从列表移除；
    /// 导入 → 更新已有 Mod 时标「待更新」，新 Mod 加一行「待安装」。
    /// </summary>
    private void ApplyPendingOverlay(List<ModItem> mods)
    {
        List<PendingModOp> ops;
        try { ops = PendingModService.Load(); } catch { ops = new List<PendingModOp>(); }

        foreach (var op in ops)
        {
            if (op.Kind == PendingModService.KindEnable || op.Kind == PendingModService.KindDisable)
            {
                var m = mods.FirstOrDefault(x => string.Equals(x.DirName, op.DirName, StringComparison.OrdinalIgnoreCase));
                if (m == null) continue;
                bool want = op.Kind == PendingModService.KindEnable;
                m.IsEnabled = want;
                m.PendingNote = want ? "待启用 · 退出后生效" : "待禁用 · 退出后生效";
            }
            else if (op.Kind == PendingModService.KindDelete)
            {
                mods.RemoveAll(x => string.Equals(x.DirName, op.DirName, StringComparison.OrdinalIgnoreCase));
            }
            else if (op.Kind == PendingModService.KindImport)
            {
                ModItem? staged = null;
                try
                {
                    if (Directory.Exists(op.Source)) staged = ModScanner.Identify(op.Source, op.Enable != false);
                }
                catch (Exception ex) { Log.Write("识别待安装 Mod 失败: " + ex.Message); }
                if (staged == null) continue;   // 压缩包等无法预览的，只在提示条里列出

                var existing = mods.FirstOrDefault(x =>
                    (!string.IsNullOrWhiteSpace(staged.ModId) && string.Equals(x.ModId, staged.ModId, StringComparison.OrdinalIgnoreCase))
                    || string.Equals(x.DisplayName, staged.DisplayName, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    existing.PendingNote = "待更新 · 退出后生效";
                }
                else
                {
                    staged.DirName = "pending__" + Path.GetFileName(op.Source);
                    staged.PendingImportSource = op.Source;
                    staged.IsEnabled = op.Enable != false;
                    staged.PendingNote = "待安装 · 退出后生效";
                    mods.Add(staged);
                }
            }
        }

        UpdatePendingBanner(ops);
    }

    private void UpdatePendingBanner(List<PendingModOp> ops)
    {
        if (PendingBanner == null) return;
        if (ops.Count == 0)
        {
            PendingBanner.Visibility = Visibility.Collapsed;
            PendingBannerText.Text = "";
            return;
        }
        int en = ops.Count(o => o.Kind == PendingModService.KindEnable);
        int dis = ops.Count(o => o.Kind == PendingModService.KindDisable);
        int del = ops.Count(o => o.Kind == PendingModService.KindDelete);
        int imp = ops.Count(o => o.Kind == PendingModService.KindImport);
        var parts = new List<string>();
        if (en > 0) parts.Add($"启用 {en}");
        if (dis > 0) parts.Add($"禁用 {dis}");
        if (del > 0) parts.Add($"删除 {del}");
        if (imp > 0) parts.Add($"安装 {imp}");
        string when = GameRunningNow ? "退出游戏后自动生效" : "将自动应用";
        PendingBannerText.Text = $"有 {ops.Count} 项 Mod 改动待生效（{string.Join("、", parts)}）—— {when}。";
        PendingBanner.Visibility = Visibility.Visible;
    }

    private void BtnClearPending_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var n = PendingModService.Load().Count;
        if (n == 0) return;
        var ok = ConfirmDialog.Show(this, "撤销待生效改动",
            $"确定撤销全部 {n} 项待生效的 Mod 改动吗？\n已暂存的待安装文件也会一并删除，Mod 保持改动前的状态。", "确定撤销");
        if (!ok) return;
        PendingModService.Clear();
        Refresh();
        HintBar.Text = "已撤销全部待生效的 Mod 改动。";
    }

    /// <summary>
    /// 刷新开始页「当前状态」的两列状态块。都是只读检查，不做磁盘写入；
    /// 图标正常=绿、有问题=橙，鼠标悬停可看明细（如缺哪类前置、完整性缺哪个文件）。
    /// </summary>
    private void RefreshStartStatusTiles(List<ModItem> mods, int problemCount, int missingManifest)
    {
        int cyclic = mods.Count(m => m.CyclicDeps.Count > 0);
        int versionLow = mods.Count(m => m.VersionMismatchDeps.Count > 0);
        int issues = problemCount + missingManifest + cyclic + versionLow;
        InfoHealth.Text = issues == 0
            ? "全部正常"
            : $"缺前置 {problemCount} · 缺清单 {missingManifest}"
              + (cyclic > 0 ? $" · 循环 {cyclic}" : "")
              + (versionLow > 0 ? $" · 版本低 {versionLow}" : "");
        InfoHealth.ToolTip = issues == 0
            ? "没有缺前置、缺清单、循环依赖或版本过低"
            : string.Join("\n", new[]
            {
                problemCount > 0 ? $"缺前置 {problemCount} 个" : "",
                missingManifest > 0 ? $"缺少 manifest 清单 {missingManifest} 个" : "",
                cyclic > 0 ? $"循环依赖 {cyclic} 个" : "",
                versionLow > 0 ? $"前置版本过低 {versionLow} 个" : ""
            }.Where(s => s.Length > 0));
        SetStatusIconState(IconHealth, issues == 0);

        // 上次加载诊断：与 Mod 页共用同一份解析结果，口径一致
        var diag = ModLoadLog.Read();
        if (diag.HasReport)
        {
            InfoLoad.Text = $"成功 {diag.Loaded.Count} · 失败 {diag.Failed.Count}" +
                            (diag.Skipped.Count > 0 ? $" · 跳过 {diag.Skipped.Count}" : "");
            InfoLoad.ToolTip = $"上次运行 {diag.LastRun:MM-dd HH:mm}　·　游戏版本 {diag.GameVersion}\n{diag.Summary}";
        }
        else
        {
            InfoLoad.Text = "暂无运行记录";
            InfoLoad.ToolTip = "启动一次游戏后，这里会显示 Mod 的实际加载结果";
        }
        SetStatusIconState(IconLoad, !diag.HasReport || diag.Failed.Count == 0);

        var integrity = CheckGameIntegrity();
        // 整个本体都没装（全新安装包）时，别把「缺 4 个文件」当异常报，那本来就是空的
        bool noGame = !File.Exists(Paths.GameExe);
        InfoIntegrity.Text = noGame ? "未安装本体"
            : integrity.Count == 0 ? "关键文件齐全" : $"发现 {integrity.Count} 处问题";
        InfoIntegrity.ToolTip = noGame
            ? "这个目录里还没有游戏本体：到「游戏本体」页点「导入本体包」，\n或者把启动器放到 SlayTheSpire2.exe 同一个文件夹"
            : integrity.Count == 0
                ? "主程序 / 主资源包 / release_info.json / 引擎数据目录均在"
                : string.Join("\n", integrity);
        SetStatusIconState(IconIntegrity, noGame || integrity.Count == 0);

        try
        {
            int backups = GamePackageService.ListBackups().Count;
            InfoBackups.Text = backups == 0 ? "暂无历史版本" : $"{backups} 个历史版本";
            InfoBackups.ToolTip = "游戏本体页可查看备份列表并一键切换版本";
        }
        catch (Exception ex)
        {
            InfoBackups.Text = "—";
            InfoBackups.ToolTip = ex.Message;
        }

        InfoRunMode.Text = string.Equals(_cfg.LastMode, "vanilla", StringComparison.OrdinalIgnoreCase)
            ? (_cfg.NomodsArgVerified ? "原版（nomods 参数）" : "原版（临时移开 mods）")
            : "加 Mod 运行";
        InfoRunMode.ToolTip = "上次启动游戏时使用的方式；在开始页选择卡片切换。";
    }

    /// <summary>状态块图标：正常绿、有问题橙（与「线路自检」的配色语义一致）。</summary>
    private static void SetStatusIconState(System.Windows.Shapes.Path icon, bool ok)
    {
        icon.Stroke = ok
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x15, 0x80, 0x3D))
            : (Brush)Application.Current.FindResource("Warn");
    }

    /// <summary>刷新 Mod 页的加载诊断（读游戏日志，还原上次运行的真实结果）。</summary>
    private void RefreshModDiagnostics()
    {
        DiagList.Items.Clear();
        var report = ModLoadLog.Read();

        if (!report.HasReport)
        {
            DiagSummary.Text = "还没有可用的运行记录 —— 启动一次游戏后这里会显示每个 Mod 的实际加载结果。";
            DiagPanel.Visibility = Visibility.Visible;
            return;
        }

        var alignment = ModLoadAlignment.Align(report, _mods);
        var when = report.LastRun?.ToString("MM-dd HH:mm") ?? "";
        DiagSummary.Text = $"上次运行 {when}　·　游戏版本 {report.GameVersion}　·　{report.Summary}" +
                           $"　·　{alignment.Summary}";

        foreach (var (mod, reason) in report.Failed)
            DiagList.Items.Add(new DiagRow
            {
                Tag = "失败",
                Content = mod,
                Detail = reason,
                TagBrush = (Brush)FindResource("Warn")
            });

        foreach (var name in report.Loaded)
            DiagList.Items.Add(new DiagRow
            {
                Tag = "成功",
                Content = name,
                TagBrush = (Brush)FindResource("SubText")
            });

        foreach (var name in report.Skipped)
            DiagList.Items.Add(new DiagRow
            {
                Tag = "跳过",
                Content = name,
                Detail = "首次运行需在游戏弹窗里点「加载 Mod」才会生效",
                TagBrush = (Brush)FindResource("SubText")
            });

        // 已启用但日志里找不到加载记录的，单独标出来（按 ModId 与已装清单对齐）
        foreach (var row in alignment.Rows.Where(r => r.State == "未加载"))
            DiagList.Items.Add(new DiagRow
            {
                Tag = "未加载",
                Content = row.ModName,
                Detail = row.Detail,
                TagBrush = (Brush)FindResource("Warn")
            });

        DiagPanel.Visibility = Visibility.Visible;
    }

    private static string DriverLabel(string key) => key switch
    {
        "d3d12" => "D3D12",
        "vulkan" => "Vulkan",
        "opengl3" => "OpenGL3",
        _ => "默认（游戏自动选择）"
    };

    /// <summary>游戏进程是否在运行（启动器启动的或外部直接启动的都算）。</summary>
    private bool GameRunningNow => _launcher?.IsRunning == true || SaveService.GameRunning;

    /// <summary>
    /// _busy 只表示「正在执行耗时操作」（导入本体 / 回滚 / 删除本体 / 存档操作等）。
    /// 游戏运行中不再占用 _busy：Mod 管理（启用/禁用、删除、导入、下载安装、改名、排序、检查更新）照常可用，
    /// 改动先记入待生效队列，退出游戏后自动应用；启动游戏与本体相关操作在游戏运行中仍然禁用。
    /// </summary>
    private void SetBusy(bool busy, string? message = null)
    {
        _busy = busy;
        UpdateUiState(message);
    }

    private void UpdateUiState(string? message = null)
    {
        bool busy = _busy;
        bool running = GameRunningNow;
        bool blockLaunch = busy || running;
        BtnVanilla.IsEnabled = !blockLaunch;
        BtnModded.IsEnabled = !blockLaunch;
        BtnImport.IsEnabled = !busy;
        BtnOpenModsStart.IsEnabled = !busy;
        BtnImportGame.IsEnabled = !blockLaunch;
        BtnVerifyGame.IsEnabled = !blockLaunch;
        BtnDeleteGame.IsEnabled = !blockLaunch && File.Exists(Paths.GameExe);
        if (message != null) HintBar.Text = message;
    }

    /// <summary>游戏退出 / 启动器启动 / 启动游戏前：把待生效队列应用到磁盘，返回提示文字（没有待生效项返回空串）。</summary>
    private static string ApplyPendingModsQuietly()
    {
        try
        {
            if (!PendingModService.HasPending) return "";
            return PendingModService.Apply().Message;
        }
        catch (Exception ex)
        {
            Log.Write("应用待生效 Mod 改动失败: " + ex);
            return "应用待生效 Mod 改动失败：" + ex.Message;
        }
    }

    /// <summary>每 2 秒轮询游戏进程：外部启动 / 退出的游戏也切换按钮状态、自动应用待生效改动。</summary>
    private void OnGameWatcherTick()
    {
        bool running = GameRunningNow;
        if (running == _gameWasRunning) return;
        _gameWasRunning = running;
        UpdateUiState();
        if (!running)
        {
            var applied = ApplyPendingModsQuietly();
            Refresh();
            if (applied.Length > 0) HintBar.Text = applied;
        }
        else
        {
            Refresh();
            HintBar.Text = "游戏运行中：可以继续管理 Mod，改动会在退出游戏后自动生效。";
        }
    }

    private void LaunchGame(bool modded)
    {
        if (_busy) return;
        if (GameRunningNow)
        {
            HintBar.Text = "游戏正在运行，请先退出游戏再启动。";
            return;
        }
        // 启动前把上次没来得及应用的待生效改动落盘
        var applied = ApplyPendingModsQuietly();
        SetBusy(true, "正在启动游戏…");
        var (ok, msg) = _launcher.Launch(modded, _cfg);
        if (!ok)
        {
            SetBusy(false);
            Refresh();
            HintBar.Text = msg;
            MessageBox.Show(msg, "StS2 启动器", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _gameWasRunning = true;
        SetBusy(false, applied.Length > 0 ? applied + " " + msg : msg);
        Refresh();
    }

    private void BtnVanilla_Click(object sender, RoutedEventArgs e) => LaunchGame(false);

    private void BtnModded_Click(object sender, RoutedEventArgs e) => LaunchGame(true);

    private void DriverCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (DriverCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            _cfg.RenderingDriver = tag;
            ConfigService.Save(_cfg);
            InfoDriver.Text = DriverLabel(tag);
            HintBar.Text = tag == "default"
                ? "渲染驱动：默认（不附加任何参数）。"
                : $"渲染驱动：--rendering-driver {tag}（沿用官方启动脚本）。";
        }
    }

    private void ChkNoModsArg_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _cfg.NomodsArgVerified = ChkNoModsArg.IsChecked == true;
        ConfigService.Save(_cfg);
        HintBar.Text = _cfg.NomodsArgVerified
            ? "原版运行：使用已验证的 nomods 参数，零文件改动。"
            : "原版运行：改为临时移开 mods 目录（含启动自愈与一键修复）。";
    }

    private void NexusKeyBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _cfg.NexusApiKey = NexusKeyBox.Password.Trim();
        ConfigService.Save(_cfg);
    }

    /// <summary>
    /// 登录态来自登录窗里严格判定成功后写入的标记。隐藏浏览器一开 Nexus 就撞
    /// Cloudflare 验证页，没法在启动时在线复核，所以这里如实说明是本机记录。
    /// </summary>
    private void UpdateNexusLoginStatus()
        => NexusLoginStatus.Text = NexusBrowserService.IsLoggedIn()
            ? "已登录（本机记录；如在网页退出了请点「清除登录状态」）" : "未登录";

    private void BtnNexusLogout_Click(object sender, RoutedEventArgs e)
    {
        NexusBrowserService.MarkLoggedOut();
        UpdateNexusLoginStatus();
        HintBar.Text = "已清除本机的 Nexus 登录状态。";
    }

    private async void BtnNexusLogin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            BtnNexusLogin.IsEnabled = false;
            NexusLoginStatus.Text = "正在打开浏览器…";
            await NexusBrowserService.ShowLoginWindow(this);
            UpdateNexusLoginStatus();   // 登录窗已按严格判定写入/清除标记
            HintBar.Text = NexusBrowserService.IsLoggedIn()
                ? "Nexus 登录态已保存，下载 Mod 时会自动获取凭证。"
                : "未检测到登录成功，请重试或在网页端确认已登录。";
        }
        catch (Exception ex)
        {
            NexusLoginStatus.Text = "登录窗口打开失败";
            Log.Write("Nexus 登录失败: " + ex.Message);
            MessageBox.Show(this, "无法打开内嵌浏览器：" + ex.Message
                + "\n\n若系统缺少 WebView2 运行时，请安装 Microsoft Edge WebView2 Runtime。",
                "登录失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { BtnNexusLogin.IsEnabled = true; }
    }

    private void ChkDownloadEnableByDefault_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _cfg.DownloadEnableByDefault = ChkDownloadEnableByDefault.IsChecked == true;
        ConfigService.Save(_cfg);
        HintBar.Text = _cfg.DownloadEnableByDefault
            ? "下载 Mod 后默认启用（装到 mods，游戏会加载）。"
            : "下载 Mod 后默认不启用（装到 mods_disabled，需手动勾选）。";
    }

    private void ChkWarnMissingPrereq_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _cfg.WarnMissingPrereq = ChkWarnMissingPrereq.IsChecked == true;
        ConfigService.Save(_cfg);
        HintBar.Text = _cfg.WarnMissingPrereq
            ? "已开启前置提示：勾选 Mod 时若缺前置会弹窗，可一键启用。"
            : "已关闭前置提示：勾选 Mod 不再弹窗。";
    }

    // ===== Mod =====

    /// <summary>检查更新进行中：避免连点同一行重复发请求。</summary>
    private bool _checkingUpdate;

    /// <summary>列表底部的轻提示计时器（已是最新 / 已更新这类结果）。</summary>
    private DispatcherTimer? _toastTimer;

    /// <summary>
    /// 行内「更新」按钮：先查尖塔补给站，没有再查 Nexus。
    /// 已是最新 → 列表底部浮一条提示；有新版本 → 弹窗，可在弹窗里直接下载安装。
    /// </summary>
    private void ModUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ModItem item)
            _ = CheckModUpdateAsync(item);
    }

    /// <summary>检查单个 Mod 的更新（行内按钮与右键菜单共用）。</summary>
    private async Task CheckModUpdateAsync(ModItem item)
    {
        if (_busy)
        {
            ShowModToast("正在执行其它操作，请稍候。", 3200);
            return;
        }
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        ShowModToast($"正在检查「{item.NameText}」的更新…", 0);

        UpdateCheckResult result;
        try
        {
            string stored = _cfg.ModSiteVersions != null &&
                            _cfg.ModSiteVersions.TryGetValue(item.DirName, out var v) ? v : "";
            result = await UpdateCheckService.CheckAsync(item, _cfg.NexusApiKey, stored);
        }
        catch (Exception ex)
        {
            result = new UpdateCheckResult { Ok = false, Message = "检查失败：" + ex.Message };
        }
        finally { _checkingUpdate = false; }

        if (!result.Ok)
        {
            ShowModToast(result.Message, 4000);
            return;
        }
        if (!result.Found)
        {
            ShowModToast(result.Message, 5000);
            return;
        }
        if (!result.HasUpdate && !result.Undetermined)
        {
            ShowModToast($"「{item.NameText}」已是最新（{result.LocalVersionText}）。", 2800);
            return;
        }

        // 有新版本（或站点信息不足以下结论）：弹窗，可直接下载
        HideModToast();
        var installed = UpdateDialog.Show(this, result,
            progress => InstallUpdateAsync(result.Card!, result.ContentVersion, progress));
        if (installed)
            ShowModToast(GameRunningNow
                ? $"「{item.NameText}」的更新已加入待生效，退出游戏后自动安装。"
                : $"「{item.NameText}」已更新完成。", 3200);
    }

    /// <summary>
    /// 更新弹窗里点「直接下载」走这里：下载 → 复用导入流程安装 → 保持原勾选状态 →
    /// 记下站点内容版本 → 刷新列表。返回 null 表示成功，否则是失败原因。
    /// </summary>
    private async Task<string?> InstallUpdateAsync(
        ModCardItem card, string contentVersion, IProgress<string> progress)
    {
        var dl = await ModDownloadService.DownloadAsync(
            card, _cfg.NexusApiKey, progress);
        if (dl.NeedBrowser)
            return dl.Message + "。这条线路不能在启动器里直接下载，需要到原站手动下载。";
        if (!dl.Ok || string.IsNullOrWhiteSpace(dl.FilePath))
            return string.IsNullOrWhiteSpace(dl.Message) ? "下载失败。" : dl.Message;

        // 游戏运行中：不动 mods 目录（文件被占用），把下载好的包暂存下来，退出游戏后自动安装
        if (GameRunningNow)
        {
            progress.Report("游戏运行中：正在记下更新，退出游戏后自动安装…");
            var staged = PendingModService.StageImport(dl.FilePath);
            PendingModService.EnqueueImport(staged, card.Name, enable: null,
                siteVersion: contentVersion, coverUrl: card.ImageUrl);
            Refresh();
            return null;
        }

        progress.Report("正在安装到 mods 目录…");
        var before = ModScanner.Scan()
            .GroupBy(m => m.DirName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().IsEnabled, StringComparer.OrdinalIgnoreCase);

        var results = ImportService.Import(new[] { dl.FilePath });
        var ok = results.FirstOrDefault(r => r.Ok);
        if (ok.Name == null)
            return "安装失败：" + (results.FirstOrDefault().Message ?? "未知原因");

        CacheCoverAndApply(ok.Name, card.ImageUrl);

        var now = ModScanner.Scan().FirstOrDefault(m => m.DirName == ok.Name);
        bool isUpdate = before.TryGetValue(ok.Name, out bool wasEnabled);
        bool wantEnable = ImportService.ResolveDownloadedEnableState(
            isUpdate, wasEnabled, _cfg.DownloadEnableByDefault);
        if (now != null && now.IsEnabled != wantEnable)
            ModToggle.SetEnabled(now, wantEnable);

        // 记下站点内容版本：下次检查更新就能精确判断「内容有没有变」
        if (!string.IsNullOrWhiteSpace(contentVersion))
        {
            _cfg.ModSiteVersions ??= new Dictionary<string, string>();
            _cfg.ModSiteVersions[ok.Name] = contentVersion;
            ConfigService.Save(_cfg);
        }

        Refresh();
        return null;
    }

    /// <summary>
    /// 头图下载裁切是异步的：装完立刻 Refresh 时缓存文件通常还没落地，
    /// 以前只能等下一次整体刷新（切页 / 重启）才换图，看起来就是「头图更新很慢」。
    /// 这里在落地后回到 UI 线程，把那一行的图标就地换掉。
    /// </summary>
    private void CacheCoverAndApply(string dirName, string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        _ = ModIconService.SaveCoverFromUrlAsync(dirName, url).ContinueWith(t =>
        {
            if (t.Status != TaskStatus.RanToCompletion || t.Result == null) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var item = _mods.FirstOrDefault(m =>
                    string.Equals(m.DirName, dirName, StringComparison.OrdinalIgnoreCase));
                if (item == null) return;      // 目录被改名或删掉了，交给下次整体刷新
                ModIconService.Attach(item);   // 重新按「Mod 自带图 → 缓存头图」解析
            }));
        });
    }

    /// <summary>列表底部浮一条提示；autoHideMs 传 0 表示常驻（下一次调用或 HideModToast 才消失）。</summary>
    private void ShowModToast(string text, int autoHideMs = 2600)
    {
        if (ModToast == null) return;
        _toastTimer?.Stop();
        ModToastText.Text = text;
        ModToast.Visibility = Visibility.Visible;
        ModToast.BeginAnimation(OpacityProperty, new DoubleAnimation(ModToast.Opacity, 1,
            TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });

        if (autoHideMs <= 0) return;
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(autoHideMs) };
        _toastTimer.Tick += (_, _) => { _toastTimer?.Stop(); HideModToast(); };
        _toastTimer.Start();
    }

    private void HideModToast()
    {
        _toastTimer?.Stop();
        if (ModToast == null || ModToast.Visibility != Visibility.Visible) return;
        var fade = new DoubleAnimation(ModToast.Opacity, 0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        fade.Completed += (_, _) =>
        {
            if (ModToast.Opacity < 0.05) ModToast.Visibility = Visibility.Collapsed;
        };
        ModToast.BeginAnimation(OpacityProperty, fade);
    }

    private void ModCheck_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox cb || cb.DataContext is not ModItem item) return;
        if (_busy)
        {
            cb.IsChecked = item.IsEnabled;
            HintBar.Text = "正在执行其它操作，请稍候。";
            return;
        }
        ToggleModEnabled(item, cb.IsChecked == true);
    }

    /// <summary>启用 / 禁用指定 Mod（勾选框与右键菜单共用）。</summary>
    private void ToggleModEnabled(ModItem item, bool want)
    {
        // 待安装（游戏运行中暂存的导入）：只改「装好后是否启用」
        if (!string.IsNullOrEmpty(item.PendingImportSource))
        {
            PendingModService.SetImportEnable(item.PendingImportSource, want);
            Refresh();
            HintBar.Text = $"已记下：「{item.NameText}」安装后{(want ? "启用" : "不启用")}，退出游戏后生效。";
            return;
        }

        // 游戏运行中：不动磁盘（文件被游戏占用），先记下，退出游戏后自动应用
        if (GameRunningNow)
        {
            PendingModService.EnqueueEnable(item.DirName, want, item.NameText);
            Refresh();
            HintBar.Text = $"游戏运行中：已记下「{item.NameText}」{(want ? "启用" : "禁用")}，退出游戏后自动生效。";
            return;
        }

        // 勾选（启用）时，若开关打开，检查前置是否已启用 / 已安装
        List<UnmetPrerequisite>? unmet = null;
        if (want && _cfg.WarnMissingPrereq)
            unmet = ModPrerequisiteService.FindUnmet(item, _mods);

        var (ok, message) = ModToggle.SetEnabled(item, want);
        Refresh();
        HintBar.Text = message;
        if (!ok)
        {
            MessageBox.Show(message, "StS2 启动器", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (unmet == null || unmet.Count == 0) return;

        var choice = MissingPrereqDialog.Show(this, item.NameText, unmet);
        if (choice == MissingPrereqChoice.NeverWarn)
        {
            _cfg.WarnMissingPrereq = false;
            ConfigService.Save(_cfg);
            if (ChkWarnMissingPrereq != null) ChkWarnMissingPrereq.IsChecked = false;
            HintBar.Text = message + "（已关闭前置提示，可在设置里重新开启）";
        }
        else if (choice == MissingPrereqChoice.Enable)
        {
            int enabled = 0, failed = 0;
            foreach (var u in unmet.Where(u => u.CanEnable && u.Installed != null))
            {
                var (pok, _) = ModToggle.SetEnabled(u.Installed!, true);
                if (pok) enabled++; else failed++;
            }
            Refresh();
            HintBar.Text = $"已为「{item.NameText}」勾选 {enabled} 个前置" +
                           (failed > 0 ? $"，{failed} 个失败（见日志）" : "") +
                           (unmet.Any(u => u.Installed == null) ? "；未安装的前置请自行下载。" : "。");
        }
    }

    private void ModDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ModItem item) DeleteMod(item);
    }

    /// <summary>删除指定 Mod（行内按钮与右键菜单共用）。</summary>
    private void DeleteMod(ModItem item)
    {
        if (_busy)
        {
            HintBar.Text = "正在执行其它操作，请稍候。";
            return;
        }

        // 待安装（游戏运行中暂存的导入）：删除 = 取消这次待安装
        if (!string.IsNullOrEmpty(item.PendingImportSource))
        {
            var okc = ConfirmDialog.Show(this, "取消待安装",
                $"确定取消「{item.NameText}」的待安装吗？", "确定取消");
            if (!okc) return;
            PendingModService.RemoveImport(item.PendingImportSource);
            Refresh();
            HintBar.Text = $"已取消「{item.NameText}」的待安装。";
            return;
        }

        bool running = GameRunningNow;
        var ok2 = ConfirmDialog.Show(this, "删除 Mod",
            $"确定要从磁盘彻底删除 Mod「{item.NameText}」吗？\n此操作不可恢复。" +
            (running ? "\n\n游戏正在运行：确认后先记下，退出游戏后自动删除。" : ""), "确定删除");
        if (!ok2) return;

        if (running)
        {
            PendingModService.EnqueueDelete(item.DirName, item.NameText);
            Refresh();
            HintBar.Text = $"游戏运行中：已记下删除「{item.NameText}」，退出游戏后自动删除。";
            return;
        }

        var (ok, message) = ModToggle.Delete(item);
        // 删掉后顺手清掉它的自定义名字，免得配置里越积越多
        if (ok)
        {
            var cfg = ConfigService.Load();
            if (cfg.ModAliases != null && cfg.ModAliases.Remove(item.DirName)) ConfigService.Save(cfg);
        }
        Refresh();
        HintBar.Text = message;
        if (!ok)
            MessageBox.Show(message, "StS2 启动器", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // ===== 重命名：只改启动器里显示的名字，不碰目录名/清单/游戏文件 =====

    private void ModRename_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ModItem item) RenameMod(item);
    }

    /// <summary>双击名字也能改名（比找铅笔按钮快）。</summary>
    private void ModName_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        if (sender is FrameworkElement fe && fe.DataContext is ModItem item)
        {
            RenameMod(item);
            e.Handled = true;
        }
    }

    private void RenameMod(ModItem item)
    {
        var outcome = RenameDialog.Show(this, item.DisplayName, item.NameText, out var newName);
        if (outcome == RenameOutcome.Cancel) return;
        ApplyModAlias(item, outcome == RenameOutcome.Reset ? "" : newName);
    }

    /// <summary>
    /// 把改名结果写进 launcher_config.json 的 ModAliases，并就地刷新这一行。
    /// 空名字、或名字与自动识别的结果一样时不留别名，保持配置干净。
    /// 键用目录名：Mod 在 mods / mods_disabled 之间来回切换时目录名不变，改名不会丢。
    /// </summary>
    private void ApplyModAlias(ModItem item, string alias)
    {
        var name = (alias ?? "").Trim();
        var auto = ModNameText.Short(item.DisplayName);
        var isDefault = name.Length == 0 || name == auto || name == item.DisplayName.Trim();

        var cfg = ConfigService.Load();
        cfg.ModAliases ??= new Dictionary<string, string>();
        if (isDefault) cfg.ModAliases.Remove(item.DirName);
        else cfg.ModAliases[item.DirName] = name;
        ConfigService.Save(cfg);

        item.CustomName = isDefault ? "" : name;   // 触发 NameText/NameToolTip 通知，列表立即刷新
        HintBar.Text = isDefault
            ? $"已恢复「{item.NameText}」的默认名称。"
            : $"已把「{item.DisplayName}」改名为「{item.NameText}」。";
        Log.Write($"Mod 改名: {item.DirName} -> {(isDefault ? "(恢复默认)" : name)}");
    }

    // ===== Mod 顺序：拖拽 / 上下移 → 纯本地预览 → 点保存才写配置 =====

    private void ModMoveUp_Click(object sender, RoutedEventArgs e) => MoveMod(sender, -1);

    private void ModMoveDown_Click(object sender, RoutedEventArgs e) => MoveMod(sender, 1);

    private void MoveMod(object sender, int delta)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ModItem item)
            MoveModItem(item, delta);
    }

    private void MoveModItem(ModItem item, int delta)
    {
        int from = _mods.IndexOf(item);
        if (from < 0) return;
        if (ModScanner.Move(_mods, from, from + delta)) MarkOrderDirty();
    }

    private void MarkOrderDirty()
    {
        _orderDirty = true;
        OrderHint.Text = "顺序已调整，保存后依赖包会自动前置";
    }

    private void BtnSaveModOrder_Click(object sender, RoutedEventArgs e)
    {
        _cfg.ModOrder = _mods.Select(m => m.DirName).ToList();
        ConfigService.Save(_cfg);
        // 重新扫描会按依赖关系校正：被拖到后面的前置库会自动回到依赖它的 Mod 前面。
        // 立刻刷新，避免「保存了却没变」或过一会儿又自己跳回去的错觉。
        Refresh();
        int deps = _mods.Count(m => m.IsDependency);
        HintBar.Text = $"已保存 {_mods.Count} 个 Mod 的同级顺序；" +
                       (deps > 0 ? $"{deps} 个依赖包已自动前置。" : "") +
                       "列表按推算的游戏加载顺序展示，不改动游戏文件与存档。";
    }

    private void BtnRevertModOrder_Click(object sender, RoutedEventArgs e)
    {
        if (!_orderDirty)
        {
            HintBar.Text = "当前没有未保存的顺序调整。";
            return;
        }
        Refresh();
        HintBar.Text = "已放弃未保存的顺序调整。";
    }

    private void ModRow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragPending = false;
        _dragItem = null;
        // 勾选框、箭头、删除按钮上的按下不作为拖拽起点
        if (e.OriginalSource is DependencyObject d
            && (FindAncestor<Button>(d) != null || FindAncestor<CheckBox>(d) != null)) return;
        if (sender is not FrameworkElement fe || fe.DataContext is not ModItem item) return;
        _dragStart = e.GetPosition(null);
        _dragItem = item;
        _dragPending = true;
    }

    private void ModRow_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragPending || _dragItem == null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(null);
        if (Math.Abs(p.X - _dragStart.X) < 5 && Math.Abs(p.Y - _dragStart.Y) < 5) return;
        _dragPending = false;
        try { DragDrop.DoDragDrop((DependencyObject)sender, _dragItem, DragDropEffects.Move); }
        catch (Exception ex) { Log.Write("拖拽 Mod 失败: " + ex.Message); }
    }

    private void ModRow_DragEnter(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(ModItem))) return;
        SetRowDragHighlight(sender as Border, true);
    }

    private void ModRow_DragLeave(object sender, DragEventArgs e)
    {
        SetRowDragHighlight(sender as Border, false);
    }

    /// <summary>拖动经过某行时给一个轻微的高亮反馈（阴影+描边），不改 RenderTransform，
    /// 避免和 AnimatedStackPanel 的位移动画冲突。</summary>
    private static void SetRowDragHighlight(Border? row, bool on)
    {
        if (row == null) return;
        if (on)
        {
            row.BorderBrush = ThemePalette.AccentBrush;
            row.BorderThickness = new Thickness(1.5);
            row.Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black, BlurRadius = 8, ShadowDepth = 1, Opacity = 0.18
            };
        }
        else
        {
            row.ClearValue(Border.BorderBrushProperty);
            row.ClearValue(Border.BorderThicknessProperty);
            row.Effect = null;
        }
    }

    private void ModRow_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(ModItem))
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void ModRow_Drop(object sender, DragEventArgs e)
    {
        SetRowDragHighlight(sender as Border, false);
        if (e.Data.GetData(typeof(ModItem)) is not ModItem source) return;
        if (sender is not FrameworkElement fe || fe.DataContext is not ModItem target) return;
        int from = _mods.IndexOf(source), to = _mods.IndexOf(target);
        if (from < 0 || to < 0 || from == to) return;
        if (ModScanner.Move(_mods, from, to)) MarkOrderDirty();
        e.Handled = true;
    }

    // ===== Mod 下载页 =====

    private void UpdateSourceButtons()
    {
        // 下拉框按线路的枚举值选中对应项（Tag 存的就是枚举整数）
        for (int i = 0; i < SourceCombo.Items.Count; i++)
        {
            if (SourceCombo.Items[i] is ComboBoxItem item
                && int.TryParse(item.Tag as string, out int idx) && idx == (int)_currentSource)
            {
                SourceCombo.SelectedIndex = i;
                return;
            }
        }
    }

    private void SourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (SourceCombo.SelectedItem is not ComboBoxItem item
            || !int.TryParse(item.Tag as string, out int idx)) return;
        var src = (ModSource)idx;
        if (src == _currentSource) return;
        _currentSource = src;
        _downloadPage = 1;
        _downloadKeyword = "";
        DownloadSearchBox.Text = "";

        // Nexus 线路必须先有 API Key：没填时直接弹窗引导填写，填完自动加载列表
        if (src == ModSource.Nexus && string.IsNullOrWhiteSpace(_cfg.NexusApiKey))
        {
            DownloadHint.Visibility = Visibility.Visible;
            DownloadHint.Text = "Nexus 线路需要先填写 API Key 才能浏览。";
            _ = GuideNexusKeyAsync();
            return;
        }
        _ = LoadDownloadsAsync();
    }

    /// <summary>选择 Nexus 线路但没填 API Key：弹窗引导填写，保存后立即刷新线路并加载列表。</summary>
    private async Task GuideNexusKeyAsync()
    {
        if (_nexusGuideOpen) return;
        _nexusGuideOpen = true;
        try
        {
            var key = NexusKeyDialog.Show(this, _cfg.NexusApiKey);
            if (!string.IsNullOrWhiteSpace(key))
            {
                _cfg.NexusApiKey = key.Trim();
                ConfigService.Save(_cfg);
                NexusKeyBox.Password = _cfg.NexusApiKey;
                HintBar.Text = "已保存 Nexus API Key，正在加载 Nexus 线路…";
                _ = RefreshLineHealthAsync(force: true);
                await LoadDownloadsAsync();
            }
            else
            {
                DownloadHint.Visibility = Visibility.Visible;
                DownloadHint.Text = "Nexus 线路需要填写 API Key 才能浏览；可重新选择 Nexus 线路填写，或到「设置 → 通用」里填写。";
                HintBar.Text = "未填写 Nexus API Key，Nexus 线路暂不可用。";
            }
        }
        finally { _nexusGuideOpen = false; }
    }

    private void BtnDownloadSearch_Click(object sender, RoutedEventArgs e)
    {
        _downloadKeyword = DownloadSearchBox.Text.Trim();
        _downloadPage = 1;
        _ = LoadDownloadsAsync();
    }

    private void DownloadSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) BtnDownloadSearch_Click(sender, e);
    }

    // ---------- 线路自检 ----------
    /// <summary>状态条初始化：四条线路各一项，进下载页时自动检测。</summary>
    private void InitLineHealth()
    {
        if (_lineHealth.Count > 0) return;
        foreach (var src in new[] { ModSource.ThreeDM, ModSource.Nexus, ModSource.Apricity, ModSource.WanJia })
            _lineHealth.Add(new LineHealthItem
            {
                Source = src,
                Name = ModDownloadService.SourceName(src),
                Tooltip = "点一下切换到这条线路；点「重新检测」可刷新状态。"
            });
        LineHealthList.ItemsSource = _lineHealth;
    }

    private void BtnLineCheck_Click(object sender, RoutedEventArgs e) => _ = RefreshLineHealthAsync(force: true);

    /// <summary>点状态条上的某条线路 = 切到那条线路。</summary>
    private void LineHealth_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not LineHealthItem h) return;
        if (h.Source == ModSource.Nexus && string.IsNullOrWhiteSpace(_cfg.NexusApiKey)
            && SourceCombo.SelectedIndex == (int)h.Source)
        {
            // 已经选中 Nexus 但没填 Key：再点一次状态条也能重新弹出填写引导
            DownloadHint.Visibility = Visibility.Visible;
            DownloadHint.Text = "Nexus 线路需要先填写 API Key 才能浏览。";
            _ = GuideNexusKeyAsync();
            return;
        }
        SourceCombo.SelectedIndex = (int)h.Source;
    }

    /// <summary>
    /// 后台检测四条线路。force=false 时若 5 分钟内刚检测过就直接复用，避免每次进页面都发请求。
    /// 检测结果逐项回填（尖塔补给站要多等一次下载探测，先显示「检测中」）。
    /// </summary>
    private async Task RefreshLineHealthAsync(bool force = false)
    {
        if (_lineHealthRunning) return;
        if (!force && DateTime.Now - _lineHealthAt < LineHealthTtl) return;

        _lineHealthRunning = true;
        BtnLineCheck.IsEnabled = false;
        try
        {
            foreach (var h in _lineHealth) h.State = LineHealthState.Checking;

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var tasks = _lineHealth.Select(async h =>
            {
                var r = await ModDownloadService.CheckLineAsync(h.Source, _cfg.NexusApiKey, cts.Token, force);
                // 回到 UI 线程再改绑定属性
                await Dispatcher.InvokeAsync(() =>
                {
                    h.State = r.State;
                    h.Tooltip = r.Tooltip + "\n点一下切换到这条线路。";
                });
            }).ToArray();
            await Task.WhenAll(tasks);
            _lineHealthAt = DateTime.Now;
        }
        catch (Exception ex) { Log.Write($"线路自检异常: {ex.Message}"); }
        finally
        {
            _lineHealthRunning = false;
            BtnLineCheck.IsEnabled = true;
        }
    }

    private void BtnDownloadPrev_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadPage <= 1) return;
        _downloadPage--;
        _ = LoadDownloadsAsync();
    }

    private void BtnDownloadNext_Click(object sender, RoutedEventArgs e)
    {
        if (!_downloadHasMore) return;
        _downloadPage++;
        _ = LoadDownloadsAsync();
    }

    private async Task LoadDownloadsAsync()
    {
        if (_downloadLoading) return;
        if (_currentSource == ModSource.Nexus && string.IsNullOrWhiteSpace(_cfg.NexusApiKey))
        {
            DownloadHint.Visibility = Visibility.Visible;
            DownloadHint.Text = "Nexus 线路需要先填写 API Key 才能浏览。";
            if (!_nexusGuideOpen) _ = GuideNexusKeyAsync();
            return;
        }
        _downloadLoading = true;
        DownloadLoading.Visibility = Visibility.Visible;
        DownloadHint.Visibility = Visibility.Collapsed;
        BtnDownloadPrev.IsEnabled = BtnDownloadNext.IsEnabled = false;
        try
        {
            var result = await ModDownloadService.FetchAsync(
                _currentSource, _downloadPage, _downloadKeyword, _cfg.NexusApiKey);
            _downloadCards.Clear();
            if (result.Ok)
            {
                var hidden = new HashSet<string>(_cfg.HiddenDownloadMods ?? new List<string>());
                var visible = result.Cards.Where(c => !hidden.Contains(HiddenCardKey(c))).ToList();
                MarkInstalledCards(visible);
                foreach (var c in visible) _downloadCards.Add(c);
                _downloadHasMore = result.HasMore;
                DownloadHint.Visibility = _downloadCards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (_downloadCards.Count == 0)
                    DownloadHint.Text = result.Cards.Count > 0
                        ? "本页 Mod 已全部被「不再展示」隐藏，可点左下角「恢复已隐藏」重新显示。"
                        : "没有找到匹配的 Mod，换个关键词或线路试试。";
            }
            else
            {
                _downloadHasMore = false;
                DownloadHint.Visibility = Visibility.Visible;
                DownloadHint.Text = result.Message;
            }
            UpdateHiddenModsButton();
            DownloadPageInfo.Text = $"{ModDownloadService.SourceName(_currentSource)}" +
                (_downloadKeyword.Length > 0 ? $" · 搜索「{_downloadKeyword}」" : "") +
                $" · 第 {_downloadPage} 页" + (_downloadHasMore ? " · 还有更多" : "");
            BtnDownloadPrev.IsEnabled = _downloadPage > 1;
            BtnDownloadNext.IsEnabled = _downloadHasMore;
            DownloadScroll.ScrollToTop();
        }
        finally
        {
            _downloadLoading = false;
            DownloadLoading.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>头图异步加载：失败时隐藏 Image、露出下面的首字母占位。</summary>
    private async void ModCardImage_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Image img) return;
        if (img.DataContext is not string url || string.IsNullOrWhiteSpace(url))
        {
            img.Visibility = Visibility.Collapsed; // 无图：露出下面的首字母占位
            return;
        }

        // 卡片容器会被复用：先清掉上一张，避免串图
        img.Source = null;
        img.Visibility = Visibility.Visible;
        try
        {
            var bmp = await RemoteImageCache.GetAsync(url, 336);
            // 加载期间卡片可能已经被复用成别的 Mod 了
            if (bmp == null || !ReferenceEquals(img.DataContext, url))
            {
                if (bmp == null) img.Visibility = Visibility.Collapsed;
                return;
            }
            img.Source = bmp;
        }
        catch { img.Visibility = Visibility.Collapsed; }
    }

    // ===== 下载页：Mod 详情 =====

    private ModCardItem? _currentDetailCard;
    private ModDetail? _currentDetail;

    /// <summary>点击卡片：在启动器内显示详情（异步抓取详情接口）。</summary>
    private void ModCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ModCardItem card)
            ShowModDetail(card);
    }

    /// <summary>打开指定 Mod 的详情面板（卡片左键点击与右键菜单共用）。</summary>
    private void ShowModDetail(ModCardItem card)
    {
        _currentDetailCard = card;
        _currentDetail = null;

        // 先用卡片信息填充，立即显示详情面板
        DetailSourceTag.Text = ModDownloadService.SourceName(card.Source);
        DetailName.Text = card.Name;
        DetailAuthor.Text = string.IsNullOrEmpty(card.Author) ? "" : "作者：" + card.Author;
        DetailVersion.Text = "";
        DetailDownloads.Text = $"下载 {card.DownloadsText}";
        DetailUpdated.Text = "";
        DetailType.Text = "";
        DetailDescription.Text = card.Summary;
        DetailDownloadStatus.Text = "";
        DetailDownloadStatus.Foreground = (System.Windows.Media.Brush)FindResource("SubText");
        BtnDownloadMod.IsEnabled = true;
        SetDetailPills();
        DetailGallery.Children.Clear();
        SetDetailImage(card.ImageUrl);
        BtnOpenOriginal.IsEnabled = !string.IsNullOrWhiteSpace(card.DetailUrl);
        ModDetailPanel.Visibility = Visibility.Visible;

        _ = LoadDetailAsync(card);
    }

    private async Task LoadDetailAsync(ModCardItem card)
    {
        var detail = await ModDownloadService.FetchDetailAsync(card, _cfg.NexusApiKey);
        // 用户可能已返回列表或点了别的卡片
        if (!ReferenceEquals(_currentDetailCard, card) || ModDetailPanel.Visibility != Visibility.Visible) return;
        _currentDetail = detail;
        DetailSourceTag.Text = ModDownloadService.SourceName(detail.Source);
        DetailName.Text = detail.Name;
        DetailAuthor.Text = string.IsNullOrEmpty(detail.Author) ? "" : "作者：" + detail.Author;
        DetailVersion.Text = string.IsNullOrEmpty(detail.Version) ? "" : "版本 " + detail.Version;
        DetailDownloads.Text = $"下载 {detail.DownloadsText}";
        DetailUpdated.Text = string.IsNullOrEmpty(detail.UpdatedText) ? "" : "更新 " + detail.UpdatedText;
        DetailType.Text = string.IsNullOrEmpty(detail.Type) ? "" : detail.Type;
        DetailDescription.Text = string.IsNullOrEmpty(detail.Description)
            ? "原站暂无详细说明。" : detail.Description;
        SetDetailPills();
        if (!string.IsNullOrEmpty(detail.ImageUrl) && detail.ImageUrl != card.ImageUrl)
            SetDetailImage(detail.ImageUrl);
        BtnOpenOriginal.IsEnabled = !string.IsNullOrWhiteSpace(detail.DetailUrl);

        // 更多截图（最多 6 张，避免过长）
        DetailGallery.Children.Clear();
        foreach (var url in detail.Gallery.Take(6))
        {
            var img = new System.Windows.Controls.Image
            {
                Height = 180, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 8, 8),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            // 先占位再加图：加载失败或期间切走了就把它去掉，不留空框
            DetailGallery.Children.Add(img);
            _ = FillGalleryImageAsync(img, url, card);
        }
    }

    /// <summary>空值的元信息标签直接隐藏，避免出现一排空胶囊。</summary>
    private void SetDetailPills()
    {
        PillAuthor.Visibility = string.IsNullOrWhiteSpace(DetailAuthor.Text) ? Visibility.Collapsed : Visibility.Visible;
        PillVersion.Visibility = string.IsNullOrWhiteSpace(DetailVersion.Text) ? Visibility.Collapsed : Visibility.Visible;
        PillDownloads.Visibility = string.IsNullOrWhiteSpace(DetailDownloads.Text) ? Visibility.Collapsed : Visibility.Visible;
        PillUpdated.Visibility = string.IsNullOrWhiteSpace(DetailUpdated.Text) ? Visibility.Collapsed : Visibility.Visible;
        PillType.Visibility = string.IsNullOrWhiteSpace(DetailType.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>详情头图代次：换卡片时自增，用来丢弃过期的异步加载结果。</summary>
    private int _detailImageSeq;

    /// <summary>设置详情头图：加载失败时露出占位。同时给背景模式的整页背景图赋值。</summary>
    private async void SetDetailImage(string? url)
    {
        int seq = ++_detailImageSeq;
        DetailHero.Source = null;
        DetailHeroBgImage.Source = null;
        DetailHero.Visibility = string.IsNullOrWhiteSpace(url) ? Visibility.Collapsed : Visibility.Visible;
        DetailHeroPlaceholder.Visibility = string.IsNullOrWhiteSpace(url) ? Visibility.Visible : Visibility.Collapsed;
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            var bmp = await RemoteImageCache.GetAsync(url!, 900);
            if (seq != _detailImageSeq) return;      // 期间换了别的 Mod，丢弃
            if (bmp == null)
            {
                DetailHero.Visibility = Visibility.Collapsed;
                DetailHeroPlaceholder.Visibility = Visibility.Visible;
                return;
            }
            DetailHero.Source = bmp;
            DetailHeroBgImage.Source = bmp;          // 同一张图，背景模式铺满整页
            DetailHero.Visibility = Visibility.Visible;
            DetailHeroPlaceholder.Visibility = Visibility.Collapsed;
        }
        catch
        {
            if (seq != _detailImageSeq) return;
            DetailHero.Visibility = Visibility.Collapsed;
            DetailHeroPlaceholder.Visibility = Visibility.Visible;
        }
    }

    /// <summary>详情页截图：异步加载，失败或期间切走就撤掉那张占位。</summary>
    private async Task FillGalleryImageAsync(System.Windows.Controls.Image img, string url, ModCardItem card)
    {
        try
        {
            var bmp = await RemoteImageCache.GetAsync(url, 640);
            if (!ReferenceEquals(_currentDetailCard, card) || bmp == null)
            {
                DetailGallery.Children.Remove(img);
                return;
            }
            img.Source = bmp;
        }
        catch
        {
            DetailGallery.Children.Remove(img);
        }
    }

    /// <summary>应用头图显示方式：正常=顶部横幅完整显示；背景=整页铺图做背景。</summary>
    private void ApplyDetailHeroMode()
    {
        bool bg = _cfg.DetailHeroMode == "background";
        DetailHeroBackground.Visibility = bg ? Visibility.Visible : Visibility.Collapsed;
        DetailHeroBanner.Visibility = bg ? Visibility.Collapsed : Visibility.Visible;
        // 背景模式：标题与「简介」小标题直接叠在暗遮罩上，需改白字；卡片内文字保持原样（卡片是浅底）
        var titleBrush = bg ? System.Windows.Media.Brushes.White
                            : (System.Windows.Media.Brush)FindResource("Text");
        DetailName.Foreground = titleBrush;
        DetailDescHeading.Foreground = titleBrush;
    }

    private void DetailHeroModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (DetailHeroModeCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            _cfg.DetailHeroMode = tag;
            ConfigService.Save(_cfg);
            ApplyDetailHeroMode();
        }
    }

    private void BtnDetailBack_Click(object sender, RoutedEventArgs e)
    {
        _currentDetailCard = null;
        _currentDetail = null;
        ModDetailPanel.Visibility = Visibility.Collapsed;
    }

    private void BtnOpenOriginal_Click(object sender, RoutedEventArgs e)
    {
        var url = _currentDetail?.DetailUrl ?? _currentDetailCard?.DetailUrl;
        if (string.IsNullOrWhiteSpace(url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write("打开 Mod 原站失败: " + ex.Message); }
    }

    // ===== 右上角下载管理 =====
    private void BtnDownloadManager_Click(object sender, RoutedEventArgs e)
        => DownloadPopup.IsOpen = !DownloadPopup.IsOpen;

    private void DownloadPopup_Closed(object? sender, EventArgs e)
    { /* StaysOpen=False：点外部自动关闭，无需额外处理 */ }

    /// <summary>下载结束后延迟 2 秒从列表移除（让用户看到结果），回到 UI 线程操作集合。</summary>
    private async Task RemoveTaskAfterDelay(DownloadTask task)
    {
        try
        {
            await Task.Delay(2000);
            await Dispatcher.InvokeAsync(() =>
            {
                _downloadTasks.Remove(task);
                RefreshDownloadBadge();
            });
        }
        catch { }
    }

    /// <summary>把下载页卡片标记为「已下载」：名称规范化后与本机已装 Mod（DisplayName/DirName）匹配。</summary>
    private void MarkInstalledCards(IEnumerable<ModCardItem> cards)
    {
        var installed = ModScanner.Scan()
            .SelectMany(m => new[] { m.DisplayName, m.DirName })
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToList();
        foreach (var c in cards)
            c.IsInstalled = InstalledNameMatcher.Matches(c.Name, installed);
    }

    /// <summary>刷新角标：显示进行中任务数（含排队），0 个时隐藏；顺手更新排队序号。</summary>
    private void RefreshDownloadBadge()
    {
        int pos = 0;
        foreach (var item in _downloadQueue)
        {
            pos++;
            item.Task.QueuePosition = pos;
            if (item.Task.Queued) item.Task.Status = $"排队中（第 {pos} 位）";
        }

        int n = _downloadTasks.Count(t => !t.Done);
        DownloadBadge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadBadgeText.Text = n.ToString();
        DownloadEmptyHint.Visibility = _downloadTasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadManagerTitle.Text = n > 0 ? $"下载管理 · {n} 个任务（顺序下载）" : "下载管理";
    }

    /// <summary>排队中的下载（顺序执行：前一个装完才轮到下一个）。</summary>
    private readonly List<PendingDownload> _downloadQueue = new();
    private bool _downloadPumpRunning;

    private sealed class PendingDownload
    {
        public ModCardItem Card = null!;
        public DownloadTask Task = null!;
    }

    /// <summary>
    /// 详情页「下载」：没在下载就直接开始，正在下载就排到队尾。
    /// 一次只跑一个（省带宽、也避免同时往 mods 目录里解压打架），
    /// 前一个装完自动开始下一个。
    /// </summary>
    private void BtnDownloadMod_Click(object sender, RoutedEventArgs e)
    {
        if (_currentDetailCard == null) return;
        EnqueueModDownload(_currentDetailCard, (text, brushKey) =>
        {
            DetailDownloadStatus.Foreground = (System.Windows.Media.Brush)FindResource(brushKey);
            DetailDownloadStatus.Text = text;
        });
    }

    /// <summary>把卡片加入顺序下载队列（详情页按钮与卡片右键菜单共用）。</summary>
    private void EnqueueModDownload(ModCardItem card, Action<string, string>? setStatus = null)
    {
        setStatus ??= (text, _) => HintBar.Text = text;

        // 同一个 Mod 已经在队列里 / 正在下载，不重复入队
        var existing = _downloadTasks.FirstOrDefault(t => !t.Done && ReferenceEquals(t.Payload, card));
        if (existing != null)
        {
            setStatus(existing.Queued
                ? $"这个 Mod 已经在下载队列里了（第 {existing.QueuePosition} 位）。"
                : "这个 Mod 正在下载中。", "SubText");
            return;
        }

        var task = new DownloadTask
        {
            Name = card.Name,
            Source = ModDownloadService.SourceName(card.Source),
            Payload = card
        };
        _downloadTasks.Add(task);

        bool wasBusy = _downloadPumpRunning;
        task.Queued = wasBusy;
        task.Status = wasBusy ? "排队中…" : "准备下载…";
        _downloadQueue.Add(new PendingDownload { Card = card, Task = task });
        RefreshDownloadBadge();

        setStatus(wasBusy
            ? $"已加入下载队列（第 {_downloadQueue.Count} 位），前面的下完会自动开始。"
            : "准备下载…", wasBusy ? "Text" : "SubText");

        _ = PumpDownloadsAsync();
    }

    /// <summary>顺序下载泵：队列里取一个跑一个，跑完自动取下一个。</summary>
    private async Task PumpDownloadsAsync()
    {
        if (_downloadPumpRunning) return;
        _downloadPumpRunning = true;
        try
        {
            while (_downloadQueue.Count > 0)
            {
                var item = _downloadQueue[0];
                _downloadQueue.RemoveAt(0);
                if (item.Task.Done) continue;        // 排队期间被取消掉了
                item.Task.Queued = false;
                item.Task.Status = "准备下载…";
                RefreshDownloadBadge();
                await RunDownloadAsync(item.Card, item.Task);
            }
        }
        finally
        {
            _downloadPumpRunning = false;
            RefreshDownloadBadge();
        }
    }

    /// <summary>取消一个还在排队的下载（已经在下的不提供取消，避免半装状态）。</summary>
    private void BtnCancelQueued_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not DownloadTask task) return;
        if (!task.Queued || task.Done) return;

        _downloadQueue.RemoveAll(x => ReferenceEquals(x.Task, task));
        task.Status = "已取消";
        task.Done = true;
        RefreshDownloadBadge();
        _ = RemoveTaskAfterDelay(task);
    }

    /// <summary>
    /// 真正跑一个下载 + 安装。detail 区域只在用户还停在这张卡片的详情页时才更新，
    /// 否则队列在后台跑会把别的 Mod 的进度写到当前页面上。
    /// </summary>
    private async Task RunDownloadAsync(ModCardItem card, DownloadTask task)
    {
        bool OnDetail() => ReferenceEquals(card, _currentDetailCard);

        void SetDetail(string text, string brushKey = "SubText")
        {
            if (!OnDetail()) return;
            DetailDownloadStatus.Text = text;
            DetailDownloadStatus.Foreground = (System.Windows.Media.Brush)FindResource(brushKey);
        }

        var progress = new Progress<string>(s =>
        {
            task.Status = s;
            task.Indeterminate = !s.Contains("MB"); // 出现进度字节时切为确定型（简化）
            if (OnDetail()) DetailDownloadStatus.Text = s;
        });

        string? tempFile = null;
        try
        {
            var result = await ModDownloadService.DownloadAsync(
                card, _cfg.NexusApiKey, progress);
            if (result.NeedBrowser)
            {
                // 站点后端挂了不是用户的错，用警示色而不是灰色，避免看着像「正常提示」
                SetDetail(result.Message, result.SiteDown ? "Warn" : "SubText");
                task.Status = result.SiteDown ? "线路后端不可用" : "需在浏览器下载";
                var url = _currentDetail?.DetailUrl ?? card.DetailUrl;
                if (!string.IsNullOrWhiteSpace(url))
                    try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                    catch { }
                return;
            }
            if (!result.Ok || string.IsNullOrWhiteSpace(result.FilePath))
            {
                SetDetail(result.Message);
                task.Status = "下载失败：" + result.Message;
                return;
            }

            tempFile = result.FilePath;

            // 游戏运行中：不动 mods 目录（文件被占用），把下载好的包暂存，退出游戏后自动安装
            if (GameRunningNow)
            {
                SetDetail("游戏运行中：正在记下待安装…");
                task.Status = "待生效（退出后安装）";
                var staged = PendingModService.StageImport(tempFile);
                string siteVer = "";
                if (card.Source == ModSource.Apricity)
                {
                    try
                    {
                        var siteItem = await ModDownloadService.FetchApricityItemAsync(card.Id);
                        if (!string.IsNullOrWhiteSpace(siteItem.ContentVersion)) siteVer = siteItem.ContentVersion;
                    }
                    catch (Exception ex) { Log.Write("记录站点内容版本失败（不影响安装）: " + ex.Message); }
                }
                PendingModService.EnqueueImport(staged, card.Name, enable: null,
                    siteVersion: siteVer, coverUrl: card.ImageUrl);
                Refresh();
                SetDetail($"已记下「{card.Name}」，退出游戏后自动安装。", "Text");
                task.Done = true;
                return;
            }

            SetDetail("正在安装到 mods 目录…");
            task.Status = "正在安装…";
            // 导入前记下已装目录与勾选状态：更新已存在的 Mod 必须保留原来的勾选，
            // 只有「全新安装」才套用「下载后默认启用」这个设置。
            var installedBefore = ModScanner.Scan();
            var before = installedBefore
                .GroupBy(m => m.DirName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().IsEnabled, StringComparer.OrdinalIgnoreCase);
            var beforeIds = installedBefore
                .Where(m => !string.IsNullOrWhiteSpace(m.ModId))
                .ToDictionary(m => m.ModId, m => m.IsEnabled, StringComparer.OrdinalIgnoreCase);

            // 复用现有导入流程：zip → 解压 → 落入 Paths.ModsDir
            var results = ImportService.Import(new[] { tempFile });
            var ok = results.FirstOrDefault(r => r.Ok);
            if (ok.Name == null)
            {
                SetDetail("安装失败：" + (results.FirstOrDefault().Message ?? "未知原因"));
                task.Status = "安装失败";
                return;
            }

            // 下载页拿到的头图裁成方图缓存下来，Mod 列表就用它当图标（失败不影响安装）
            CacheCoverAndApply(ok.Name, card.ImageUrl);

            // 补给站装的：顺手记下站点内容版本，之后「检查更新」就能精确比对（多一次轻量请求，失败忽略）
            if (card.Source == ModSource.Apricity)
            {
                try
                {
                    var siteItem = await ModDownloadService.FetchApricityItemAsync(card.Id);
                    if (!string.IsNullOrWhiteSpace(siteItem.ContentVersion))
                    {
                        _cfg.ModSiteVersions ??= new Dictionary<string, string>();
                        _cfg.ModSiteVersions[ok.Name] = siteItem.ContentVersion;
                        ConfigService.Save(_cfg);
                    }
                }
                catch (Exception ex) { Log.Write("记录站点内容版本失败（不影响安装）: " + ex.Message); }
            }

            var installedNow = ModScanner.Scan().FirstOrDefault(m => m.DirName == ok.Name);

            // 判定「更新」：目录名没变，或按清单 id 能对上导入前已装的某个 Mod
            // （更新包把目录名改了也能认出来，避免被当成新装而套用默认勾选）。
            bool isUpdate = before.TryGetValue(ok.Name, out bool wasEnabled);
            if (!isUpdate && installedNow != null &&
                !string.IsNullOrWhiteSpace(installedNow.ModId) &&
                beforeIds.TryGetValue(installedNow.ModId, out bool byIdEnabled))
            {
                isUpdate = true;
                wasEnabled = byIdEnabled;
            }

            bool wantEnable = ImportService.ResolveDownloadedEnableState(
                isUpdate, wasEnabled, _cfg.DownloadEnableByDefault);
            if (installedNow != null && installedNow.IsEnabled != wantEnable)
                ModToggle.SetEnabled(installedNow, wantEnable);

            Refresh();
            SetDetail(isUpdate
                ? $"已更新「{ok.Name}」，{(wasEnabled ? "保持启用" : "保持未启用")}状态。"
                : $"已安装「{ok.Name}」" + (wantEnable ? "并启用。" : "（未启用，可在 Mod 页勾选启用）。"), "Text");
            task.Status = "已完成";
            task.Done = true;
        }
        catch (Exception ex)
        {
            Log.Write("下载安装 Mod 失败: " + ex);
            SetDetail("下载安装失败：" + ex.Message, "Warn");
            task.Status = "失败：" + ex.Message;
            task.Done = true;
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(tempFile))
                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            if (!task.Done) { task.Done = true; task.Status = "已结束"; }
            _ = RemoveTaskAfterDelay(task);
        }
    }

    // ===== 用户数据备份 / 恢复 =====

    private void BtnBackupUserData_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (SaveService.GameRunning)
        {
            UserDataHint.Text = "游戏正在运行，请先退出游戏再备份用户数据。";
            return;
        }
        SetBusy(true, "正在备份用户数据…");
        try
        {
            var r = UserDataBackupService.Export();
            UserDataHint.Text = r.Message + (r.Notes.Count > 0 ? "\n" + string.Join("\n", r.Notes) : "");
            HintBar.Text = r.Ok ? "用户数据备份完成。" : "用户数据备份未完成。";
        }
        finally { SetBusy(false); }
    }

    private void BtnRestoreUserData_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (SaveService.GameRunning)
        {
            UserDataHint.Text = "游戏正在运行，请先退出游戏再恢复用户数据。";
            return;
        }

        var dlg = new OpenFileDialog
        {
            Filter = "启动器用户数据备份 (*.zip)|*.zip",
            CheckFileExists = true,
            Title = "选择要恢复的用户数据备份"
        };
        if (Directory.Exists(UserDataBackupService.BackupRoot))
            dlg.InitialDirectory = UserDataBackupService.BackupRoot;
        if (dlg.ShowDialog() != true) return;

        if (!UserDataBackupService.IsBackup(dlg.FileName))
        {
            UserDataHint.Text = "选中的文件不是启动器用户数据备份包。";
            return;
        }

        bool confirm = ConfirmDialog.Show(this, "恢复用户数据",
            "将用备份包覆盖当前的 mods、mods_disabled、launcher_config.json 与存档。\n\n" +
            "恢复前会自动把当前状态另存成一份新备份；游戏本体文件不会被改动。\n\n" +
            "确定继续吗？", "确定恢复");
        if (!confirm) return;

        SetBusy(true, "正在恢复用户数据…");
        try
        {
            var r = UserDataBackupService.Restore(dlg.FileName);
            UserDataHint.Text = r.Message + (r.Notes.Count > 0 ? "\n" + string.Join("\n", r.Notes) : "");
            HintBar.Text = r.Ok ? "用户数据已恢复。" : "恢复未完成。";
            if (r.Ok)
            {
                // 配置本身也被恢复了，必须重新读取，否则关闭窗口时旧配置会写回去
                _cfg = ConfigService.Load();
                ThemePalette.SetAccent(_cfg.ThemeAccent,
                    _cfg.CustomAccentR, _cfg.CustomAccentG, _cfg.CustomAccentB);
                ApplyTheme(_cfg.ThemeAccent);
                ApplyCustomBackground();
                Refresh();
                HintBar.Text = "用户数据已恢复；配置已重新读取，必要时重启启动器使全部设置生效。";
            }
        }
        finally { SetBusy(false); }
    }

    private void BtnOpenUserDataDir_Click(object sender, RoutedEventArgs e)
    {
        var dir = UserDataBackupService.BackupRoot;
        Directory.CreateDirectory(dir);
        OpenPath(dir, false);
    }

    private void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var menu = new ContextMenu
        {
            PlacementTarget = (Button)sender,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            HorizontalOffset = -116,
            VerticalOffset = 4
        };

        var files = new MenuItem { Header = "选择 Mod 文件 / 压缩包…" };
        files.Click += (_, _) => ImportFiles();
        var folder = new MenuItem { Header = "选择 Mod 文件夹…" };
        folder.Click += (_, _) => ImportFolder();

        menu.Items.Add(files);
        menu.Items.Add(folder);
        menu.IsOpen = true;
    }

    private void ImportFiles()
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择 Mod 文件或压缩包（可多选）",
            Multiselect = true,
            Filter = "Mod 文件|*.zip;*.rar;*.7z;*.pck;*.dll;*.json|压缩包|*.zip;*.rar;*.7z|所有文件|*.*",
            InitialDirectory = string.IsNullOrWhiteSpace(_cfg.ImportLastDir) || !Directory.Exists(_cfg.ImportLastDir)
                ? Paths.Root : _cfg.ImportLastDir
        };
        if (dlg.ShowDialog(this) != true) return;
        _cfg.ImportLastDir = Path.GetDirectoryName(dlg.FileNames.FirstOrDefault() ?? "") ?? "";
        ConfigService.Save(_cfg);
        DoImport(dlg.FileNames);
    }

    private void ImportFolder()
    {
        var dlg = new OpenFolderDialog { Title = "选择 Mod 文件夹", Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;
        var picked = dlg.FolderNames;
        if (picked.Length == 0 && !string.IsNullOrEmpty(dlg.FolderName)) picked = new[] { dlg.FolderName };
        _cfg.ImportLastDir = picked.FirstOrDefault() ?? "";
        ConfigService.Save(_cfg);
        DoImport(picked);
    }

    private void DoImport(IEnumerable<string> paths)
    {
        var list = paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
        if (list.Length == 0) return;

        // 游戏运行中：不动 mods 目录（文件被游戏占用），先把源暂存并记下，退出游戏后自动安装
        if (GameRunningNow)
        {
            QueueImport(list);
            return;
        }

        SetBusy(true, "正在导入…");
        var results = ImportService.Import(list, OnReplaceConflict);
        Refresh();

        int ok = results.Count(r => r.Ok);
        int missing = results.Count(r => r.MissingManifest);
        int skipped = results.Count(r => r.Skipped);
        int failed = results.Count(r => !r.Ok && !r.Skipped);
        var sb = new StringBuilder();
        sb.Append($"导入完成：成功 {ok} 个");
        if (missing > 0) sb.Append($" · {missing} 个缺少 <mod_id>.json 清单，游戏不会识别");
        if (skipped > 0) sb.Append($" · 跳过/取消 {skipped} 个（重复或更低版本）");
        if (failed > 0) sb.Append($" · 失败 {failed} 个");
        var first = results.FirstOrDefault(r => !r.Ok && !r.Skipped);
        if (!string.IsNullOrEmpty(first.Name)) sb.Append($" ｜ {first.Name}：{first.Message}");
        if (missing > 0)
        {
            var firstMissing = results.First(r => r.MissingManifest);
            sb.Append($" ｜ {firstMissing.Name} 缺少清单，请补上 <mod_id>.json");
        }

        // 聚合「真正失败 / 缺少清单 / 被跳过」的条目，自动分析后弹窗给出原因与建议
        var issues = new List<ErrorAnalysisItem>();
        foreach (var r in results.Where(r => !r.Ok && !r.Skipped))
            issues.Add(new ErrorAnalysisItem { Name = r.Name, Analysis = ImportErrorAnalyzer.Analyze(r.Message, "Mod") });
        foreach (var r in results.Where(r => r.MissingManifest))
            issues.Add(new ErrorAnalysisItem { Name = r.Name, Analysis = ImportErrorAnalyzer.Analyze(r.Message, "Mod") });
        foreach (var r in results.Where(r => r.Skipped))
            issues.Add(new ErrorAnalysisItem { Name = r.Name, Analysis = ImportErrorAnalyzer.Analyze(r.Message, "Mod") });

        SetBusy(false, sb.ToString());

        if (issues.Count > 0)
            ShowErrorAnalysisSafe(this, issues, "Mod 导入结果", sb.ToString());
    }

    /// <summary>
    /// 游戏运行中的导入：把源文件复制到暂存目录并记入待生效队列，退出游戏后自动安装。
    /// 不动 mods 目录，也不影响正在运行的游戏。
    /// </summary>
    private void QueueImport(IReadOnlyList<string> list)
    {
        SetBusy(true, "正在准备导入（游戏运行中，退出后自动安装）…");
        try
        {
            int queued = 0;
            var skipped = new List<string>();
            var failed = new List<string>();
            foreach (var p in list)
            {
                var reject = ImportService.RejectReason(p);
                if (reject != null) { skipped.Add(Path.GetFileName(p.TrimEnd('\\', '/')) + "：" + reject); continue; }
                if (!ImportService.IsSupportedSource(p)) { skipped.Add(Path.GetFileName(p) + "：不支持的类型"); continue; }
                try
                {
                    var staged = PendingModService.StageImport(p);
                    string display = "";
                    try { if (Directory.Exists(staged)) display = ModScanner.Identify(staged, true).DisplayName; }
                    catch { }
                    if (string.IsNullOrWhiteSpace(display)) display = Path.GetFileNameWithoutExtension(p.TrimEnd('\\', '/'));
                    PendingModService.EnqueueImport(staged, display, enable: true);
                    queued++;
                }
                catch (Exception ex)
                {
                    failed.Add(Path.GetFileName(p.TrimEnd('\\', '/')) + "：" + ex.Message);
                    Log.Write($"排队导入失败 {p}: {ex}");
                }
            }
            Refresh();
            var sb = new StringBuilder();
            sb.Append($"游戏运行中：已记下 {queued} 个 Mod 的导入，退出游戏后自动安装");
            if (skipped.Count > 0) sb.Append($"；跳过 {skipped.Count} 个（{string.Join("；", skipped.Take(2))}）");
            if (failed.Count > 0) sb.Append($"；失败 {failed.Count} 个（{string.Join("；", failed.Take(2))}）");
            sb.Append('。');
            HintBar.Text = sb.ToString();
        }
        finally { SetBusy(false); }
    }

    /// <summary>
    /// 拖入更高版本 Mod 时弹窗确认是否替换。返回 true=替换，false=保留旧版。
    /// </summary>
    private bool OnReplaceConflict(ModReplaceConflict c)
    {
        var sb = new StringBuilder();
        sb.AppendLine("检测到同名 Mod 已安装，且拖入的版本更新：");
        sb.AppendLine();
        sb.AppendLine($"已安装：「{c.ExistingDir}」 版本 {c.ExistingVersion}");
        sb.AppendLine($"拖入的：「{c.NewName}」 版本 {c.NewVersion}");
        sb.AppendLine();
        sb.AppendLine("是否用新版本替换已安装的旧版本？");
        return ConfirmDialog.Show(this, "Mod 版本更新", sb.ToString(), "替换");
    }

    private void Window_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else e.Effects = DragDropEffects.None;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (_busy) { HintBar.Text = "正在执行其它操作，请稍候。"; return; }
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            // 在「游戏本体」页时，拖入的文件一律当作本体包 / 文件夹处理（即便落在页面矩形之外）
            if (PageGame.Visibility == Visibility.Visible)
            {
                if (paths.Length > 1)
                    HintBar.Text = "检测到多个拖入项，已取第一个进行本体导入。";
                ImportGamePackageFromPath(paths[0]);
                return;
            }
            SetActivePage("mods");
            DoImport(paths);
        }
    }

    // ===== 游戏本体页拖放导入 =====

    private void PageGame_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            ShowGameDropOverlay();
        }
        else e.Effects = DragDropEffects.None;
    }

    private void PageGame_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            ShowGameDropOverlay();
        }
        else
        {
            e.Effects = DragDropEffects.None;
            HideGameDropOverlay();
        }
    }

    private void PageGame_DragLeave(object sender, DragEventArgs e)
    {
        // 拖拽离开本页（未松手）时收起高亮，避免覆盖层卡住
        HideGameDropOverlay();
    }

    private void PageGame_Drop(object sender, DragEventArgs e)
    {
        // 始终声明已处理，避免落到窗体级 Window_Drop（那会把本体包当成 Mod 导入）
        e.Handled = true;
        HideGameDropOverlay();
        if (_busy) { HintBar.Text = "正在执行其它操作，请稍候。"; return; }
        if (GameRunningNow)
        {
            GameHint.Text = "游戏运行中，请先退出游戏再导入本体包。";
            MessageBox.Show("游戏正在运行，请先退出游戏，再导入本体包。", "无法导入",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;

        var path = paths[0];
        if (paths.Length > 1)
            HintBar.Text = "检测到多个拖入项，已取第一个进行本体导入。";

        ImportGamePackageFromPath(path);
    }

    private void ShowGameDropOverlay()
    {
        if (GameDropOverlay != null) GameDropOverlay.Visibility = Visibility.Visible;
    }

    private void HideGameDropOverlay()
    {
        if (GameDropOverlay != null) GameDropOverlay.Visibility = Visibility.Collapsed;
    }

    /// <summary>判断拖入路径是本体压缩包还是文件夹，并分派导入。</summary>
    private void ImportGamePackageFromPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (_busy) { HintBar.Text = "正在执行其它操作，请稍候。"; return; }
        if (GameRunningNow)
        {
            GameHint.Text = "游戏运行中，请先退出游戏再导入本体包。";
            HintBar.Text = GameHint.Text;
            ConfirmDialog.ShowInfo(this, "无法导入", "游戏正在运行，请先退出游戏，再导入本体包。", success: false);
            return;
        }
        bool isDir = Directory.Exists(path);
        bool isArchive = !isDir && (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                                    || path.EndsWith(".rar", StringComparison.OrdinalIgnoreCase)
                                    || path.EndsWith(".7z", StringComparison.OrdinalIgnoreCase));
        if (!isDir && !isArchive)
        {
            GameHint.Text = "只能拖入游戏本体压缩包（zip / rar / 7z）或包含 SlayTheSpire2.exe 的文件夹。";
            HintBar.Text = "忽略：不支持的文件类型。";
            return;
        }
        ImportGamePackage(path, isDir);
    }

    // ===== 目录 / 文档 / 维护 =====

    private void OpenPath(string path, bool isFile)
    {
        try
        {
            if (isFile)
            {
                if (!File.Exists(path)) { HintBar.Text = "文件不存在：" + path; return; }
            }
            else if (!Directory.Exists(path)) Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex) { HintBar.Text = "打开失败：" + ex.Message; }
    }

    private void BtnOpenMods_Click(object sender, RoutedEventArgs e)
    {
        Paths.EnsureDirs();
        OpenPath(Paths.ModsDir, false);
    }

    private void BtnOpenGameDir_Click(object sender, RoutedEventArgs e) => OpenPath(Paths.Root, false);

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(Paths.LogPath)) Log.Write("（日志已创建）");
        OpenPath(Paths.LogPath, true);
    }

    private void BtnOpenDocs_Click(object sender, RoutedEventArgs e)
        => OpenPath(Path.Combine(Paths.Root, "启动器使用说明.txt"), true);

    private void BtnOpenRoadmap_Click(object sender, RoutedEventArgs e)
        => OpenPath(Path.Combine(Paths.Root, "启动器_长期计划.md"), true);

    private void BtnOpenLicense_Click(object sender, RoutedEventArgs e)
        => OpenPath(Path.Combine(Paths.ToolsDir, "LICENSE_7zip.txt"), true);

    // ===== 联机补丁（SteamFix 新版，随包内置）=====

    private void RefreshOnlinePatchStatus()
    {
        try
        {
            var st = OnlinePatchService.GetStatus();
            if (st.NoGame)
            {
                OnlinePatchStatus.Text = st.State == OnlinePatchState.Disabled
                    ? "当前：未安装游戏本体，请先到「游戏本体」页导入本体包后再启用"
                    : "当前：未安装游戏本体（目录里仍有补丁文件，可点「一键关闭」清理）";
            }
            else
            {
                OnlinePatchStatus.Text = st.State switch
                {
                    OnlinePatchState.Enabled => "当前：已启用（内置新版）",
                    OnlinePatchState.Outdated => "当前：检测到旧版 / 其它来源的联机补丁，可点「一键启用」覆盖为新版",
                    _ => "当前：未启用"
                };
            }
            OnlinePatchStatus.Foreground = (System.Windows.Media.Brush)FindResource(
                st.State == OnlinePatchState.Enabled && !st.NoGame ? "Text" : "SubText");
        }
        catch (Exception ex) { Log.Write("读取联机补丁状态失败: " + ex.Message); }
    }

    private void BtnOnlinePatchEnable_Click(object sender, RoutedEventArgs e)
    {
        if (SaveService.GameRunning)
        {
            HintBar.Text = "游戏正在运行，请先退出游戏再启用联机补丁。";
            return;
        }
        var r = OnlinePatchService.Enable();
        RefreshOnlinePatchStatus();
        HintBar.Text = r.Message;
        if (!r.Ok) ConfirmDialog.ShowInfo(this, "联机补丁", r.Message, success: false);
    }

    private void BtnOnlinePatchDisable_Click(object sender, RoutedEventArgs e)
    {
        if (SaveService.GameRunning)
        {
            HintBar.Text = "游戏正在运行，请先退出游戏再关闭联机补丁。";
            return;
        }
        var r = OnlinePatchService.Disable();
        RefreshOnlinePatchStatus();
        HintBar.Text = r.Message;
        if (!r.Ok) ConfirmDialog.ShowInfo(this, "联机补丁", r.Message, success: false);
    }

    private void BtnRepair_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        HintBar.Text = VanillaGuard.Repair();
        Refresh();
    }

    /// <summary>在桌面创建 / 修复指向本启动器的快捷方式（换电脑或移动文件夹后用）。</summary>
    private void BtnCreateShortcut_Click(object sender, RoutedEventArgs e)
    {
        var (ok, msg) = ShortcutService.CreateOrRepairDesktopShortcut();
        HintBar.Text = msg;
        if (!ok)
            MessageBox.Show(msg, "StS2 启动器", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // ===== 存档工具 =====

    private void ShowSaveResult(SaveToolResult r)
    {
        SaveToolInfo.Text = r.Message + (r.Notes.Count > 0 ? "\n" + string.Join("\n", r.Notes) : "");
        HintBar.Text = r.Ok ? "存档操作完成。" : "存档操作未完成。";
        MessageBox.Show(r.Message + (r.Notes.Count > 0 ? "\n\n" + string.Join("\n", r.Notes) : ""),
            "存档工具", MessageBoxButton.OK,
            r.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void BtnUnlockProgress_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var confirm = ConfirmDialog.Show(this,
            "一键解锁角色与图鉴",
            "将把游戏内全部 Epoch 标记为「已获得」——这是《杀戮尖塔 2》的解锁总开关，" +
            "解锁后全部可玩角色均可选用，卡牌 / 遗物 / 药水 / 事件图鉴同时开放。\n\n" +
            "原存档会先备份到 sts2_launcher_saves\\，确定继续吗？",
            "确定解锁");
        if (!confirm) return;

        SetBusy(true, "正在解锁角色与图鉴…");
        try { ShowSaveResult(SaveService.UnlockProgress()); }
        finally { SetBusy(false); }
    }

    private void BtnExportSave_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true, "正在导出存档…");
        try { ShowSaveResult(SaveService.Export()); }
        finally { SetBusy(false); }
    }

    private void BtnImportSave_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dlg = new OpenFileDialog
        {
            Title = "选择存档导出包",
            Filter = "存档导出包 (*.zip)|*.zip|所有文件 (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog() != true) return;

        var confirm = MessageBox.Show(
            "导入会覆盖当前全部存档（会先自动备份当前存档）。确定继续吗？",
            "导入存档", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.OK) return;

        SetBusy(true, "正在导入存档…");
        try { ShowSaveResult(SaveService.Import(dlg.FileName)); }
        finally { SetBusy(false); }
    }

    // ===== 游戏本体：导入 / 备份 / 回滚 =====

    private void RefreshGamePage()
    {
        var version = GameInfo.Version;
        GameVersionText.Text = version;

        string detail;
        string tag;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Paths.ReleaseInfo));
            var root = doc.RootElement;
            var commit = root.TryGetProperty("commit", out var c) ? c.GetString() : "";
            var date = root.TryGetProperty("date", out var d) ? d.GetString() : "";
            if (date is { Length: > 10 }) date = date[..10];
            detail = $"提交 {commit} · {date}";
            tag = "当前安装";
        }
        catch
        {
            detail = "未找到 release_info.json，可能是绿色版缺少版本文件。";
            tag = "版本未知";
        }
        GameVersionDetail.Text = detail;
        GameVersionTag.Text = tag;

        // 路径 + 体积 + 文件数（体积统计较慢，放后台算，先显示占位）
        GamePathText.Text = Paths.Root;
        GamePathText.ToolTip = Paths.Root;
        GameSizeText.Text = "计算中…";
        GameFileCountText.Text = "";
        BtnDeleteGame.IsEnabled = File.Exists(Paths.GameExe) && !_busy && !GameRunningNow;
        _ = UpdateGameSizeAsync();

        RefreshBackupList();
    }

    /// <summary>后台统计游戏本体体积与文件数（排除 mods / mods_disabled / 启动器工具），回到 UI 线程显示。</summary>
    private async Task UpdateGameSizeAsync()
    {
        try
        {
            var (size, count) = await Task.Run(() =>
            {
                long total = 0; int n = 0;
                var skip = new[]
                {
                    Path.GetFullPath(Paths.ModsDir), Path.GetFullPath(Paths.DisabledDir),
                    Path.GetFullPath(Path.Combine(Paths.Root, "launcher_tools"))
                };
                try
                {
                    foreach (var f in Directory.EnumerateFiles(Paths.Root, "*", SearchOption.AllDirectories))
                    {
                        var full = Path.GetFullPath(f);
                        if (skip.Any(s => full.StartsWith(s + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        try { total += new FileInfo(f).Length; n++; } catch { }
                    }
                }
                catch { }
                return (total, n);
            });
            GameSizeText.Text = size >= 1024L * 1024 * 1024
                ? $"{size / 1024.0 / 1024 / 1024:F2} GB"
                : $"{size / 1024.0 / 1024:F1} MB";
            GameFileCountText.Text = $"（{count} 个文件）";
        }
        catch { GameSizeText.Text = "—"; }
    }

    /// <summary>完整性校验：检查关键文件是否齐全。</summary>
    private async void BtnVerifyGame_Click(object sender, RoutedEventArgs e)
    {
        BtnVerifyGame.IsEnabled = false;
        VerifyResultPanel.Visibility = Visibility.Visible;
        VerifyResultPanel.Background = new SolidColorBrush(Color.FromArgb(0x22, 0x80, 0x80, 0x80));
        VerifyResultText.Foreground = (Brush)FindResource("SubText");
        VerifyResultText.Text = "正在校验…";
        try
        {
            var problems = await Task.Run(() => CheckGameIntegrity());
            if (problems.Count == 0)
            {
                VerifyResultPanel.Background = new SolidColorBrush(Color.FromArgb(0x22, 0x2E, 0x9E, 0x5B));
                VerifyResultText.Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0x7A, 0x43));
                VerifyResultText.Text = "✓ 完整性校验通过：关键文件齐全。";
            }
            else
            {
                VerifyResultPanel.Background = new SolidColorBrush(Color.FromArgb(0x22, 0xD0, 0x6A, 0x00));
                VerifyResultText.Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0x55, 0x00));
                VerifyResultText.Text = "⚠ 发现 " + problems.Count + " 处问题：\n" +
                    string.Join("\n", problems.Take(6).Select(p => "· " + p));
            }
        }
        catch (Exception ex)
        {
            VerifyResultText.Text = "校验失败：" + ex.Message;
        }
        finally { BtnVerifyGame.IsEnabled = true; }
    }

    /// <summary>检查游戏本体关键文件，返回问题列表（空表示通过）。Godot 引擎本体。</summary>
    private static List<string> CheckGameIntegrity()
    {
        var problems = new List<string>();
        if (!File.Exists(Paths.GameExe))
            problems.Add("缺少主程序 SlayTheSpire2.exe");
        else
        {
            try
            {
                long len = new FileInfo(Paths.GameExe).Length;
                if (len < 1024 * 1024) problems.Add($"主程序体积异常（仅 {len / 1024} KB，可能被截断）");
            }
            catch { }
        }

        // Godot 主资源包：缺失或过小说明本体不完整
        var pck = Path.Combine(Paths.Root, "SlayTheSpire2.pck");
        if (!File.Exists(pck))
            problems.Add("缺少主资源包 SlayTheSpire2.pck");
        else
        {
            try
            {
                long len = new FileInfo(pck).Length;
                if (len < 1024 * 1024) problems.Add($"主资源包体积异常（仅 {len / 1024} KB）");
            }
            catch { }
        }

        if (!File.Exists(Paths.ReleaseInfo))
            problems.Add("缺少 release_info.json（版本信息不可用）");

        // 引擎数据目录（Godot 导出名）
        if (!Directory.Exists(Path.Combine(Paths.Root, "data_sts2_windows_x86_64")))
            problems.Add("未找到引擎数据目录 data_sts2_windows_x86_64，本体可能不完整");

        if (!Directory.Exists(Paths.ModsDir) && !Directory.Exists(Paths.DisabledDir))
            problems.Add("未找到 mods / mods_disabled 目录");
        return problems;
    }

    /// <summary>删除当前游戏本体：只删本体文件与联机补丁文件，保留 Mod、配置与历史备份。</summary>
    private async void BtnDeleteGame_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            HintBar.Text = "正在执行其它操作，请稍候…";
            return;
        }
        if (GameRunningNow)
        {
            HintBar.Text = "游戏正在运行，请先退出游戏再删除本体。";
            return;
        }
        if (!File.Exists(Paths.GameExe))
        {
            HintBar.Text = "当前没有安装游戏本体，无需删除。";
            return;
        }

        var ok = ConfirmDialog.Show(this, "删除游戏本体",
            "将从游戏目录删除当前本体文件：SlayTheSpire2.exe、SlayTheSpire2.pck、release_info.json、" +
            "data_sts2_windows_x86_64\\ 及根目录其它游戏文件（含联机补丁文件）。\n\n" +
            "保留：mods、mods_disabled、启动器自身、配置、日志、说明文档和历史备份（sts2_launcher_backup）。\n\n" +
            "删除后可重新「导入本体包」，或从历史备份切换回来。确定删除吗？", "确定删除");
        if (!ok) return;

        SetBusy(true, "正在删除游戏本体…");
        try
        {
            var (done, msg) = await Task.Run(() => GamePackageService.UninstallGame());
            GameHint.Text = msg;
            HintBar.Text = msg;
            Refresh();
            RefreshGamePage();
            if (!done) ConfirmDialog.ShowInfo(this, "删除游戏本体", msg, success: false);
        }
        catch (Exception ex)
        {
            Log.Write("删除本体异常: " + ex);
            GameHint.Text = "删除失败：" + ex.Message;
            HintBar.Text = GameHint.Text;
            ConfirmDialog.ShowInfo(this, "删除游戏本体", "删除失败：" + ex.Message, success: false);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void RefreshBackupList()
    {
        _backups.Clear();
        var dirs = GamePackageService.ListBackups();
        string current = GameInfo.Version;

        var items = new List<BackupItem>();
        foreach (var dir in dirs)
        {
            string dirName = Path.GetFileName(dir);
            // 显示真实版本：优先读备份内 release_info.json，读不到才退回目录名。
            // 历史备份曾用「新包版本」命名但存的是旧文件，靠这一步纠正显示，避免误导。
            string ver = ReadBackupVersion(dir) ?? dirName;
            int files = 0;
            try { files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length; } catch { }
            string date = "";
            try { date = Directory.GetLastWriteTime(dir).ToString("yyyy-MM-dd HH:mm"); } catch { }
            items.Add(new BackupItem
            {
                Version = ver,
                DirPath = dir,
                FileCount = files,
                DateText = date,
                IsCurrent = string.Equals(ver, current, StringComparison.OrdinalIgnoreCase)
            });
        }

        // 相同真实版本只保留文件数最多（最完整）的一份，避免列表出现多个同名版本让人困惑
        var deduped = new List<BackupItem>();
        foreach (var g in items.GroupBy(i => i.Version, StringComparer.OrdinalIgnoreCase))
            deduped.Add(g.OrderByDescending(i => i.FileCount).First());

        // 「当前安装版本」永远排第一：备份里有就用真实项，没有就用虚拟项
        // （刚导入的新版本就是游戏目录本身，没有备份文件，但也要在列表里显示出来）
        var cur = deduped.FirstOrDefault(i => string.Equals(i.Version, current, StringComparison.OrdinalIgnoreCase));
        if (cur != null)
        {
            cur.IsCurrent = true;
            _backups.Add(cur);
            deduped.Remove(cur);
        }
        else
        {
            _backups.Add(new BackupItem
            {
                Version = current,
                DirPath = "",
                FileCount = -1,
                DateText = "游戏目录当前状态，切换走时会自动备份",
                IsCurrent = true
            });
        }
        foreach (var i in deduped) _backups.Add(i);

        BackupEmptyHint.Visibility = Visibility.Collapsed;
        UpdateBackupSelectionButtons();
    }

    /// <summary>点击备份列表任意一行：选中该行，并启用/禁用右侧按钮。</summary>
    private void BackupRow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not BackupItem item) return;
        foreach (var b in _backups) b.IsSelected = ReferenceEquals(b, item);
        UpdateBackupSelectionButtons();
    }

    private void UpdateBackupSelectionButtons()
    {
        var sel = _backups.FirstOrDefault(b => b.IsSelected);
        BtnSwitchVersion.IsEnabled = sel != null && !sel.IsCurrent;
        BtnDeleteBackup.IsEnabled = sel != null && !sel.IsCurrent && !string.IsNullOrEmpty(sel.DirPath);
    }

    /// <summary>读备份目录内 release_info.json 的 version；读不到返回 null。</summary>
    private static string? ReadBackupVersion(string dir)
    {
        try
        {
            var ri = Path.Combine(dir, "release_info.json");
            if (!File.Exists(ri)) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(ri));
            if (doc.RootElement.TryGetProperty("version", out var v))
            {
                var s = v.GetString();
                return string.IsNullOrWhiteSpace(s) ? null : s;
            }
        }
        catch { }
        return null;
    }

    /// <summary>切换到选中的历史备份版本。</summary>
    private void BtnSwitchVersion_Click(object sender, RoutedEventArgs e)
    {
        var sel = _backups.FirstOrDefault(b => b.IsSelected);
        if (sel == null) { GameHint.Text = "请先点击选中一个要切换到的历史版本。"; return; }
        if (sel.IsCurrent) { GameHint.Text = "该版本就是当前安装的版本，无需切换。"; return; }
        ConfirmRollback(sel.DirPath);
    }

    /// <summary>删除选中的历史备份本体（只删 sts2_launcher_backup 下对应目录，不影响当前安装）。</summary>
    private void BtnDeleteBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var sel = _backups.FirstOrDefault(b => b.IsSelected);
        if (sel == null) { GameHint.Text = "请先点击选中一个要删除的历史版本。"; return; }
        if (sel.IsCurrent)
        {
            GameHint.Text = "当前安装的版本不能当历史备份删除；要删当前本体请用右上角「删除本体」。";
            return;
        }
        if (string.IsNullOrEmpty(sel.DirPath)) { GameHint.Text = "该项不是历史备份，无法删除。"; return; }

        var ok = ConfirmDialog.Show(this, "删除历史备份",
            $"确定要删除历史备份「{sel.Version}」（{sel.InfoLine}）吗？\n\n" +
            $"备份目录：{sel.DirPath}\n\n" +
            "删除后无法恢复，但不会影响当前已安装的游戏本体与 Mod。", "确定删除");
        if (!ok) return;

        var (done, msg) = GamePackageService.DeleteBackup(sel.DirPath);
        GameHint.Text = msg;
        HintBar.Text = msg;
        if (!done) ConfirmDialog.ShowInfo(this, "删除历史备份", msg, success: false);
        Refresh();
    }

    private async void ConfirmRollback(string backupDir)
    {
        if (_busy) return;
        if (GameRunningNow)
        {
            GameHint.Text = "游戏运行中，请先退出游戏再回滚。";
            return;
        }

        var answer = ConfirmDialog.Show(this, "回滚游戏本体",
            $"确定要把游戏回滚到备份「{Path.GetFileName(backupDir)}」吗？\n\n" +
            "备份里的文件会覆盖回游戏目录；切换前会自动把当前版本也备份一份，之后可随时切回。",
            "确定切换");
        if (!answer) return;

        await RollbackAsync(backupDir);
    }

    /// <summary>后台执行回滚，界面显示进度条（大备份不再卡死）。</summary>
    private async Task RollbackAsync(string backupDir)
    {
        SetBusy(true, "正在回滚…");
        GameHint.Text = "正在从备份恢复文件，请勿关闭启动器…";
        GameProgressPanel.Visibility = Visibility.Visible;
        GameProgressBar.IsIndeterminate = true;
        GameProgressBar.Value = 0;
        GameProgressStage.Text = "正在准备回滚…";
        GameProgressDetail.Text = "";

        var progress = new Progress<GameInstallProgress>(p =>
        {
            GameProgressStage.Text = p.Stage;
            GameProgressDetail.Text = p.Detail;
            if (p.Percent < 0)
            {
                GameProgressBar.IsIndeterminate = true;
            }
            else
            {
                GameProgressBar.IsIndeterminate = false;
                GameProgressBar.Value = Math.Clamp(p.Percent, 0, 100);
            }
        });

        try
        {
            string before = GameInfo.Version;
            var (ok, msg) = await Task.Run(() => GamePackageService.Rollback(backupDir, progress));
            string after = GameInfo.Version;
            if (ok)
            {
                // 明确告知版本是否真的变了，避免「恢复了文件但版本号没变」的困惑
                if (string.Equals(before, after, StringComparison.OrdinalIgnoreCase))
                    msg += $"\n注意：恢复后版本仍是 {after}（该备份里的文件就是这个版本）。";
                else
                    msg += $"\n版本：{before} → {after}";
            }
            GameProgressPanel.Visibility = Visibility.Collapsed;
            GameHint.Text = msg;
            HintBar.Text = msg;
            if (!ok) ConfirmDialog.ShowInfo(this, "回滚失败", msg, success: false);
            Refresh();
            RefreshGamePage();
        }
        catch (Exception ex)
        {
            Log.Write("回滚异常: " + ex);
            GameHint.Text = "回滚失败：" + ex.Message;
        }
        finally
        {
            GameProgressPanel.Visibility = Visibility.Collapsed;
            GameProgressBar.IsIndeterminate = false;
            SetBusy(false);
        }
    }

    private void BtnImportGame_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (GameRunningNow)
        {
            GameHint.Text = "游戏运行中，请先退出游戏再导入本体包。";
            MessageBox.Show("游戏正在运行，请先退出游戏，再导入本体包。", "无法导入",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dlg = new OpenFileDialog
        {
            Title = "选择游戏本体压缩包",
            Filter = "游戏本体包 (*.zip;*.rar;*.7z)|*.zip;*.rar;*.7z|所有文件 (*.*)|*.*",
            CheckFileExists = true
        };
        if (!string.IsNullOrEmpty(_cfg.ImportLastDir))
        {
            try { if (Directory.Exists(_cfg.ImportLastDir)) dlg.InitialDirectory = _cfg.ImportLastDir; }
            catch { }
        }

        if (dlg.ShowDialog() != true) return;
        _cfg.ImportLastDir = Path.GetDirectoryName(dlg.FileName) ?? "";
        ConfigService.Save(_cfg);

        ImportGamePackage(dlg.FileName, false);
    }

    /// <summary>游戏异常退出后，自动分析崩溃原因并弹窗给出建议。</summary>
    private void ShowGameCrashAnalysis(GameCrashContext crash)
    {
        try
        {
            // 用启动器已识别的前置库（被其它 Mod 声明为前置，或名字带 Lib）作为权威名单，
            // 与 Mod 列表的「依赖包」标记保持同一口径。也带上目录名，兼容清单 id 与日志名不一致。
            crash.PrerequisiteMods = ModScanner.Scan()
                .Where(m => m.IsPrerequisite)
                .SelectMany(m => new[] { m.ModId, m.DirName })
                .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();

            // 重复 Mod：同一个 mod id 装了多份，是「启动即崩」的常见原因，交给分析器判断
            try
            {
                crash.DuplicateMods = ModScanner.Scan()
                    .Where(m => !string.IsNullOrWhiteSpace(m.ModId))
                    .GroupBy(m => m.ModId, StringComparer.OrdinalIgnoreCase)
                    .Where(g => g.Count() > 1)
                    .Select(g => g.Key + "（" + string.Join(" / ", g.Select(x => x.DirName)) + "）")
                    .ToList();
            }
            catch { crash.DuplicateMods = new List<string>(); }

            var analysis = GameCrashAnalyzer.Analyze(crash);
            if (analysis == null) return;

            var raw = new StringBuilder();
            raw.AppendLine($"退出码：{(crash.ExitCode?.ToString() ?? "未知")}　模式：{(crash.Modded ? "加 Mod" : "原版")}");
            if (analysis.SuspectMods.Count > 0)
                raw.AppendLine("可疑前置库：" + string.Join("、", analysis.SuspectMods.Select(s => s + "（前置）")));
            if (analysis.CulpritMods.Count > 0)
                raw.AppendLine("日志点名 Mod：" + string.Join("、", analysis.CulpritMods));
            if (crash.StartedUtc != null && !GameCrashAnalyzer.HasFreshGameLog(crash))
                raw.AppendLine("日志：本次启动没有写出新的游戏日志（godot.log 仍是上一局的内容，旧日志里的报错已忽略）");
            if (crash.WerCrashes != null && crash.WerCrashes.Count > 0)
            {
                var w = crash.WerCrashes[0];
                raw.AppendLine($"Windows 错误报告：{w.ModuleName}{GameCrashAnalyzer.FormatHexOffset(w.FaultOffset)}"
                               + $"　异常：0x{w.ExceptionCode}　PID：{w.ProcessId}"
                               + $"　时间：{w.TimeUtc.ToLocalTime():HH:mm:ss}");
            }
            foreach (var e in analysis.Evidence)
                raw.AppendLine(e);

            var item = new ErrorAnalysisItem
            {
                Name = "游戏崩溃分析",
                Analysis = new ErrorAnalysis
                {
                    Title = "游戏崩溃 · 自动分析",
                    Cause = analysis.Cause,
                    Suggestions = analysis.Suggestions,
                    RawMessage = raw.ToString().TrimEnd(),
                    IsError = analysis.IsError
                }
            };
            ShowErrorAnalysisSafe(this, new[] { item }, "游戏崩溃分析", analysis.Cause);
        }
        catch (Exception ex)
        {
            Log.Write("游戏崩溃分析弹窗异常: " + ex);
        }
    }

    /// <summary>
    /// 安全展示错误分析弹窗；若弹窗因任何原因异常（理论上不会），降级为 MessageBox，
    /// 保证「报错一定有可见反馈」，不会悄无声息地没反应。
    /// </summary>
    private static void ShowErrorAnalysisSafe(Window? owner, IReadOnlyList<ErrorAnalysisItem> items,
        string fallbackTitle, string fallbackMessage)
    {
        try
        {
            ErrorAnalysisDialog.Show(owner, items);
        }
        catch (Exception ex)
        {
            Log.Write("错误分析弹窗异常，降级为 MessageBox：" + ex);
            try { MessageBox.Show(fallbackMessage, fallbackTitle, MessageBoxButton.OK, MessageBoxImage.Error); }
            catch { }
        }
    }

    private async void ImportGamePackage(string path, bool isFolder)
    {
        SetBusy(true, "正在导入本体包，请稍候…");
        GameHint.Text = "正在解压并安装，请勿关闭启动器…";
        GameProgressPanel.Visibility = Visibility.Visible;
        GameProgressBar.IsIndeterminate = true;
        GameProgressBar.Value = 0;
        GameProgressStage.Text = "正在准备…";
        GameProgressDetail.Text = "";

        var progress = new Progress<GameInstallProgress>(p =>
        {
            GameProgressStage.Text = p.Stage;
            GameProgressDetail.Text = p.Detail;
            if (p.Percent < 0)
            {
                GameProgressBar.IsIndeterminate = true;
            }
            else
            {
                GameProgressBar.IsIndeterminate = false;
                GameProgressBar.Value = Math.Clamp(p.Percent, 0, 100);
            }
        });

        try
        {
            // 解压/复制大文件很耗时，放到后台线程，避免卡死 UI
            var (result, package) = await Task.Run(() => isFolder
                ? GamePackageService.InstallFromFolder(path, progress)
                : GamePackageService.Install(path, progress));

            if (!result.Ok)
            {
                GameHint.Text = result.Message;
                HintBar.Text = result.Message;
                ShowErrorAnalysisSafe(this, new[]
                {
                    new ErrorAnalysisItem
                    {
                        Name = "游戏本体",
                        Analysis = ImportErrorAnalyzer.Analyze(result.Message, "游戏本体")
                    }
                }, "本体导入失败", result.Message);
                return;
            }

            var kind = result.IsUpgrade ? "升级" : result.IsDowngrade ? "降级" : "重装";
            var summary =
                $"本体导入成功（{kind}）：{result.CurrentVersion} → {result.NewVersion}\n" +
                $"覆盖 {result.ReplacedFiles} 个文件" +
                "。\n" +
                $"旧文件已备份到：{result.BackupDir}";

            if (result.Notes.Count > 0)
                summary += "\n\n" + string.Join("\n", result.Notes.Take(5).Select(n => "· " + n));

            GameProgressPanel.Visibility = Visibility.Collapsed;
            ConfirmDialog.ShowInfo(this, "本体导入完成", summary, success: true);

            GameHint.Text = $"{kind}完成：{result.CurrentVersion} → {result.NewVersion}，旧文件已备份。";
            HintBar.Text = GameHint.Text;
            Refresh();
            RefreshGamePage();
        }
        catch (Exception ex)
        {
            Log.Write("导入本体异常: " + ex);
            GameHint.Text = "导入失败：" + ex.Message;
            HintBar.Text = GameHint.Text;
            ShowErrorAnalysisSafe(this, new[]
            {
                new ErrorAnalysisItem
                {
                    Name = "游戏本体",
                    Analysis = ImportErrorAnalyzer.Analyze("导入失败：" + ex.Message, "游戏本体")
                }
            }, "本体导入失败", "导入失败：" + ex.Message);
        }
        finally
        {
            GameProgressPanel.Visibility = Visibility.Collapsed;
            GameProgressBar.IsIndeterminate = false;
            SetBusy(false);
        }
    }

    // ===== 1.3.0 · 高级：参数透传 / 内置日志 / 本地清单比对 =====

    private void BtnSaveExtraArgs_Click(object sender, RoutedEventArgs e)
    {
        _cfg.ExtraArguments = ExtraArgsBox.Text ?? "";
        ConfigService.Save(_cfg);
        var parsed = LaunchArguments.Parse(_cfg.ExtraArguments);
        ExtraArgsHint.Text = parsed.Count == 0
            ? "已清空，游戏按默认参数启动。"
            : $"已保存 {parsed.Count} 个参数，下次启动生效。";
        HintBar.Text = ExtraArgsHint.Text;
    }

    private void BtnSaveLaunchCommand_Click(object sender, RoutedEventArgs e)
    {
        _cfg.LaunchCommand = (LaunchCommandBox.Text ?? "").Trim();
        ConfigService.Save(_cfg);
        LaunchCommandHint.Text = string.IsNullOrEmpty(_cfg.LaunchCommand)
            ? "已清空，启动游戏时不调用任何命令。"
            : "已保存，下次启动游戏时并行执行该命令。";
        HintBar.Text = LaunchCommandHint.Text;
    }

    // ===== 内存分配（自动 / 手动）=====

    private void LoadMemoryControls()
    {
        foreach (var obj in MemoryModeCombo.Items)
            if (obj is ComboBoxItem item && item.Tag is string tag && tag == _cfg.MemoryMode)
            { MemoryModeCombo.SelectedItem = item; break; }
        if (MemoryModeCombo.SelectedItem == null) MemoryModeCombo.SelectedIndex = 0;

        bool manual = _cfg.MemoryMode == "manual";
        ManualMemoryPanel.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;
        if (!manual) return;

        bool matched = false;
        foreach (var obj in MemoryPresetCombo.Items)
        {
            if (obj is ComboBoxItem item && item.Tag is string tag
                && int.TryParse(tag, out var mb) && mb == _cfg.MemoryLimitMb)
            { MemoryPresetCombo.SelectedItem = item; matched = true; break; }
        }
        if (!matched)
        {
            foreach (var obj in MemoryPresetCombo.Items)
                if (obj is ComboBoxItem item && item.Tag as string == "custom")
                { MemoryPresetCombo.SelectedItem = item; break; }
            CustomMemoryPanel.Visibility = Visibility.Visible;
            MemoryLimitBox.Text = _cfg.MemoryLimitMb > 0 ? _cfg.MemoryLimitMb.ToString() : "";
        }
        UpdateMemoryGbHint();
    }

    private void MemoryModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var tag = (MemoryModeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";
        _cfg.MemoryMode = tag;
        ConfigService.Save(_cfg);
        bool manual = tag == "manual";
        ManualMemoryPanel.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;
        MemoryHint.Text = manual
            ? "下次启动游戏时，游戏进程会被限制在这个上限内；超过上限系统会拦截分配（可能表现为闪退）。"
            : "当前为自动模式，内存由系统和游戏自行管理。";
        HintBar.Text = manual ? "内存模式：手动（下次启动生效）。" : "内存模式：自动。";
    }

    private void MemoryPresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var tag = (MemoryPresetCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "4096";
        if (tag == "custom")
        {
            CustomMemoryPanel.Visibility = Visibility.Visible;
            MemoryLimitBox.Focus();
            return;
        }
        CustomMemoryPanel.Visibility = Visibility.Collapsed;
        if (int.TryParse(tag, out var mb) && mb > 0)
        {
            _cfg.MemoryLimitMb = mb;
            ConfigService.Save(_cfg);
            UpdateMemoryGbHint();
            MemoryHint.Text = $"已设为 {mb} MB（≈ {GbText(mb)}）。下次启动生效。";
            HintBar.Text = MemoryHint.Text;
        }
    }

    private void MemoryLimitBox_PreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
        => e.Handled = !e.Text.All(char.IsDigit);

    private void MemoryLimitBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (!int.TryParse(MemoryLimitBox.Text, out var mb) || mb <= 0)
        {
            MemoryGbHint.Text = "请输入大于 0 的整数（MB）。";
            MemoryHint.Text = "自定义值无效，未保存。";
            return;
        }
        _cfg.MemoryLimitMb = mb;
        ConfigService.Save(_cfg);
        UpdateMemoryGbHint();
        MemoryHint.Text = $"已保存自定义上限 {mb} MB（≈ {GbText(mb)}）。下次启动生效。";
        HintBar.Text = MemoryHint.Text;
    }

    private void UpdateMemoryGbHint()
        => MemoryGbHint.Text = _cfg.MemoryLimitMb > 0 ? $"≈ {GbText(_cfg.MemoryLimitMb)}" : "";

    private static string GbText(int mb)
        => mb % 1024 == 0 ? $"{mb / 1024} GB" : $"{(mb / 1024.0):0.##} GB";

    private string LogSourceKey =>
        (LogSourceCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "godot";

    private static string GameLogDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SlayTheSpire2", "logs");

    private void LogSourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        RefreshLogView();
    }

    private void RefreshLogView()
    {
        try
        {
            var key = LogSourceKey;
            string source;
            string[] lines;
            if (key == "crash")
            {
                source = GameLogDir;
                var crashes = LogViewer.FindCrashLogs(source);
                lines = LogViewer.RenderCrashList(crashes)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            }
            else
            {
                source = key == "launcher" ? Paths.LogPath : ModLoadLog.LogPath;
                lines = LogViewer.ReadTail(source);
            }
            LogViewBox.Text = LogViewer.Render(lines, LogKeywordBox.Text);
            LogViewHint.Text = $"来源：{source}　·　读取 {lines.Length} 行" +
                               (string.IsNullOrWhiteSpace(LogKeywordBox.Text)
                                   ? ""
                                   : $"　·　关键字「{LogKeywordBox.Text.Trim()}」");
        }
        catch (Exception ex)
        {
            LogViewBox.Text = "读取日志失败：" + ex.Message;
        }
    }

    private void BtnRefreshLog_Click(object sender, RoutedEventArgs e) => RefreshLogView();

    private void BtnCopyLog_Click(object sender, RoutedEventArgs e)
    {
        var text = LogViewBox.Text ?? "";
        if (text.Length == 0)
        {
            HintBar.Text = "当前没有可复制的日志内容。";
            return;
        }
        try
        {
            // 剪贴板偶尔被其它程序占用，重试几次再报错
            for (int i = 0; ; i++)
            {
                try { Clipboard.SetText(text); break; }
                catch (Exception) when (i < 2) { System.Threading.Thread.Sleep(50); }
            }
            int lines = text.Split('\n').Length;
            HintBar.Text = $"已复制 {lines} 行日志内容到剪贴板。";
        }
        catch (Exception ex)
        {
            Log.Write("复制日志失败: " + ex.Message);
            HintBar.Text = "复制失败：" + ex.Message;
        }
    }

    private void BtnOpenLogExternal_Click(object sender, RoutedEventArgs e)
    {
        var key = LogSourceKey;
        if (key == "crash") { OpenPath(GameLogDir, false); return; }
        OpenPath(key == "launcher" ? Paths.LogPath : ModLoadLog.LogPath, true);
    }

    private void BtnCompareJson_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择本地 Mod 清单 JSON",
            Filter = "JSON 清单|*.json|所有文件|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) != true) return;
        RunCatalogCompare(LocalModCatalog.ReadCatalogFile(dlg.FileName), dlg.FileName);
    }

    private void BtnCompareFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "选择本地 Mod 目录（里面是一层 Mod 文件夹）",
            Multiselect = false
        };
        if (dlg.ShowDialog(this) != true) return;
        RunCatalogCompare(LocalModCatalog.ScanDirectory(dlg.FolderName), dlg.FolderName);
    }

    private void RunCatalogCompare(List<CatalogEntry> reference, string source)
    {
        if (reference.Count == 0)
        {
            CatalogViewBox.Text = $"参考来源里没有读到任何 Mod：{source}\n\n" +
                                  "目录应是一层 Mod 文件夹；JSON 应是数组或含 mods 数组的对象。";
            HintBar.Text = "本地比对：参考来源为空。";
            return;
        }
        var installed = ModScanner.Scan();
        var diffs = LocalModCatalog.Compare(installed, reference);
        CatalogViewBox.Text = LocalModCatalog.Render(diffs, source);
        int changed = diffs.Count(d => d.Kind == CatalogDiffKind.VersionChanged);
        HintBar.Text = $"本地比对完成：{diffs.Count} 项，其中版本不同 {changed} 项（只读，未改动任何文件）。";
    }

    // ===== 右键菜单 =====

    private static MenuItem MakeMenuItem(string header, Action onClick, string? iconKey = null,
        bool enabled = true, Brush? foreground = null)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled };
        if (foreground != null) mi.Foreground = foreground;
        if (!string.IsNullOrEmpty(iconKey) && Application.Current.TryFindResource(iconKey) is Geometry geo)
        {
            var path = new System.Windows.Shapes.Path
            {
                Data = geo,
                Width = 14,
                Height = 14,
                Stretch = Stretch.Uniform,
                StrokeThickness = 1.2,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            path.SetBinding(System.Windows.Shapes.Path.StrokeProperty,
                new System.Windows.Data.Binding("Foreground")
                {
                    RelativeSource = new System.Windows.Data.RelativeSource(
                        System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(MenuItem), 1)
                });
            mi.Icon = path;
        }
        mi.Click += (_, _) => onClick();
        return mi;
    }

    private static void ShowContextMenu(FrameworkElement target, ContextMenu menu, ContextMenuEventArgs e)
    {
        e.Handled = true;
        menu.PlacementTarget = target;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    /// <summary>开始页两个启动卡片的右键菜单：启动方式 + 常用目录/日志入口。</summary>
    private void StartCard_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        bool canLaunch = !_busy && !GameRunningNow;
        var menu = new ContextMenu();
        menu.Items.Add(MakeMenuItem("原版运行", () => LaunchGame(false), "IpPlay", canLaunch));
        menu.Items.Add(MakeMenuItem("加 Mod 运行", () => LaunchGame(true), "IpPlay", canLaunch));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeMenuItem("打开游戏目录", () => OpenPath(Paths.Root, false), "IpFolder"));
        menu.Items.Add(MakeMenuItem("打开 mods 目录", () =>
        {
            Paths.EnsureDirs();
            OpenPath(Paths.ModsDir, false);
        }, "IpFolder"));
        menu.Items.Add(MakeMenuItem("打开启动器日志", () =>
        {
            if (!File.Exists(Paths.LogPath)) Log.Write("（日志已创建）");
            OpenPath(Paths.LogPath, true);
        }, "IpInfo"));
        ShowContextMenu(fe, menu, e);
    }

    /// <summary>Mod 管理列表里右键某个 Mod 的菜单。</summary>
    private void ModRow_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not ModItem item) return;
        var menu = new ContextMenu();
        menu.Items.Add(MakeMenuItem(item.IsEnabled ? "禁用" : "启用",
            () => ToggleModEnabled(item, !item.IsEnabled),
            item.IsEnabled ? "IpClose" : "IpCheck"));
        menu.Items.Add(MakeMenuItem("检查更新", () => _ = CheckModUpdateAsync(item), "IpDownload", !_busy));
        menu.Items.Add(MakeMenuItem("重命名", () => RenameMod(item), "IpEdit"));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeMenuItem("上移", () => MoveModItem(item, -1), "IpUp"));
        menu.Items.Add(MakeMenuItem("下移", () => MoveModItem(item, 1), "IpDown"));
        menu.Items.Add(MakeMenuItem("打开所在目录", () => OpenModFolder(item), "IpFolder"));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeMenuItem("删除", () => DeleteMod(item), "IpDelete", true, (Brush)FindResource("Danger")));
        ShowContextMenu(fe, menu, e);
    }

    private void OpenModFolder(ModItem item)
    {
        var dir = item.SourceDir;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            HintBar.Text = "找不到该 Mod 的目录。";
            return;
        }
        OpenPath(dir, false);
    }

    /// <summary>Mod 下载页右键卡片的菜单。</summary>
    private void DownloadCard_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not ModCardItem card) return;
        bool hasUrl = !string.IsNullOrWhiteSpace(card.DetailUrl);
        var menu = new ContextMenu();
        menu.Items.Add(MakeMenuItem("查看详情", () => ShowModDetail(card), "IpInfo"));
        menu.Items.Add(MakeMenuItem("下载", () => EnqueueModDownload(card), "IpDownload"));
        menu.Items.Add(MakeMenuItem("在原站查看", () => OpenUrl(card.DetailUrl), "IpRight", hasUrl));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeMenuItem("复制 Mod 名称",
            () => CopyToClipboard(card.Name, $"已复制 Mod 名称：「{card.Name}」。"), "IpCopy"));
        menu.Items.Add(MakeMenuItem("复制原站链接",
            () => CopyToClipboard(card.DetailUrl, "已复制原站链接。"), "IpCopy", hasUrl));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeMenuItem("不再展示", () => HideDownloadCard(card), "IpClose", true, (Brush)FindResource("Danger")));
        ShowContextMenu(fe, menu, e);
    }

    private void CopyToClipboard(string text, string okMessage)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            HintBar.Text = "没有可复制的内容。";
            return;
        }
        try
        {
            for (int i = 0; ; i++)
            {
                try { Clipboard.SetText(text); break; }
                catch (Exception) when (i < 2) { System.Threading.Thread.Sleep(50); }
            }
            HintBar.Text = okMessage;
        }
        catch (Exception ex)
        {
            Log.Write("复制失败: " + ex.Message);
            HintBar.Text = "复制失败：" + ex.Message;
        }
    }

    // ===== 下载页：不再展示 / 恢复已隐藏 =====

    private static string HiddenCardKey(ModCardItem c) => $"{(int)c.Source}|{c.Id}";

    private void UpdateHiddenModsButton()
    {
        int n = _cfg.HiddenDownloadMods?.Count ?? 0;
        if (BtnRestoreHidden == null) return;
        BtnRestoreHidden.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnRestoreHidden.Content = $"恢复已隐藏（{n}）";
    }

    private void HideDownloadCard(ModCardItem card)
    {
        _cfg.HiddenDownloadMods ??= new List<string>();
        var key = HiddenCardKey(card);
        if (!_cfg.HiddenDownloadMods.Contains(key))
        {
            _cfg.HiddenDownloadMods.Add(key);
            ConfigService.Save(_cfg);
        }
        _downloadCards.Remove(card);
        if (ReferenceEquals(_currentDetailCard, card))
        {
            _currentDetailCard = null;
            _currentDetail = null;
            ModDetailPanel.Visibility = Visibility.Collapsed;
        }
        if (_downloadCards.Count == 0)
        {
            DownloadHint.Visibility = Visibility.Visible;
            DownloadHint.Text = "本页 Mod 已全部被「不再展示」隐藏，可点左下角「恢复已隐藏」重新显示。";
        }
        UpdateHiddenModsButton();
        HintBar.Text = $"已不再展示「{card.Name}」，可点左下角「恢复已隐藏」重新显示。";
    }

    private void BtnRestoreHidden_Click(object sender, RoutedEventArgs e)
    {
        int n = _cfg.HiddenDownloadMods?.Count ?? 0;
        if (n == 0)
        {
            HintBar.Text = "当前没有被隐藏的 Mod。";
            return;
        }
        _cfg.HiddenDownloadMods!.Clear();
        ConfigService.Save(_cfg);
        UpdateHiddenModsButton();
        HintBar.Text = $"已恢复 {n} 个被隐藏的 Mod。";
        _ = LoadDownloadsAsync();
    }

    // ===== 关于页 =====

    private bool _checkingLauncherUpdate;
    private bool _startupUpdateChecked;

    /// <summary>启动时后台检查更新：不是最新版本弹窗提示，可勾选「不再显示此提示」。</summary>
    private async Task CheckUpdateOnStartupAsync()
    {
        if (_startupUpdateChecked) return;
        _startupUpdateChecked = true;
        if (_cfg.SkipStartupUpdatePrompt) return;
        try
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            var cur = v is null ? "" : $"{v.Major}.{v.Minor}.{v.Build}";
            var r = await LauncherUpdateService.CheckAsync(cur);
            if (!r.Ok || !r.HasUpdate) return;
            if (!IsLoaded) return;

            bool dontAsk;
            var go = ConfirmDialog.ShowWithDontAsk(this, "发现新版本",
                $"发现新版本 v{r.LatestVersion}（当前 v{r.CurrentVersion}）。\n\n" +
                "是否立即从 GitHub 下载最新版安装包并启动安装向导？\n\n" +
                "下载完成后会自动启动安装向导并退出当前启动器，Mod、游戏本体与配置不受影响。",
                "立即更新", "稍后", "不再显示此提示", out dontAsk);
            if (dontAsk)
            {
                _cfg.SkipStartupUpdatePrompt = true;
                ConfigService.Save(_cfg);
            }
            if (!go) return;

            int lastPct = -1;
            var (ok, msg) = await DownloadAndLaunchInstallerAsync(r, p =>
            {
                int pct = (int)Math.Round(p * 100);
                if (pct == lastPct) return;
                lastPct = pct;
                ShowToast($"正在下载更新包 {pct}%…", ToastKind.Info, animate: pct == 0);
            });
            if (!ok) ConfirmDialog.ShowInfo(this, "更新失败", msg, success: false);
        }
        catch (Exception ex)
        {
            Log.Write("启动时检查更新失败: " + ex.Message);
        }
    }

    /// <summary>下载更新安装包并启动安装向导；成功后退出当前启动器。</summary>
    private async Task<(bool Ok, string Message)> DownloadAndLaunchInstallerAsync(
        LauncherUpdateResult r, Action<double>? onProgress)
    {
        if (string.IsNullOrWhiteSpace(r.InstallerUrl))
            return (false, "GitHub Release 里没有找到可自动下载的安装包（Setup.exe）。\n\n请到 Release 页面手动下载。");

        var dl = await LauncherUpdateService.DownloadInstallerAsync(
            r, new Progress<double>(p => onProgress?.Invoke(p)));
        if (!dl.Ok) return (false, dl.Message);

        try
        {
            var dir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            Process.Start(new ProcessStartInfo(dl.FilePath)
            {
                WorkingDirectory = Path.GetDirectoryName(dl.FilePath) ?? "",
                UseShellExecute = true,
                Arguments = $"--dir \"{dir}\""
            });
        }
        catch (Exception ex)
        {
            return (false, $"更新包已下载到：\n{dl.FilePath}\n\n但启动安装向导失败：{ex.Message}");
        }

        // 退出当前启动器释放 Sts2Launcher.exe 占用，安装向导才能覆盖旧版程序文件
        await Task.Delay(350);
        Application.Current.Shutdown();
        return (true, "更新包已下载，正在启动安装向导…");
    }

    /// <summary>关于页里的链接按钮（作者主页 / 开源项目 / 站点），地址放在按钮的 Tag 上。</summary>
    private void BtnOpenAboutLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string url && !string.IsNullOrWhiteSpace(url))
            OpenUrl(url);
    }

    private void BtnOpenRelease_Click(object sender, RoutedEventArgs e)
    {
        var url = (sender as FrameworkElement)?.Tag as string;
        OpenUrl(string.IsNullOrWhiteSpace(url) ? LauncherUpdateService.ReleasesUrl : url);
    }

    /// <summary>检查启动器自身更新：请求 GitHub Releases 最新版本并与当前版本比较；有新版本可一键下载安装。</summary>
    private async void BtnCheckLauncherUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_checkingLauncherUpdate) return;
        _checkingLauncherUpdate = true;
        BtnCheckLauncherUpdate.IsEnabled = false;
        BtnOpenRelease.Visibility = Visibility.Collapsed;
        AboutUpdateStatus.Foreground = (Brush)FindResource("SubText");
        AboutUpdateStatus.Text = "正在检查更新…";
        try
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            var cur = v is null ? "" : $"{v.Major}.{v.Minor}.{v.Build}";
            var r = await LauncherUpdateService.CheckAsync(cur);
            AboutUpdateStatus.Text = r.Message;
            HintBar.Text = r.Message;

            if (!r.Ok)
            {
                AboutUpdateStatus.Foreground = (Brush)FindResource("Warn");
                return;
            }
            if (!r.HasUpdate) return;

            AboutUpdateStatus.Foreground = ThemePalette.AccentBrush;
            BtnOpenRelease.Tag = r.ReleaseUrl;
            BtnOpenRelease.Visibility = Visibility.Visible;

            var go = ConfirmDialog.Show(this, "发现新版本",
                $"发现新版本 v{r.LatestVersion}（当前 v{r.CurrentVersion}）。\n\n" +
                "是否立即从 GitHub 下载最新版安装包并启动安装向导？\n\n" +
                "下载完成后会自动启动安装向导并退出当前启动器，以便覆盖旧版程序文件；Mod、游戏本体与配置不受影响。",
                "立即更新");
            if (!go)
            {
                AboutUpdateStatus.Text = $"发现新版本 v{r.LatestVersion}（当前 v{r.CurrentVersion}），可稍后点「检查更新」或「前往下载」。";
                return;
            }

            AboutUpdateStatus.Foreground = (Brush)FindResource("SubText");
            AboutUpdateStatus.Text = "正在下载更新包 0%…";
            BtnOpenRelease.IsEnabled = false;
            var (ok, msg) = await DownloadAndLaunchInstallerAsync(r, p =>
                AboutUpdateStatus.Text = $"正在下载更新包 {Math.Round(p * 100)}%…");
            if (!ok)
            {
                AboutUpdateStatus.Foreground = (Brush)FindResource("Warn");
                AboutUpdateStatus.Text = msg;
                HintBar.Text = msg;
                ConfirmDialog.ShowInfo(this, "更新失败", msg, success: false);
            }
        }
        finally
        {
            BtnCheckLauncherUpdate.IsEnabled = true;
            BtnOpenRelease.IsEnabled = true;
            _checkingLauncherUpdate = false;
        }
    }

    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            Log.Write("打开链接失败: " + ex.Message);
            HintBar.Text = "无法打开链接：" + ex.Message;
        }
    }
}
