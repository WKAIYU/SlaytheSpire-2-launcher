using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Sts2Launcher.Services;

namespace Sts2Launcher;

/// <summary>单条需要分析展示的导入问题（带名称与结构化分析）。</summary>
public sealed class ErrorAnalysisItem
{
    /// <summary>出问题条目的名称（如 Mod 目录名、或「游戏本体」），可空。</summary>
    public string Name { get; init; } = "";

    /// <summary>该条目的结构化分析结果。</summary>
    public ErrorAnalysis Analysis { get; init; } = new();

    /// <summary>名称非空时才显示。</summary>
    public Visibility HasName => string.IsNullOrWhiteSpace(Name) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>按是否错误切换图标 / 文字颜色。</summary>
    public Brush SeverityBrush =>
        Analysis.IsError ? (Brush)new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F))
                        : (Brush)new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32));
}

/// <summary>
/// 与启动器同款的自定义「错误分析」弹窗（∇ 标题栏 + 浅色卡片），
/// 把导入失败 / 警告的原因与建议结构化地展示出来，并可一键复制全部错误详情。
/// </summary>
public partial class ErrorAnalysisDialog : Window
{
    public ErrorAnalysisDialog()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 显示错误分析弹窗。items 可为多条（如多个 Mod 各自失败）。
    /// 标题按是否含真实错误自动区分。
    /// </summary>
    public static void Show(Window? owner, IReadOnlyList<ErrorAnalysisItem> items)
    {
        if (items == null || items.Count == 0) return;
        var d = new ErrorAnalysisDialog { Owner = owner };
        var anyError = items.Any(i => i.Analysis.IsError);
        d.TitleText.Text = anyError ? "导入失败 · 自动分析" : "导入提示";
        d.Title = d.TitleText.Text;
        d.ItemsHost.ItemsSource = items;
        d.ShowDialog();
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void BtnOk_Click(object sender, RoutedEventArgs e) => Close();

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        foreach (var i in ItemsHost.Items.OfType<ErrorAnalysisItem>())
        {
            if (!string.IsNullOrWhiteSpace(i.Name)) sb.AppendLine("【" + i.Name + "】");
            sb.AppendLine("原因：" + i.Analysis.Cause);
            foreach (var s in i.Analysis.Suggestions) sb.AppendLine("  · " + s);
            sb.AppendLine("原始：" + i.Analysis.RawMessage);
            sb.AppendLine();
        }
        try
        {
            Clipboard.SetText(sb.ToString());
            BtnCopy.Content = "已复制 ✓";
        }
        catch { /* 剪贴板不可用时静默忽略 */ }
    }
}
