using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RefOverlay;

/// <summary>
/// The countdown floating on screen. While adjusting: drag it anywhere, click it to pause.
/// While locked the mouse goes straight through, like everything else.
/// </summary>
public sealed class ClockWindow : Window
{
    static readonly Brush Normal = Frozen(0x1F, 0x29, 0x37);
    static readonly Brush LastSeconds = Frozen(0xB4, 0x53, 0x09);
    static readonly Brush TimeUp = Frozen(0xDC, 0x26, 0x26);

    readonly OverlayState _s;
    readonly SketchTimer _timer;
    readonly AppSettings _settings;
    readonly Border _face;
    readonly TextBlock _text;
    readonly nint _hwnd;

    TimerStatus _shown;
    bool _dragging, _moved;
    NativePoint _startCursor;
    NativeRect _startRect;

    public ClockWindow(OverlayState state, SketchTimer timer, AppSettings settings)
    {
        _s = state;
        _timer = timer;
        _settings = settings;
        Title = "RefOverlay 計時";
        Width = 148;
        Height = 58;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Cursor = Cursors.SizeAll;

        _text = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 30,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typography.SetNumeralAlignment(_text, FontNumeralAlignment.Tabular); // digits don't jiggle
        Content = _face = new Border { CornerRadius = new CornerRadius(14), Child = _text };

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(_hwnd).AddHook(WndProc);
        ApplyLockStyle();

        _timer.PropertyChanged += (_, _) => Refresh();
        _s.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(OverlayState.Locked)) ApplyLockStyle(); };
    }

    internal nint Handle => _hwnd;

    /// <summary>A topmost window (the control panel) that must stay above the clock, or 0.</summary>
    internal nint StayBelow { get; set; }

    void Refresh()
    {
        var status = _timer.Status;
        bool changed = status != _shown;
        _shown = status;
        if (status == TimerStatus.Idle)
        {
            if (IsVisible) Hide();
            return;
        }

        bool done = status == TimerStatus.Finished;
        _text.Text = done ? "時間到" : _timer.TimeText;
        _face.Background = done ? TimeUp : _timer.SecondsLeft <= 10 ? LastSeconds : Normal;
        if (changed)
        {
            // Pulse a few times when time is up; dim while paused.
            _face.BeginAnimation(OpacityProperty, done
                ? new DoubleAnimation(1, 0.35, TimeSpan.FromMilliseconds(350)) { AutoReverse = true, RepeatBehavior = new RepeatBehavior(4), FillBehavior = FillBehavior.Stop }
                : null);
            _face.Opacity = status == TimerStatus.Paused ? 0.55 : 0.92;
        }
        if (!IsVisible) Show();
    }

    /// <summary>Back to where it was last time, or the top-right corner of the panel's screen.</summary>
    internal void Place(NativeRect screen)
    {
        NativeMethods.GetWindowRect(_hwnd, out var r);
        int x = screen.Right - r.Width - 24, y = screen.Top + 24;
        if (_settings.ClockX is int savedX && _settings.ClockY is int savedY &&
            NativeMethods.IsOnAnyMonitor(new NativeRect { Left = savedX + 20, Top = savedY + 20, Right = savedX + r.Width - 20, Bottom = savedY + r.Height - 20 }))
        {
            x = savedX;
            y = savedY;
        }
        MoveTo(x, y);
    }

    void MoveTo(int x, int y) => NativeMethods.SetWindowPos(_hwnd, 0, x, y, 0, 0,
        NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);

    void ApplyLockStyle()
    {
        if (_s.Locked && IsMouseCaptured) ReleaseMouseCapture();
        long style = NativeMethods.GetExStyle(_hwnd) | NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        style = _s.Locked ? style | NativeMethods.WS_EX_TRANSPARENT : style & ~NativeMethods.WS_EX_TRANSPARENT;
        NativeMethods.SetExStyle(_hwnd, style);
    }

    nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_WINDOWPOSCHANGING) NativeMethods.KeepBelow(StayBelow, lParam);
        return 0;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        NativeMethods.GetCursorPos(out _startCursor);
        NativeMethods.GetWindowRect(_hwnd, out _startRect);
        _moved = false;
        _dragging = CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        NativeMethods.GetCursorPos(out var cursor);
        int dx = cursor.X - _startCursor.X, dy = cursor.Y - _startCursor.Y;
        if (!_moved && Math.Abs(dx) < 5 && Math.Abs(dy) < 5) return; // a click with an unsteady pen
        _moved = true;
        MoveTo(_startRect.Left + dx, _startRect.Top + dy);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_dragging) return;
        ReleaseMouseCapture();
        if (_moved)
        {
            NativeMethods.GetWindowRect(_hwnd, out var r);
            _settings.ClockX = r.Left;
            _settings.ClockY = r.Top;
        }
        else
        {
            _timer.Toggle();
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragging = false;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Only the control panel ends the app; anything else just stops the timer.
        if (Application.Current?.MainWindow is MainWindow { IsClosing: false })
        {
            e.Cancel = true;
            _timer.Stop();
        }
        base.OnClosing(e);
    }

    static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
