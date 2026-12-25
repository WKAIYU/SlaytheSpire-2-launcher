using System;
using System.Windows;
using System.Windows.Controls;

namespace Sts2Launcher;

/// <summary>
/// 卡片网格：按可用宽度算列数，再把每一列撑满整行。
/// 用 WrapPanel + 固定卡片宽会出现「窗口窄一点点就掉一列、右边空一大块」，
/// 这里改成列数按最小宽度算、卡片宽度跟着可用宽度伸缩，
/// 并且限制在 [MinItemWidth, MaxItemWidth] 之间——窄了先缩卡片，宽了先加列，
/// 两边都不会留下明显的空白。
/// </summary>
public sealed class CardWrapPanel : Panel
{
    public static readonly DependencyProperty MinItemWidthProperty = DependencyProperty.Register(
        nameof(MinItemWidth), typeof(double), typeof(CardWrapPanel),
        new FrameworkPropertyMetadata(150.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MaxItemWidthProperty = DependencyProperty.Register(
        nameof(MaxItemWidth), typeof(double), typeof(CardWrapPanel),
        new FrameworkPropertyMetadata(210.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>卡片之间的横向 / 纵向间距。</summary>
    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap), typeof(double), typeof(CardWrapPanel),
        new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double MinItemWidth
    {
        get => (double)GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    public double MaxItemWidth
    {
        get => (double)GetValue(MaxItemWidthProperty);
        set => SetValue(MaxItemWidthProperty, value);
    }

    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    /// <summary>按当前可用宽度算列数与单卡宽度（抽成静态方法便于测试）。</summary>
    internal static (int Columns, double ItemWidth) Measure(double available, int count,
        double minWidth, double maxWidth, double gap)
    {
        if (count <= 0) return (0, 0);
        if (double.IsInfinity(available) || available <= 0)
            return (1, Math.Max(minWidth, 1));
        if (maxWidth < minWidth) maxWidth = minWidth;

        int columns = Math.Max(1, (int)Math.Floor((available + gap) / (minWidth + gap)));
        if (columns > count) columns = count;

        double width = (available - (columns - 1) * gap) / columns;
        // 卡片已经比上限还宽：多塞一列，而不是让卡片继续变胖
        while (width > maxWidth && columns < count)
        {
            columns++;
            width = (available - (columns - 1) * gap) / columns;
        }
        // 窄到连最小宽度都放不下：少一列，避免卡片被压扁
        while (width < minWidth && columns > 1)
        {
            columns--;
            width = (available - (columns - 1) * gap) / columns;
        }
        // 卡片总数比列数还少（只有两三张）：不让它们被拉得巨大，按上限封顶
        if (columns >= count && width > maxWidth) width = maxWidth;

        return (columns, Math.Max(width, 1));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = InternalChildren.Count;
        var (columns, itemWidth) = Measure(availableSize.Width, count, MinItemWidth, MaxItemWidth, Gap);
        _columns = columns;
        _itemWidth = itemWidth;
        _rowHeight = 0;

        double rowHeight = 0, total = 0;
        for (int i = 0; i < count; i++)
        {
            var child = InternalChildren[i];
            child.Measure(new Size(itemWidth, double.PositiveInfinity));
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            if ((i + 1) % columns == 0 || i == count - 1)
            {
                total += rowHeight;
                if (i != count - 1) total += Gap;
                rowHeight = 0;
            }
        }
        _rowHeight = total;
        return new Size(columns * itemWidth + Math.Max(0, columns - 1) * Gap, total);
    }

    private int _columns = 1;
    private double _itemWidth;
    private double _rowHeight;

    protected override Size ArrangeOverride(Size finalSize)
    {
        int count = InternalChildren.Count;
        if (count == 0) return finalSize;

        var (columns, itemWidth) = Measure(finalSize.Width, count, MinItemWidth, MaxItemWidth, Gap);
        double y = 0;
        for (int i = 0; i < count; i += columns)
        {
            // 每行高度取该行最高的卡片，保证同一行的卡片底边对齐
            double rowHeight = 0;
            for (int j = i; j < Math.Min(i + columns, count); j++)
                rowHeight = Math.Max(rowHeight, InternalChildren[j].DesiredSize.Height);

            for (int j = i; j < Math.Min(i + columns, count); j++)
            {
                int col = j - i;
                var rect = new Rect(col * (itemWidth + Gap), y, itemWidth, rowHeight);
                InternalChildren[j].Arrange(rect);
            }
            y += rowHeight + Gap;
        }
        return finalSize;
    }
}
