using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Sts2Launcher;

/// <summary>
/// 垂直堆叠面板，但对「顺序变化」做平滑动画：某个子项从上一个位置移动到新位置时，
/// 先用一个 TranslateTransform 把它拉回旧位置，再动画把偏移归零，看起来就是卡片
/// 平滑地向上 / 向下滑到新位置、与被交换的卡片对调。窗口缩放等位置不变的情况下不动画。
/// 纯 WPF 布局逻辑，无业务依赖，便于在最小工程里验证。
/// </summary>
public sealed class AnimatedStackPanel : StackPanel
{
    /// <summary>位移动画时长，默认 0.18 秒，克制不夸张。</summary>
    public TimeSpan MoveDuration { get; set; } = TimeSpan.FromMilliseconds(180);

    /// <summary>上一次排列时每个子项的 Y 坐标（用 DataContext 作 key，容器可能复用）。</summary>
    private readonly Dictionary<object, double> _lastY = new();

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        // 拷贝上一帧位置；本帧结束会重写
        var previous = new Dictionary<object, double>(_lastY);
        _lastY.Clear();

        var result = base.ArrangeOverride(arrangeSize);

        // 按 Vertical StackPanel 的规则重新累计每个子项的 Y
        double y = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child == null) continue;

            double newY = y;
            y += child.DesiredSize.Height;

            var key = (child as FrameworkElement)?.DataContext ?? child;
            _lastY[key] = newY;

            if (!previous.TryGetValue(key, out var oldY)) continue;
            double delta = oldY - newY;
            if (Math.Abs(delta) < 0.5) continue; // 位置没变，不动画（避免窗口缩放时抖动）

            var tt = child.RenderTransform as TranslateTransform;
            if (tt == null)
            {
                tt = new TranslateTransform();
                child.RenderTransform = tt;
            }
            // 停掉可能仍在进行的旧动画，先把子项放回旧位置
            tt.BeginAnimation(TranslateTransform.YProperty, null);
            tt.Y = delta;

            var anim = new DoubleAnimation(0, MoveDuration)
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            tt.BeginAnimation(TranslateTransform.YProperty, anim);
        }

        return result;
    }
}
