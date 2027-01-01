using System.Threading;
using System.Windows.Media;
using System.Windows;
using Sts2Launcher.Models;
using Sts2Launcher.Services;

namespace Sts2Launcher;

public partial class App : Application
{
    private static Mutex? _mutex;

    /// <summary>启动期路径自检结果；为空表示正常。由 MainWindow 显示到状态条。</summary>
    public static string? StartupWarning { get; private set; }


    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 本机有 Kook / 动态壁纸等 overlay 注入 DWM，会打崩 WPF 的 D3D 渲染线程
        // （症状：整个窗口显示一块无意义纯色）。启动器界面简单，直接走软件渲染，
        // 彻底绕开显卡驱动与注入层，稳定且完全够用。
        RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        _mutex = new Mutex(true, @"Local\Sts2Launcher_SingleInstance_2868840", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("启动器已经在运行了。", "StS2 启动器",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // 后台线程 / 线程池里的异常不会走 DispatcherUnhandledException，
        // 在 .NET 10 里会直接把进程 fail-fast 掉（WER 里是 0xc0000409 + KERNEL32）。
        // 这两个钩子至少把堆栈写进 launcher.log，方便定位。
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Write("AppDomain 未处理异常: " + args.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Write("任务未观察异常: " + args.Exception);
            args.SetObserved();
        };

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write("UI 未处理异常: " + args.Exception);
            MessageBox.Show("发生了一个错误，详情已写入 launcher.log：\n" + args.Exception.Message,
                "StS2 启动器", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        try
        {
            Paths.EnsureDirs();
            VanillaGuard.SelfHeal();
            // 窗口创建前把静态 brush 设成配置里的主题色（x:Static 会在解析 XAML 时取到同一对象）
            var initCfg = ConfigService.Load();
            ThemePalette.Initialize(initCfg.ThemeAccent,
                initCfg.CustomAccentR, initCfg.CustomAccentG, initCfg.CustomAccentB);
        }
        catch (Exception ex)
        {
            Log.Write("初始化失败: " + ex);
            MessageBox.Show("初始化目录失败，详情见 launcher.log：\n" + ex.Message,
                "StS2 启动器", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // 启动期自检：把「启动器是否和游戏放在一起」提前到窗口打开前暴露（非阻断）
        try
        {
            StartupWarning = StartupCheck.Run();
            if (!string.IsNullOrEmpty(StartupWarning)) Log.Write("启动期路径自检: " + StartupWarning);

            // 游戏目录里有代理 DLL（破解补丁的 winmm.dll 之类）时提示一句：
            // 已经在 NativePreload 里抢注了系统版本，不会再把启动器带崩。
            var proxies = NativePreload.Neutralized;
            if (proxies.Length > 0)
            {
                var note = "检测到游戏目录里的代理 DLL（" + string.Join("、", proxies) +
                           "），已改用系统版本，避免启动器被它带崩；游戏照常用它。";
                Log.Write("代理 DLL 已屏蔽: " + string.Join("、", proxies));
                StartupWarning = string.IsNullOrEmpty(StartupWarning) ? note : StartupWarning + "；" + note;
            }
        }
        catch (Exception ex)
        {
            StartupWarning = "";
            Log.Write("启动期自检异常: " + ex);
        }

        new MainWindow().Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { VanillaGuard.Restore(); } catch { /* 退出时尽力复原 */ }
        base.OnExit(e);
    }
}
