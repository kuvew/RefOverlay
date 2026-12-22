using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace RefOverlay;

/// <summary>
/// The borderless, always-on-top window that shows the reference image.
/// Locked: WS_EX_TRANSPARENT makes every click go straight through to the app underneath.
/// Unlocked: drag to move, wheel to zoom, corner grip to resize, right-click for a menu.
/// Position and size are handled in physical pixels so 100% means real image pixels.
/// The picture may be any size and hang off any edge. Windows refuses to make a window bigger than
/// the screen, so the window itself only ever covers the part of the picture that is on screen.
/// </summary>
public partial class OverlayWindow : Window
{
    const double MinSize = 8;
    static readonly Brush HitBrush = CreateHitBrush();

    readonly OverlayState _s;
    readonly AppSettings _settings;
    readonly HotkeyManager _hotkeys;
    nint _hwnd;
    bool _allowClose;

    // The whole picture on the desktop, including whatever is off screen.
    double _x, _y, _width, _height;

    // Which point of the picture stays put on the next resize (0..1 of width/height).
    // null = the middle of the part that is on screen.
    Point? _anchor;

    // Fires once an enlarged picture has stopped moving, to draw it sharply again.
    readonly DispatcherTimer _settled = new() { Interval = TimeSpan.FromMilliseconds(150) };

    bool _dragging;
    NativePoint _dragStartCursor;
    Point _dragStartPosition;

    NativePoint _gripStartCursor;
    double _gripStartScale;

    public OverlayWindow(OverlayState state, AppSettings settings, HotkeyManager hotkeys)
    {
        InitializeComponent();
        _s = state;
        _settings = settings;
        _hotkeys = hotkeys;
        _hotkeys.Changed += UpdateBadge;
        UpdateBadge();
        _s.PropertyChanged += OnStateChanged;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(_hwnd).AddHook(WndProc);
            ApplyLockStyle();
        };
        // Moving to a monitor with a different DPI makes WPF rescale the window; put our pixel size back.
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(ApplyLayout);

        _settled.Tick += (_, _) =>
        {
            _settled.Stop();
            RenderOptions.SetBitmapScalingMode(Img, BitmapScalingMode.HighQuality);
        };

        new WindowInteropHelper(this).EnsureHandle();

        Img.Opacity = _s.Opacity;
        FlipTransform.ScaleX = _s.FlipH ? -1 : 1;
    }

    /// <summary>True once the overlay has been given a position on screen.</summary>
    public bool IsPlaced { get; private set; }

    internal nint Handle => _hwnd;

    /// <summary>A topmost window (perspective lines or control panel) that must stay above the picture, or 0.</summary>
    internal nint StayBelow { get; set; }

    public event Action<string>? FileDropped;
    public event Action? PanelRequested;
    public event Action? ResetRequested;

    // ---------- state → window ----------

    void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(OverlayState.Display):
                Img.Source = _s.Display;
                ApplySize();
                UpdateVisibility();
                break;
            case nameof(OverlayState.Scale):
                ApplySize();
                break;
            case nameof(OverlayState.Opacity):
                Img.Opacity = _s.Opacity;
                break;
            case nameof(OverlayState.FlipH):
                FlipTransform.ScaleX = _s.FlipH ? -1 : 1;
                break;
            case nameof(OverlayState.Locked):
                ApplyLockStyle();
                ShowToast(_s.Locked ? "已鎖定：可以直接在下面畫" : "調整模式：可拖曳、縮放");
                break;
            case nameof(OverlayState.Visible):
                UpdateVisibility();
                break;
        }
    }

    void UpdateVisibility()
    {
        bool show = _s.Visible && _s.Display != null;
        if (show && !IsVisible)
        {
            Show();
            ApplyLockStyle();
        }
        else if (!show && IsVisible)
        {
            Hide();
        }
    }

    void ApplyLockStyle()
    {
        bool locked = _s.Locked;
        var chrome = locked ? Visibility.Collapsed : Visibility.Visible;
        EditFrame.Visibility = chrome;
        EditBadge.Visibility = chrome;
        Grip.Visibility = chrome;
        // Nearly-invisible fill so transparent parts of a PNG can still be grabbed while adjusting.
        Root.Background = locked ? Brushes.Transparent : HitBrush;
        if (locked && IsMouseCaptured) ReleaseMouseCapture();

        if (_hwnd == 0) return;

        long style = NativeMethods.GetExStyle(_hwnd) | NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TOOLWINDOW;
        const long clickThrough = NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE;
        style = locked ? style | clickThrough : style & ~clickThrough;
        NativeMethods.SetExStyle(_hwnd, style);

        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
    }

    /// <summary>Resize the picture to image pixels × scale, keeping the anchor point still.</summary>
    void ApplySize()
    {
        var anchor = _anchor ?? VisibleCenter();
        _anchor = null;

        var image = _s.Display;
        if (image == null) return;

        double width = Math.Max(MinSize, image.PixelWidth * _s.Scale);
        double height = Math.Max(MinSize, image.PixelHeight * _s.Scale);
        if (width == _width && height == _height) return;

        _x += anchor.X * (_width - width);
        _y += anchor.Y * (_height - height);
        _width = width;
        _height = height;
        ApplyLayout();
    }

    /// <summary>
    /// Middle of the on-screen part of the picture (0..1 of its width/height), so zooming from the panel
    /// grows and shrinks around what the user is looking at instead of sliding it off screen.
    /// </summary>
    Point VisibleCenter()
    {
        var visible = Intersect(ImageRect, NativeMethods.GetDesktop());
        if (visible.Width <= 0 || visible.Height <= 0) return new Point(0.5, 0.5);
        return new Point(
            ((visible.Left + visible.Right) / 2.0 - _x) / _width,
            ((visible.Top + visible.Bottom) / 2.0 - _y) / _height);
    }

    /// <summary>Put the window over the on-screen part of the picture and line the picture up inside it.</summary>
    void ApplyLayout()
    {
        if (_hwnd == 0 || _width == 0) return;

        var image = ImageRect;
        var desktop = NativeMethods.GetDesktop();
        var window = Intersect(image, desktop);
        if (window.Width <= 0 || window.Height <= 0)
        {
            // Entirely off screen: park a tiny window just outside the same edge.
            const int size = (int)MinSize;
            window.Left = Math.Clamp(image.Left, desktop.Left - size, desktop.Right);
            window.Top = Math.Clamp(image.Top, desktop.Top - size, desktop.Bottom);
            window.Right = window.Left + size;
            window.Bottom = window.Top + size;
        }

        // Smoothing a screenful of enlarged picture halves the frame rate, so skip it while moving.
        if (_s.Scale > 1)
        {
            RenderOptions.SetBitmapScalingMode(Img, BitmapScalingMode.NearestNeighbor);
            _settled.Stop();
            _settled.Start();
        }

        // Place the picture first, so the resize below already lays out with the right offset.
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        Stage.Width = image.Width / dpi;
        Stage.Height = image.Height / dpi;
        Canvas.SetLeft(Stage, (image.Left - window.Left) / dpi);
        Canvas.SetTop(Stage, (image.Top - window.Top) / dpi);

        NativeMethods.SetWindowPos(_hwnd, 0, window.Left, window.Top, window.Width, window.Height,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
    }

    static NativeRect Intersect(NativeRect a, NativeRect b) => new()
    {
        Left = Math.Max(a.Left, b.Left),
        Top = Math.Max(a.Top, b.Top),
        Right = Math.Min(a.Right, b.Right),
        Bottom = Math.Min(a.Bottom, b.Bottom),
    };

    nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_WINDOWPOSCHANGING)
        {
            NativeMethods.KeepBelow(StayBelow, lParam); // clicking the picture would raise it otherwise
        }
        else if (msg == NativeMethods.WM_DISPLAYCHANGE)
        {
            Dispatcher.InvokeAsync(ApplyLayout); // resolution or monitors changed
        }
        return 0;
    }

    // ---------- placement helpers (physical pixels) ----------

    /// <summary>The whole picture, which can be larger than the screen or partly (even fully) outside it.</summary>
    internal NativeRect ImageRect
    {
        get
        {
            int left = (int)Math.Round(_x), top = (int)Math.Round(_y);
            return new NativeRect
            {
                Left = left,
                Top = top,
                Right = left + (int)Math.Round(_width),
                Bottom = top + (int)Math.Round(_height),
            };
        }
    }

    internal NativeRect GetWorkArea() => NativeMethods.GetWorkArea(ImageRect);

    public void MoveTo(double x, double y)
    {
        _x = x;
        _y = y;
        IsPlaced = true;
        ApplyLayout();
    }

    internal void CenterIn(NativeRect area) =>
        MoveTo(area.Left + (area.Width - _width) / 2, area.Top + (area.Height - _height) / 2);

    /// <summary>Bring a lost picture back to the middle of the nearest screen, at its current size.</summary>
    public void ResetPosition() => CenterIn(GetWorkArea());

    public void FitToScreen()
    {
        if (_s.Display is not { } image) return;
        var area = GetWorkArea();
        _s.Scale = Math.Min(area.Width * 0.9 / image.PixelWidth, area.Height * 0.9 / image.PixelHeight);
        CenterIn(area);
    }
    // ---------- mouse (only reaches us while unlocked) ----------

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_s.Locked || e.Handled) return;

        if (e.ClickCount == 2 && _settings.DoubleClickLocks)
        {
            _s.Locked = true;
            return;
        }
        // Not DragMove(): Windows pulls a window back when it is dropped past the top of the screen.
        NativeMethods.GetCursorPos(out _dragStartCursor);
        _dragStartPosition = new Point(_x, _y);
        _dragging = CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        NativeMethods.GetCursorPos(out var cursor);
        MoveTo(_dragStartPosition.X + cursor.X - _dragStartCursor.X, _dragStartPosition.Y + cursor.Y - _dragStartCursor.Y);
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

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_s.Locked) return;
        double notches = e.Delta / 120.0; // touchpads send fractions of a notch

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            _s.Opacity = Math.Round(_s.Opacity + _settings.OpacityStep * notches, 2);
            ShowToast($"不透明度 {_s.Opacity:P0}");
        }
        else
        {
            NativeMethods.GetCursorPos(out var cursor);
            _anchor = new Point((cursor.X - _x) / _width, (cursor.Y - _y) / _height);
            ChangeScale(_s.Scale * Math.Pow(1 + _settings.ZoomStep, notches));
        }
        e.Handled = true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (_s.Locked) return;
        BuildMenu().IsOpen = true;
        e.Handled = true;
    }

    void Grip_DragStarted(object sender, DragStartedEventArgs e)
    {
        NativeMethods.GetCursorPos(out _gripStartCursor);
        _gripStartScale = _s.Scale;
    }

    void Grip_DragDelta(object sender, DragDeltaEventArgs e)
    {
        // Use the absolute cursor position: the grip itself moves as the window grows.
        // The grip sits at the corner of the visible part, so measure from the picture's top-left
        // corner: the spot that was grabbed then follows the cursor even if the real corner is off screen.
        NativeMethods.GetCursorPos(out var cursor);
        double fx = (cursor.X - _x) / Math.Max(1, _gripStartCursor.X - _x);
        double fy = (cursor.Y - _y) / Math.Max(1, _gripStartCursor.Y - _y);
        _anchor = new Point(0, 0); // keep the top-left corner where it is
        ChangeScale(_gripStartScale * Math.Max(0.01, Math.Max(fx, fy)));
    }

    void ChangeScale(double scale)
    {
        _s.Scale = scale;
        _anchor = null; // already used, unless the scale hit its limit: don't leave a stale one behind
    }

    ContextMenu BuildMenu()
    {
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };

        void Item(string header, Action action, string? gesture = null, bool? isChecked = null, ItemsControl? parent = null)
        {
            var item = new MenuItem { Header = header, InputGestureText = gesture ?? "" };
            if (isChecked is bool c) { item.IsCheckable = true; item.IsChecked = c; }
            item.Click += (_, _) => action();
            (parent ?? menu).Items.Add(item);
        }

        Item("鎖定（滑鼠穿透）", () => _s.Locked = true, _hotkeys[HotkeyAction.Lock].ToString());
        menu.Items.Add(new Separator());
        Item("水平翻轉", () => _s.FlipH = !_s.FlipH, isChecked: _s.FlipH);
        Item("灰階", () => _s.Grayscale = !_s.Grayscale, isChecked: _s.Grayscale);
        var lineArt = new MenuItem { Header = "線稿模式" };
        void LineItem(string header, LineArtMode mode) =>
            Item(header, () => _s.LineMode = mode, isChecked: _s.LineMode == mode, parent: lineArt);
        LineItem("關閉", LineArtMode.Off);
        LineItem("只抽線條（彩圖、照片）", LineArtMode.ExtractLines);
        LineItem("白底變透明（線稿、掃描稿）", LineArtMode.RemoveWhite);
        menu.Items.Add(lineArt);
        Item("向右旋轉 90°", () => _s.Rotation += 90);
        Item("原始大小（100%）", () => _s.Scale = 1.0);
        Item("符合螢幕", FitToScreen);
        Item("回到原位", () => ResetRequested?.Invoke(), _hotkeys[HotkeyAction.Reset].ToString());
        menu.Items.Add(new Separator());
        Item("打開控制面板", () => PanelRequested?.Invoke());
        Item("隱藏圖片", () => _s.Visible = false);
        return menu;
    }

    // ---------- drag & drop a new picture onto the overlay ----------

    protected override void OnDragOver(DragEventArgs e)
    {
        e.Effects = !_s.Locked && ImageUtil.FirstImageFile(e.Data) != null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    protected override void OnDrop(DragEventArgs e)
    {
        if (!_s.Locked && ImageUtil.FirstImageFile(e.Data) is { } file)
            FileDropped?.Invoke(file);
        e.Handled = true;
    }

    // ---------- feedback ----------

    void UpdateBadge()
    {
        var key = _hotkeys[HotkeyAction.Lock];
        BadgeText.Text = key.IsNone ? "調整中" : $"調整中・{key} 鎖定";
    }

    public void ShowToast(string text)
    {
        if (!IsVisible || !_settings.ShowTips) return;
        ToastText.Text = text;
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1100))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1500))));
        ToastHost.BeginAnimation(OpacityProperty, fade);
    }

    // ---------- closing ----------

    /// <summary>Alt+F4 on the overlay only hides it; the control panel owns the app's lifetime.</summary>
    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            _s.Visible = false;
        }
        base.OnClosing(e);
    }

    static Brush CreateHitBrush()
    {
        var brush = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        brush.Freeze();
        return brush;
    }
}
