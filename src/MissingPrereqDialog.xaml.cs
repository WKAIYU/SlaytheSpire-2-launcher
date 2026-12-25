using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using Sts2Launcher.Services;

namespace Sts2Launcher;

/// <summary>弹窗结果：一键勾选前置 / 不再提示 / 仅关闭。</summary>
public enum MissingPrereqChoice { Dismiss, Enable, NeverWarn }

public partial class MissingPrereqDialog : Window
{
    public MissingPrereqChoice Choice { get; private set; } = MissingPrereqChoice.Dismiss;

    public MissingPrereqDialog()
    {
        InitializeComponent();
    }

    /// <summary>显示提示。modName 为刚勾选的 Mod，unmet 为未满足的前置列表。</summary>
    public static MissingPrereqChoice Show(Window? owner, string modName, List<UnmetPrerequisite> unmet)
    {
        var d = new MissingPrereqDialog { Owner = owner };
        d.MessageText.Text = $"「{modName}」依赖的前置还没有全部启用，游戏里它可能加载失败：";
        d.DepList.ItemsSource = unmet;
        bool anyEnable = unmet.Any(u => u.CanEnable);
        d.BtnEnable.IsEnabled = anyEnable;
        d.BtnEnable.ToolTip = anyEnable ? "把已装但禁用的前置移回 mods 并勾选" : "这些前置都还没安装，无法自动勾选";
        d.ShowDialog();
        return d.Choice;
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        Choice = MissingPrereqChoice.Dismiss;
        DialogResult = false;
        Close();
    }

    private void BtnEnable_Click(object sender, RoutedEventArgs e)
    {
        Choice = MissingPrereqChoice.Enable;
        DialogResult = true;
        Close();
    }

    private void BtnNever_Click(object sender, RoutedEventArgs e)
    {
        Choice = MissingPrereqChoice.NeverWarn;
        DialogResult = false;
        Close();
    }
}
