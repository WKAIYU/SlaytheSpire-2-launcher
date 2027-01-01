using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;

namespace Sts2Launcher;

/// <summary>
/// 下载页选择 Nexus 线路但还没填 API Key 时的引导弹窗：
/// 说明在哪里获取 Key、提供打开 API Keys 页面的按钮，输入后保存并继续加载。
/// </summary>
public partial class NexusKeyDialog : Window
{
    public string Key { get; private set; } = "";

    public NexusKeyDialog()
    {
        InitializeComponent();
        Loaded += (_, _) => KeyBox.Focus();
    }

    /// <summary>显示填写窗口。返回填好的 Key；取消或关闭返回 null。</summary>
    public static string? Show(Window? owner, string current = "")
    {
        var d = new NexusKeyDialog { Owner = owner };
        if (!string.IsNullOrWhiteSpace(current)) d.KeyBox.Password = current.Trim();
        var ok = d.ShowDialog();
        return ok == true && !string.IsNullOrWhiteSpace(d.Key) ? d.Key : null;
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    /// <summary>Nexus API Keys 页面地址（设置页里管理 API Key 的页面）。</summary>
    public const string ApiKeysUrl = "https://www.nexusmods.com/settings/api-keys";

    private void BtnOpenKeys_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(ApiKeysUrl)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            HintText.Text = "无法打开浏览器：" + ex.Message;
            HintText.Visibility = Visibility.Visible;
        }
    }

    private void KeyBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            BtnOk_Click(sender, e);
            e.Handled = true;
        }
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Password.Trim();
        if (key.Length == 0)
        {
            HintText.Text = "请先粘贴 Nexus API Key，或点上方「打开 API Keys 页面」获取。";
            HintText.Visibility = Visibility.Visible;
            KeyBox.Focus();
            return;
        }
        Key = key;
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
