namespace Sts2Launcher.Models;

/// <summary>Mod 加载诊断的一行（成功 / 失败 / 跳过）。</summary>
public sealed class DiagRow
{
    public string Tag { get; set; } = "";
    public string Content { get; set; } = "";
    public string Detail { get; set; } = "";
    public System.Windows.Media.Brush TagBrush { get; set; } = System.Windows.Media.Brushes.Gray;
}
