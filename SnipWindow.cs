using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RefOverlay;

/// <summary>
/// Shows a frozen, dimmed picture of the desktop and lets the user drag a rectangle on it.
/// Result is the chosen part, or null if cancelled (Esc or right-click).
/// </summary>
public sealed class SnipWindow : Window
{
    const int MinSize = 8; // anything smaller is a stray click

    readonly BitmapSource _screen;
    readonly NativeRect _desktop;
    readonly View _view;
    readonly nint _hwnd;
    NativePoint _start;
    bool _dragging;

    public BitmapSource? Result { get; private set; }

    /// <param name="screen">Screenshot of the whole desktop, pixel for pixel.</param>
    internal SnipWindow(BitmapSource screen, NativeRect desktop)
    {
        _screen = screen;
        _desktop = desktop;
        Title = "RefOverlay 框選截圖";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Black;
        Cursor = Cursors.Cross;
        Content = _view = new View(screen, desktop);

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        // Stay invisible until the screenshot is drawn, so there is no black flash.
        NativeMethods.DisableTransitions(_hwnd);
        NativeMethods.SetCloaked(_hwnd, true);
        NativeMethods.SetWindowPos(_hwnd, 0, desktop.Left, desktop.Top, desktop.Width, desktop.Height,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        ContentRendered += (_, _) =>
        {
            NativeMethods.SetCloaked(_hwnd, false);
            Activate();
            NativeMethods.SetForegroundWindow(_hwnd);
        };
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        NativeMethods.GetCursorPos(out _start);
        _dragging = CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        _view.Selection = Selection();
        _view.InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_dragging) return;
        var area = Selection();
        _dragging = false;
        ReleaseMouseCapture();

        if (area.Width < MinSize || area.Height < MinSize)
        {
            _view.Selection = Int32Rect.Empty;
            _view.InvalidateVisual();
            return;
        }

        // Copy the pixels out, so the full screenshot can be let go.
        int stride = area.Width * 4;
        var pixels = new byte[stride * area.Height];
        _screen.CopyPixels(area, pixels, stride, 0);
        Result = BitmapSource.Create(area.Width, area.Height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        Result.Freeze();
        Close();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragging = false;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        Close();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape) Close();
    }

    /// <summary>From where the drag started to the cursor, in screenshot pixels.</summary>
    Int32Rect Selection()
    {
        NativeMethods.GetCursorPos(out var cursor);
        int left = Math.Clamp(Math.Min(_start.X, cursor.X) - _desktop.Left, 0, _desktop.Width);
        int top = Math.Clamp(Math.Min(_start.Y, cursor.Y) - _desktop.Top, 0, _desktop.Height);
        int right = Math.Clamp(Math.Max(_start.X, cursor.X) - _desktop.Left, 0, _desktop.Width);
        int bottom = Math.Clamp(Math.Max(_start.Y, cursor.Y) - _desktop.Top, 0, _desktop.Height);
        return new Int32Rect(left, top, right - left, bottom - top);
    }

    sealed class View(BitmapSource screen, NativeRect desktop) : FrameworkElement
    {
        static readonly Brush Shade = Frozen(Color.FromArgb(0x80, 0, 0, 0));
        static readonly Brush LabelBack = Frozen(Color.FromArgb(0xE6, 0x1F, 0x29, 0x37));
        static readonly Pen Frame = FrozenPen(Color.FromRgb(0x3D, 0x8B, 0xFF), 2);

        public Int32Rect Selection { get; set; } = Int32Rect.Empty;

        protected override void OnRender(DrawingContext dc)
        {
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            dc.PushTransform(new ScaleTransform(1 / dpi, 1 / dpi)); // draw in physical pixels
            double w = desktop.Width, h = desktop.Height;
            dc.DrawImage(screen, new Rect(0, 0, w, h));

            var s = Selection;
            if (s.Width <= 0 || s.Height <= 0)
            {
                dc.DrawRectangle(Shade, null, new Rect(0, 0, w, h));
                NativeMethods.GetCursorPos(out var c);
                var monitor = NativeMethods.GetWorkArea(new NativeRect { Left = c.X, Top = c.Y, Right = c.X + 1, Bottom = c.Y + 1 });
                Label(dc, "拖曳框選要當參考的範圍　（Esc 或右鍵取消）", 20 * dpi, dpi,
                    size => new Point(monitor.Left - desktop.Left + (monitor.Width - size.Width) / 2, monitor.Top - desktop.Top + 60));
            }
            else
            {
                double right = s.X + s.Width, bottom = s.Y + s.Height;
                dc.DrawRectangle(Shade, null, new Rect(0, 0, w, s.Y));
                dc.DrawRectangle(Shade, null, new Rect(0, bottom, w, h - bottom));
                dc.DrawRectangle(Shade, null, new Rect(0, s.Y, s.X, s.Height));
                dc.DrawRectangle(Shade, null, new Rect(right, s.Y, w - right, s.Height));
                dc.DrawRectangle(null, Frame, new Rect(s.X - 1, s.Y - 1, s.Width + 2, s.Height + 2));
                Label(dc, $"{s.Width} × {s.Height}", 14 * dpi, dpi,
                    size => new Point(s.X, s.Y > size.Height + 6 ? s.Y - size.Height - 6 : s.Y + 6));
            }
            dc.Pop();
        }

        static void Label(DrawingContext dc, string text, double fontSize, double dpi, Func<Size, Point> place)
        {
            var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Microsoft JhengHei UI"), fontSize, Brushes.White, dpi);
            double pad = fontSize * 0.5;
            var size = new Size(formatted.Width + pad * 2, formatted.Height + pad);
            var at = place(size);
            dc.DrawRoundedRectangle(LabelBack, null, new Rect(at, size), 6, 6);
            dc.DrawText(formatted, new Point(at.X + pad, at.Y + pad / 2));
        }

        static Brush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        static Pen FrozenPen(Color color, double width)
        {
            var pen = new Pen(Frozen(color), width);
            pen.Freeze();
            return pen;
        }
    }
}
