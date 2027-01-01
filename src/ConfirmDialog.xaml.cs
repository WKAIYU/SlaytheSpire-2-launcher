using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Sts2Launcher;

/// <summary>
/// 与启动器同款的自定义确认弹窗（∇ 标题栏 + 浅色卡片 + 危险操作红按钮），
/// 替代系统 MessageBox，避免风格割裂。
/// </summary>
public partial class ConfirmDialog : Window
{
    public bool Result { get; private set; }

    /// <summary>弹窗里的「不再显示」勾选框状态。</summary>
    public bool DontAskAgain => ChkDontAsk.IsChecked == true;

    public ConfirmDialog()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 显示一个确认弹窗。返回 true=确定，false=取消/关闭。
    /// okText 可自定义确认按钮文案（如「确定删除」）。
    /// </summary>
    public static bool Show(Window? owner, string title, string message, string okText = "确定")
    {
        var d = new ConfirmDialog { Owner = owner };
        d.Title = title;
        d.TitleText.Text = title;
        d.MessageText.Text = message;
        d.BtnOk.Content = okText;
        var shown = d.ShowDialog();
        return shown == true && d.Result;
    }

    /// <summary>
    /// 带「不再显示」勾选框的确认弹窗（启动时检查更新提示用）。
    /// 返回 true=点了确认按钮；dontAsk 返回勾选框状态（无论点确认还是取消）。
    /// </summary>
    public static bool ShowWithDontAsk(Window? owner, string title, string message,
        string okText, string cancelText, string dontAskText, out bool dontAsk)
    {
        var d = new ConfirmDialog { Owner = owner };
        d.Title = title;
        d.TitleText.Text = title;
        d.MessageText.Text = message;
        d.MessageText.MaxWidth = 360;
        d.Width = 440;
        d.BtnOk.Content = okText;
        d.BtnOk.Style = (Style)d.FindResource("PrimaryButton");
        d.BtnOk.Width = 96;
        d.BtnCancel.Content = cancelText;
        d.ChkDontAsk.Content = dontAskText;
        d.ChkDontAsk.Visibility = Visibility.Visible;
        d.IconPath.Data = (Geometry)d.FindResource("IpDownload");
        d.IconPath.Stroke = ThemePalette.AccentBrush;

        var shown = d.ShowDialog();
        dontAsk = d.DontAskAgain;
        return shown == true && d.Result;
    }

    /// <summary>
    /// 显示一个「信息/成功」弹窗：绿色对勾 + 单个「知道了」按钮，用于导入成功等提示，
    /// 替代系统 MessageBox 以免风格割裂。返回 void（无选择）。
    /// </summary>
    public static void ShowInfo(Window? owner, string title, string message, bool success = true)
    {
        var d = new ConfirmDialog { Owner = owner };
        d.Title = title;
        d.TitleText.Text = title;
        d.MessageText.Text = message;
        d.MessageText.MaxWidth = 360;
        d.Width = 440;

        // 隐藏取消，确定改为主题色主按钮
        d.BtnCancel.Visibility = Visibility.Collapsed;
        d.BtnOk.Content = "知道了";
        d.BtnOk.Style = (Style)d.FindResource("PrimaryButton");
        d.BtnOk.Width = 100;

        if (success)
        {
            // 对勾图标 + 绿色
            d.IconPath.Data = (Geometry)d.FindResource("IpCheck");
            d.IconPath.Stroke = new SolidColorBrush(Color.FromRgb(0x2E, 0x9E, 0x5B));
            d.IconPath.StrokeThickness = 4;
        }
        else
        {
            // 感叹号/信息图标
            d.IconPath.Data = (Geometry)d.FindResource("IpCaution");
            d.IconPath.Stroke = (Brush)d.FindResource("Warn");
        }
        d.ShowDialog();
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        Result = false;
        DialogResult = false;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        Result = false;
        DialogResult = false;
        Close();
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        Result = true;
        DialogResult = true;
        Close();
    }
}
