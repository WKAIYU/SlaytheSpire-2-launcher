using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Sts2Launcher;

/// <summary>
/// 全屏屏幕取色器：透明覆盖整个虚拟屏幕，鼠标移动实时预览光标处像素颜色，
/// 左键点击选取，Esc 或右键取消。用于自定义主题色的「屏幕取色」。
/// </summary>
public sealed class ScreenColorPicker : Window
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hdc, int nXPos, int nYPos);

    public Color? PickedColor { get; private set; }

    private readonly Canvas _canvas = new();
    private readonly Border _preview;
    private readonly Border _swatch;
    private readonly TextBlock _hexText;
    private readonly TextBlock _rgbText;

    public ScreenColorPicker()
    {
        Title = "屏幕取色";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
        Cursor = Cursors.Cross;
        Focusable = true;
        UseLayoutRounding = true;

        var root = new Grid { Background = Brushes.Transparent, ClipToBounds = true };
        Content = root;
        root.Children.Add(_canvas);

        // 顶部操作提示
        var hint = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xDD, 0x1C, 0x25, 0x32)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 8, 14, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 22, 0, 0),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = "屏幕取色：移动鼠标预览颜色，点击任意位置取色，按 Esc 或右键取消",
                Foreground = Brushes.White,
                FontSize = 12.5,
                FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI, sans-serif")
            }
        };
        root.Children.Add(hint);

        _swatch = new Border
        {
            Width = 42,
            Height = 42,
            CornerRadius = new CornerRadius(4),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xC9, 0xD3, 0xE0)),
            BorderThickness = new Thickness(1),
            Background = Brushes.White
        };
        _hexText = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x1C, 0x25, 0x32)),
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI, sans-serif")
        };
        _rgbText = new TextBlock
        {
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0x78, 0x85, 0x9A)),
            Margin = new Thickness(0, 3, 0, 0),
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI, sans-serif")
        };
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        info.Children.Add(_hexText);
        info.Children.Add(_rgbText);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_swatch);
        row.Children.Add(info);

        _preview = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD0, 0xD7, 0xE2)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8),
            Child = row,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.25 }
        };
        _canvas.Children.Add(_preview);

        Loaded += (_, _) => { Activate(); Focus(); Keyboard.Focus(this); };
        MouseMove += OnMouseMove;
        MouseLeftButtonDown += OnLeftDown;
        MouseRightButtonDown += (_, e) =>
        {
            PickedColor = null;
            DialogResult = false;
            Close();
            e.Handled = true;
        };
        KeyDown += OnKeyDown;
        PreviewKeyDown += OnKeyDown;
    }

    private static Color SampleAtCursor()
    {
        GetCursorPos(out var p);
        var hdc = GetDC(IntPtr.Zero);
        try
        {
            uint c = GetPixel(hdc, p.X, p.Y);
            if (c == 0xFFFFFFFF) return Colors.Black; // CLR_INVALID
            // COLORREF: 0x00BBGGRR
            return Color.FromRgb((byte)(c & 0xFF), (byte)((c >> 8) & 0xFF), (byte)((c >> 16) & 0xFF));
        }
        finally
        {
            if (hdc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        var color = SampleAtCursor();
        _swatch.Background = new SolidColorBrush(color);
        _hexText.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        _rgbText.Text = $"R {color.R}   G {color.G}   B {color.B}";
        _preview.Visibility = Visibility.Visible;

        var pos = e.GetPosition(this);
        double w = _preview.ActualWidth > 0 ? _preview.ActualWidth : 160;
        double h = _preview.ActualHeight > 0 ? _preview.ActualHeight : 60;
        double x = pos.X + 18;
        double y = pos.Y + 18;
        if (x + w + 8 > ActualWidth) x = pos.X - w - 18;
        if (y + h + 8 > ActualHeight) y = pos.Y - h - 18;
        Canvas.SetLeft(_preview, Math.Max(4, x));
        Canvas.SetTop(_preview, Math.Max(4, y));
    }

    private void OnLeftDown(object sender, MouseButtonEventArgs e)
    {
        PickedColor = SampleAtCursor();
        DialogResult = true;
        Close();
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            PickedColor = null;
            DialogResult = false;
            Close();
            e.Handled = true;
        }
    }
}
