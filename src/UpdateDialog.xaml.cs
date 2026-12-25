using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Sts2Launcher.Services;

namespace Sts2Launcher;

/// <summary>
/// 「发现新版本」弹窗：显示本地版本与站点版本，并可直接在弹窗里下载安装，
/// 不用跳到站点详情页。下载与安装的具体动作由调用方以委托传入（复用下载页那套流程）。
/// </summary>
public partial class UpdateDialog : Window
{
    private readonly Func<IProgress<string>, Task<string?>> _install;
    private readonly string _detailUrl;
    private bool _busy;

    /// <summary>true = 已经下载并安装完成。</summary>
    public bool Installed { get; private set; }

    private UpdateDialog(Func<IProgress<string>, Task<string?>> install, string detailUrl)
    {
        InitializeComponent();
        _install = install;
        _detailUrl = detailUrl ?? "";
    }

    /// <summary>
    /// 显示更新弹窗。install 返回 null 表示安装成功，返回字符串表示失败原因。
    /// 返回 true 表示用户点了「直接下载」并安装成功。
    /// </summary>
    public static bool Show(Window? owner, UpdateCheckResult r, Func<IProgress<string>, Task<string?>> install)
    {
        var d = new UpdateDialog(install, r.DetailUrl) { Owner = owner };
        d.HeadText.Text = r.Undetermined
            ? $"「{r.ModName}」的站点版本无法判断"
            : $"「{r.ModName}」有新版本";
        d.LocalText.Text = r.LocalVersionText;
        d.RemoteLabelText.Text = r.RemoteLabel;
        d.RemoteText.Text = r.RemoteVersionText;
        d.SiteText.Text = $"来源：{r.SiteName}　·　{r.SiteNote}";
        d.BtnDownload.Content = r.Undetermined ? "下载最新" : "直接下载";
        d.BtnOriginal.IsEnabled = !string.IsNullOrWhiteSpace(d._detailUrl);
        var shown = d.ShowDialog();
        return shown == true && d.Installed;
    }

    /// <summary>在浏览器打开源站页面：补给站这条线跳的是 Steam 创意工坊（站点详情页「在源站查看」同一个地址）。</summary>
    private void BtnOriginal_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_detailUrl)) return;
        try
        {
            Process.Start(new ProcessStartInfo(_detailUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Visibility = Visibility.Visible;
            StatusText.Foreground = (Brush)FindResource("Warn");
            StatusText.Text = "打开源站失败：" + ex.Message;
        }
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return; // 下载中不让关，避免任务被中断后状态不明
        DialogResult = false;
        Close();
    }

    private void BtnLater_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        DialogResult = false;
        Close();
    }

    private async void BtnDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        BtnDownload.IsEnabled = false;
        BtnLater.IsEnabled = false;
        BtnClose.IsEnabled = false;
        StatusText.Visibility = Visibility.Visible;
        StatusText.Foreground = (Brush)FindResource("SubText");
        StatusText.Text = "准备下载…";

        var progress = new Progress<string>(s => StatusText.Text = s);
        string? error;
        try
        {
            error = await _install(progress);
        }
        catch (Exception ex)
        {
            error = "下载失败：" + ex.Message;
        }

        if (error == null)
        {
            Installed = true;
            DialogResult = true;
            Close();
            return;
        }

        StatusText.Foreground = (Brush)FindResource("Warn");
        StatusText.Text = error;
        _busy = false;
        BtnDownload.IsEnabled = true;
        BtnLater.IsEnabled = true;
        BtnClose.IsEnabled = true;
    }
}
