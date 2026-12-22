using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace RefOverlay;

/// <summary>
/// Draws the perspective lines over the whole desktop. This window never takes the mouse; the
/// vanishing points are dragged through small separate handle windows, shown only while unlocked.
/// </summary>
public sealed class GuidesWindow : Window
{
    static readonly Color LeftColor = Color.FromRgb(0x1E, 0x88, 0xFF);
    static readonly Color RightColor = Color.FromRgb(0xF0, 0x43, 0x3A);
    static readonly Color ThirdColor = Color.FromRgb(0x18, 0xA8, 0x58);
    static readonly Color HorizonColor = Color.FromRgb(0xFF, 0x9F, 0x1C);

    readonly OverlayState _s;
    readonly GuidesState _g;
    readonly LinesView _lines;
    readonly GuideHandle _one, _left, _right, _third, _middle;
    readonly nint _hwnd;

    public GuidesWindow(OverlayState state)
    {
        _s = state;
        _g = state.Guides;
        Title = "RefOverlay 透視線";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Content = _lines = new LinesView(_g);

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        NativeMethods.SetExStyle(_hwnd, NativeMethods.GetExStyle(_hwnd) | NativeMethods.WS_EX_LAYERED |
            NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW);
        HwndSource.FromHwnd(_hwnd).AddHook(WndProc);
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(Refresh);

        _one = new GuideHandle(this, "消失點", LeftColor, () => new(_g.OneX, _g.HorizonY), _g.MoveOne);
        _left = new GuideHandle(this, "左消失點", LeftColor, () => new(_g.LeftX, _g.HorizonY), _g.MoveLeft);
        _right = new GuideHandle(this, "右消失點", RightColor, () => new(_g.RightX, _g.HorizonY), _g.MoveRight);
        _third = new GuideHandle(this, "第三消失點", ThirdColor, () => new(_g.ThirdX, _g.ThirdY), _g.MoveThird);
        _middle = new GuideHandle(this, "整組移動", HorizonColor, () => _g.Middle, _g.MoveMiddle);

        _g.PropertyChanged += (_, _) => Refresh();
        _s.PropertyChanged += OnStateChanged;
    }

    internal nint Handle => _hwnd;

    /// <summary>A topmost window (the control panel) that must stay above the lines, or 0.</summary>
    internal nint StayBelow { get; set; }

    void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OverlayState.Locked)) Refresh();
    }

    public void Refresh()
    {
        bool show = _g.Showing && _g.ScreenWidth > 0;
        if (show)
        {
            var desktop = NativeMethods.GetDesktop();
            NativeMethods.SetWindowPos(_hwnd, 0, desktop.Left, desktop.Top, desktop.Width, desktop.Height,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
            _lines.Desktop = desktop;
            _lines.InvalidateVisual();
            if (!IsVisible) Show();
        }
        else if (IsVisible)
        {
            Hide();
        }

        bool adjust = show && !_s.Locked;
        bool two = _g.HasDistance;
        _one.Update(adjust && _g.Mode == GuideMode.OnePoint);
        _middle.Update(adjust && two);
        _left.Update(adjust && two);
        _right.Update(adjust && two);
        _third.Update(adjust && _g.Mode == GuideMode.ThreePoint);
    }

    public void BringForward() => NativeMethods.BringForward(_hwnd);

    nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_WINDOWPOSCHANGING) NativeMethods.KeepBelow(StayBelow, lParam);
        else if (msg == NativeMethods.WM_DISPLAYCHANGE) Dispatcher.InvokeAsync(Refresh);
        return 0;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Only the control panel ends the app; anything else just switches the lines off.
        if (Application.Current?.MainWindow is MainWindow { IsClosing: false })
        {
            e.Cancel = true;
            _g.Visible = false;
        }
        base.OnClosing(e);
    }

    sealed class LinesView(GuidesState g) : FrameworkElement
    {
        public NativeRect Desktop { get; set; }

        protected override void OnRender(DrawingContext dc)
        {
            if (Desktop.Width <= 0) return;
            // Draw in physical pixels relative to the desktop's corner.
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            dc.PushTransform(new ScaleTransform(1 / dpi, 1 / dpi));

            switch (g.Mode)
            {
                case GuideMode.OnePoint:
                    Fan(dc, g.OneX, g.HorizonY, LeftColor);
                    break;
                case GuideMode.TwoPoint:
                case GuideMode.ThreePoint:
                    Fan(dc, g.LeftX, g.HorizonY, LeftColor);
                    Fan(dc, g.RightX, g.HorizonY, RightColor);
                    if (g.Mode == GuideMode.ThreePoint) Fan(dc, g.ThirdX, g.ThirdY, ThirdColor);
                    break;
            }

            double y = g.HorizonY - Desktop.Top;
            dc.DrawLine(MakePen(HorizonColor, 2), new Point(0, y), new Point(Desktop.Width, y));
            dc.Pop();
        }

        Pen MakePen(Color color, double width)
        {
            color.A = (byte)Math.Round(255 * g.Opacity);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            var pen = new Pen(brush, width);
            pen.Freeze();
            return pen;
        }

        /// <summary>Every line that runs to one vanishing point, clipped to the desktop.</summary>
        void Fan(DrawingContext dc, double px, double py, Color color)
        {
            double x = px - Desktop.Left, y = py - Desktop.Top, w = Desktop.Width, h = Desktop.Height;

            // Aim for the same gap on screen whether the point is in view or thousands of pixels away.
            double away = Math.Sqrt((x - w / 2) * (x - w / 2) + (y - h / 2) * (y - h / 2));
            double reach = away + Math.Sqrt(w * w + h * h) / 4;
            int perQuarter = Math.Max(3, (int)Math.Round(reach * Math.PI / 2 / g.Spacing));
            double step = Math.PI / 2 / perQuarter; // whole steps per quarter turn: level and upright lines included

            // Near the point the lines would merge into a blob, so only every fourth goes all the way in.
            double clearing = 7 / step;
            var pen = MakePen(color, 1);
            for (int i = 0; i < perQuarter * 4; i++)
            {
                double dx = Math.Cos(i * step), dy = Math.Sin(i * step);
                double from = i % 4 == 0 ? 12 : clearing, to = double.MaxValue;
                if (!ClipRay(x, dx, w, ref from, ref to) || !ClipRay(y, dy, h, ref from, ref to) || from >= to) continue;
                dc.DrawLine(pen, new Point(x + dx * from, y + dy * from), new Point(x + dx * to, y + dy * to));
            }
        }

        /// <summary>Narrow from..to to where start + t × direction lies within 0..size.</summary>
        static bool ClipRay(double start, double direction, double size, ref double from, ref double to)
        {
            if (Math.Abs(direction) < 1e-9) return start >= 0 && start <= size;
            double a = -start / direction, b = (size - start) / direction;
            from = Math.Max(from, Math.Min(a, b));
            to = Math.Min(to, Math.Max(a, b));
            return from < to;
        }
    }
}

/// <summary>
/// A round knob on a vanishing point. When the point is off screen the knob waits at the edge with
/// an arrow towards it, and still drags it by however far the cursor moves.
/// </summary>
public sealed class GuideHandle : Window
{
    const int Size = 40;

    readonly Func<Point> _where;
    readonly Action<double, double> _move;
    readonly TextBlock _arrow;
    readonly nint _hwnd;
    NativePoint _startCursor;
    Point _startPoint;
    bool _dragging;

    public GuideHandle(Window owner, string name, Color color, Func<Point> where, Action<double, double> move)
    {
        _where = where;
        _move = move;
        Title = name;
        ToolTip = name;
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Cursor = Cursors.SizeAll;

        _arrow = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var fill = new SolidColorBrush(color);
        fill.Freeze();
        Content = new Grid
        {
            Children =
            {
                new Ellipse { Fill = fill, Stroke = Brushes.White, StrokeThickness = 3, Margin = new Thickness(2) },
                _arrow,
            },
        };

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        NativeMethods.SetExStyle(_hwnd, NativeMethods.GetExStyle(_hwnd) | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW);
    }

    public void Update(bool show)
    {
        if (!show)
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (IsVisible) Hide();
            return;
        }

        var point = _where();
        var desktop = NativeMethods.GetDesktop();
        double x = Math.Clamp(point.X, desktop.Left + Size / 2, desktop.Right - Size / 2);
        double y = Math.Clamp(point.Y, desktop.Top + Size / 2, desktop.Bottom - Size / 2);
        _arrow.Text = point.X < desktop.Left ? "←" : point.X > desktop.Right ? "→"
            : point.Y < desktop.Top ? "↑" : point.Y > desktop.Bottom ? "↓" : "";

        NativeMethods.SetWindowPos(_hwnd, 0, (int)Math.Round(x) - Size / 2, (int)Math.Round(y) - Size / 2, Size, Size,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
        if (!IsVisible) Show();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        NativeMethods.GetCursorPos(out _startCursor);
        _startPoint = _where();
        _dragging = CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        NativeMethods.GetCursorPos(out var cursor);
        _move(_startPoint.X + cursor.X - _startCursor.X, _startPoint.Y + cursor.Y - _startCursor.Y);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragging) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragging = false;
    }
}
