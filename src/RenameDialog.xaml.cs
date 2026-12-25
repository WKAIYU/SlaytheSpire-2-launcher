using System.Windows;
using System.Windows.Input;

namespace Sts2Launcher;

/// <summary>重命名结果：取消 / 保存新名字 / 恢复默认（清掉别名）。</summary>
public enum RenameOutcome
{
    Cancel,
    Save,
    Reset
}

/// <summary>
/// Mod 改名弹窗：与启动器同款样式（∇ 标题栏 + 圆角 + 阴影），
/// 只改启动器里显示的名字，不碰 Mod 目录名、清单和游戏文件。
/// </summary>
public partial class RenameDialog : Window
{
    public RenameOutcome Outcome { get; private set; } = RenameOutcome.Cancel;
    public string NewName { get; private set; } = "";

    public RenameDialog()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    /// <summary>
    /// 显示改名弹窗。originalName = 清单原名（只用于展示），currentName = 当前显示名（预填）。
    /// </summary>
    public static RenameOutcome Show(Window? owner, string originalName, string currentName, out string newName)
    {
        var d = new RenameDialog { Owner = owner };
        var original = (originalName ?? "").Trim();
        d.OriginalText.Text = original.Length == 0 ? "清单里没有名字" : "原名：" + original;
        d.NameBox.Text = (currentName ?? "").Trim();

        var shown = d.ShowDialog();
        newName = d.NewName;
        return shown == true ? d.Outcome : RenameOutcome.Cancel;
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            HintText.Text = "名字不能为空。想回到自动识别的名字，请点左下角「恢复默认名称」。";
            HintText.Visibility = Visibility.Visible;
            NameBox.Focus();
            return;
        }

        NewName = name;
        Outcome = RenameOutcome.Save;
        DialogResult = true;
        Close();
    }

    private void BtnReset_Click(object sender, RoutedEventArgs e)
    {
        NewName = "";
        Outcome = RenameOutcome.Reset;
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        Outcome = RenameOutcome.Cancel;
        DialogResult = false;
        Close();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        Outcome = RenameOutcome.Cancel;
        DialogResult = false;
        Close();
    }
}
