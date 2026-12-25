using System.Windows;
using System.Windows.Input;

namespace Sts2Launcher;

/// <summary>
/// 首次运行引导窗：告诉用户「该点哪个、Mod 放哪、出问题看哪」，并提供一键创建桌面快捷方式。
/// 只弹一次，由 LauncherConfig.WelcomeShown 控制。
/// </summary>
public partial class WelcomeDialog : Window
{
    public bool CreateShortcutRequested { get; private set; }

    public WelcomeDialog()
    {
        InitializeComponent();
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void BtnGotIt_Click(object sender, RoutedEventArgs e) => Close();

    private void BtnCreate_Click(object sender, RoutedEventArgs e)
    {
        CreateShortcutRequested = true;
        Close();
    }
}
