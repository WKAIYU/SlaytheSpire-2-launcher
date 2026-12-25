using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Sts2Launcher.Behaviors;

/// <summary>
/// 给 ScrollViewer 加平滑滚轮滚动：滚轮不再一格格硬跳，而是逐帧缓动滑过去。
/// 用法：&lt;ScrollViewer local:SmoothScroll.Enabled="True"&gt;
/// 只接管鼠标滚轮；滚动条拖动、键盘翻页等原生行为不变。
/// 用逐帧逼近而不是 WPF 动画，避免动画与「用户拖滚动条」互相抢 VerticalOffset。
/// </summary>
public static class SmoothScroll
{
    /// <summary>一格滚轮（120 delta）滚多少像素。</summary>
    private const double PixelsPerNotch = 88;

    /// <summary>每帧向目标逼近的比例（0.3 左右比较跟手，又明显比直接跳顺滑）。</summary>
    private const double Ease = 0.3;

    /// <summary>小于这个距离就贴到目标并停表。</summary>
    private const double Epsilon = 0.6;

    private sealed class State
    {
        public double Target;
        public double Current;
        public DispatcherTimer? Timer;
    }

    private static readonly ConditionalWeakTable<ScrollViewer, State> States = new();

    public static readonly DependencyProperty EnabledProperty =
        DependencyProperty.RegisterAttached(
            "Enabled", typeof(bool), typeof(SmoothScroll),
            new PropertyMetadata(false, OnEnabledChanged));

    public static void SetEnabled(DependencyObject element, bool value) =>
        element.SetValue(EnabledProperty, value);

    public static bool GetEnabled(DependencyObject element) =>
        (bool)element.GetValue(EnabledProperty);

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer sv) return;
        sv.PreviewMouseWheel -= OnPreviewMouseWheel;
        if (e.NewValue is true) sv.PreviewMouseWheel += OnPreviewMouseWheel;
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;
        if (sv.ScrollableHeight <= 0) return;   // 没有可滚内容，交给系统

        e.Handled = true;

        var st = States.GetValue(sv, _ => new State());
        bool running = st.Timer != null && st.Timer.IsEnabled;
        if (!running)
        {
            // 没有动画在跑时，以真实位置为起点（用户可能刚拖过滚动条）
            st.Current = sv.VerticalOffset;
            st.Target = sv.VerticalOffset;
        }

        st.Target -= e.Delta / 120.0 * PixelsPerNotch;
        if (st.Target < 0) st.Target = 0;
        if (st.Target > sv.ScrollableHeight) st.Target = sv.ScrollableHeight;

        if (st.Timer == null)
        {
            st.Timer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };
            st.Timer.Tick += (_, _) => Step(sv, st);
        }
        if (!st.Timer.IsEnabled) st.Timer.Start();
    }

    private static void Step(ScrollViewer sv, State st)
    {
        // 列表刷新后最大可滚距离可能变小，及时夹住目标，否则会卡在底部
        if (st.Target > sv.ScrollableHeight) st.Target = sv.ScrollableHeight;

        double diff = st.Target - st.Current;
        if (Math.Abs(diff) <= Epsilon)
        {
            st.Current = st.Target;
            sv.ScrollToVerticalOffset(st.Current);
            st.Timer?.Stop();
            return;
        }

        st.Current += diff * Ease;
        sv.ScrollToVerticalOffset(st.Current);
    }
}
