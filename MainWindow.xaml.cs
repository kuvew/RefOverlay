using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace RefOverlay;

/// <summary>The control panel: pick the image, set opacity/size, lock, and the global hotkeys.</summary>
public partial class MainWindow : Window
{
    const string AppName = "繪圖參考疊圖";

    readonly OverlayState _s;
    readonly OverlayWindow _overlay;
    readonly GuidesWindow _guides;
    readonly SketchTimer _timer;
    readonly ClockWindow _clock;
    readonly AppSettings _settings;
    readonly string? _startupPath;
    readonly HotkeyManager _hotkeys;
    SettingsWindow? _settingsWindow;
    nint _hwnd;

    // What the show/hide hotkey hid, so the next press brings back exactly that.
    bool _restoreImage, _restoreGuides;
    bool _snipping;

    // Runs while the compare hotkey is held; _peekUndo puts things back on release.
    readonly DispatcherTimer _peekTimer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
    Action? _peekUndo;

    internal bool IsClosing { get; private set; }

    public MainWindow(string? startupPath)
    {
        _startupPath = startupPath;
        _settings = AppSettings.Load();
        _s = new OverlayState { Guides = _settings.Guides ??= new GuidesState() };

        _hotkeys = new HotkeyManager(_settings.Hotkeys ??= new());

        InitializeComponent();
        ThemeMode = _settings.ThemeMode;
        DataContext = _s;

        _s.Opacity = _settings.Opacity;
        _s.FlipH = _settings.FlipH;
        _s.Grayscale = _settings.Grayscale;
        _s.LineMode = _settings.LineMode;
        _s.LineColor = _settings.LineColor;
        _s.LineStrength = _settings.LineStrength;
        PanelTopmostBox.IsChecked = _settings.PanelTopmost;
        foreach (var fold in Folds) fold.IsChecked = !_settings.FoldedSections.Contains(fold.Name);
        RestorePanelPosition();
        LocationChanged += (_, _) => FitPanelToScreen();
        SizeChanged += (_, e) =>
        {
            // Later, because the window itself only grows after this event.
            if (e.NewSize.Height > e.PreviousSize.Height) Dispatcher.InvokeAsync(KeepPanelOnScreen, DispatcherPriority.Background);
        };

        // Not owned by this window on purpose: minimizing the panel must not hide the overlay.
        _overlay = new OverlayWindow(_s, _settings, _hotkeys);
        _overlay.FileDropped += LoadFromPath;
        _overlay.PanelRequested += BringPanelToFront;
        _overlay.ResetRequested += ResetPosition;

        _guides = new GuidesWindow(_s);
        _timer = new SketchTimer(_settings);
        TimerRow.DataContext = _timer;
        _clock = new ClockWindow(_s, _timer, _settings);
        _clock.IsVisibleChanged += (_, _) => { if (!IsClosing) UpdatePanelTopmost(); };

        _s.PropertyChanged += OnStateChanged;
        _s.Guides.PropertyChanged += OnGuidesChanged;
        _peekTimer.Tick += (_, _) => { if (!_hotkeys.IsHeld(HotkeyAction.Peek)) EndPeek(); };
        _hotkeys.Changed += UpdateHotkeyTexts;
        UpdateHotkeyTexts();
        UpdateFileText();

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            _clock.Place(NativeMethods.GetWorkArea(_hwnd));
            OpenStartupImage();
            if (_s.Guides.On) _s.Guides.Visible = true;
            _guides.Refresh();
            UpdateLockUi();
            UpdatePanelTopmost();
        };
        Closing += OnClosing;
    }

    // ---------- startup / shutdown ----------

    void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd).AddHook(WndProc);

        _hotkeys.Attach(_hwnd);
        FitPanelToScreen();
        UpdatePanelTopmost();
    }

    void OpenStartupImage()
    {
        if (!string.IsNullOrEmpty(_startupPath) && File.Exists(_startupPath))
        {
            LoadFromPath(_startupPath);
            return;
        }

        // Bring back last session's picture, size and position.
        if (!_settings.RestoreLastImage) return;
        string? path = _settings.ImagePath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

        BitmapSource image;
        try { image = ImageUtil.Load(path); }
        catch { return; }

        _s.SetImage(image, path, _settings.Rotation, _settings.Scale);

        var placed = false;
        if (_settings.OverlayX is int x && _settings.OverlayY is int y)
        {
            var size = _overlay.ImageRect;
            var saved = new NativeRect { Left = x, Top = y, Right = x + size.Width, Bottom = y + size.Height };
            if (NativeMethods.IsOnAnyMonitor(saved))
            {
                _overlay.MoveTo(x, y);
                placed = true;
            }
        }
        if (!placed) _overlay.CenterIn(NativeMethods.GetWorkArea(_hwnd));

        _s.Visible = _settings.ImageVisible || !_s.Guides.On;
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        IsClosing = true;
        EndPeek();
        _settingsWindow?.Close();
        _hotkeys.Suspend();
        SaveSettings();

        _timer.Stop();
        _clock.Close();
        _guides.Close();
        _overlay.ForceClose();
    }

    void SaveSettings()
    {
        if (_s.HasImage) // otherwise keep what was remembered
        {
            _settings.ImageVisible = _s.Visible || !_s.Guides.Showing;
            _settings.ImagePath = _s.ImagePath;
            _settings.Rotation = _s.Rotation;
            _settings.Scale = _s.Scale;
        }
        _settings.Opacity = _s.Opacity;
        _settings.FlipH = _s.FlipH;
        _settings.Grayscale = _s.Grayscale;
        _settings.LineMode = _s.LineMode;
        _settings.LineColor = _s.LineColor;
        _settings.LineStrength = _s.LineStrength;
        if (_overlay.IsPlaced)
        {
            var r = _overlay.ImageRect;
            _settings.OverlayX = r.Left;
            _settings.OverlayY = r.Top;
        }
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        _settings.PanelLeft = bounds.Left;
        _settings.PanelTop = bounds.Top;
        _settings.PanelTopmost = PanelTopmostBox.IsChecked == true;
        _settings.FoldedSections = Folds.Where(f => f.IsChecked != true).Select(f => f.Name).ToList();
        _settings.Save();
    }

    ToggleButton[] Folds => [FoldImage, FoldLineArt, FoldGuides];

    /// <summary>Never taller than the screen it is on; past that the panel scrolls.</summary>
    void FitPanelToScreen()
    {
        if (_hwnd == 0 || WindowState == WindowState.Minimized) return;
        MaxHeight = NativeMethods.GetWorkArea(_hwnd).Height / VisualTreeHelper.GetDpi(this).DpiScaleY;
    }

    /// <summary>Unfolding a section near the bottom of the screen moves the panel up to make room.</summary>
    void KeepPanelOnScreen()
    {
        if (_hwnd == 0 || WindowState == WindowState.Minimized) return;
        NativeMethods.GetWindowRect(_hwnd, out var panel);
        var area = NativeMethods.GetWorkArea(_hwnd);
        if (panel.Bottom <= area.Bottom) return;
        NativeMethods.SetWindowPos(_hwnd, 0, panel.Left, Math.Max(area.Top, area.Bottom - panel.Height), 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
    }

    void RestorePanelPosition()
    {
        if (_settings.PanelLeft is double left && _settings.PanelTop is double top &&
            left >= SystemParameters.VirtualScreenLeft - 50 &&
            top >= SystemParameters.VirtualScreenTop - 10 &&
            left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
            top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    // ---------- global hotkeys ----------

    nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_DISPLAYCHANGE) Dispatcher.InvokeAsync(FitPanelToScreen);
        if (msg != NativeMethods.WM_HOTKEY) return 0;
        handled = true;
        if (_snipping) return 0;
        var action = (HotkeyAction)(int)wParam;
        if (action == HotkeyAction.Snip)
        {
            SnipScreen();
            return 0;
        }
        if (action == HotkeyAction.Timer)
        {
            _timer.Toggle();
            return 0;
        }
        if (!_s.HasContent) return 0;
        var guides = _s.Guides;

        switch (action)
        {
            case HotkeyAction.Lock:
                if (!_s.ImageShowing && !guides.Showing) ToggleAll();
                _s.Locked = !_s.Locked;
                break;
            case HotkeyAction.ShowHide:
                ToggleAll();
                break;
            case HotkeyAction.Peek:
                BeginPeek();
                break;
            case HotkeyAction.MoreOpaque:
            case HotkeyAction.LessOpaque:
                double step = action == HotkeyAction.MoreOpaque ? _settings.OpacityStep : -_settings.OpacityStep;
                if (!_s.ImageShowing)
                {
                    guides.Opacity = Math.Round(guides.Opacity + step, 2);
                    break;
                }
                _s.Opacity = Math.Round(_s.Opacity + step, 2);
                _overlay.ShowToast($"不透明度 {_s.Opacity:P0}");
                break;
            case HotkeyAction.Reset:
                ResetPosition();
                break;
        }
        return 0;
    }

    /// <summary>
    /// While the hotkey is held: hide the picture and lines to see the bare drawing, or, if they are
    /// switched off, show them for a moment.
    /// </summary>
    void BeginPeek()
    {
        if (_peekUndo != null) return;
        if (_s.ImageShowing || _s.Guides.Showing)
        {
            // Cloaking is instant and changes nothing else: no redraw, no focus or z-order change.
            NativeMethods.SetCloaked(_overlay.Handle, true);
            NativeMethods.SetCloaked(_guides.Handle, true);
            _peekUndo = () =>
            {
                NativeMethods.SetCloaked(_overlay.Handle, false);
                NativeMethods.SetCloaked(_guides.Handle, false);
            };
        }
        else
        {
            ToggleAll();
            _peekUndo = () => { if (_s.ImageShowing || _s.Guides.Showing) ToggleAll(); };
        }
        _peekTimer.Start();
    }

    void EndPeek()
    {
        _peekTimer.Stop();
        var undo = _peekUndo;
        _peekUndo = null;
        undo?.Invoke();
    }

    /// <summary>Hide the picture and the perspective lines together, or bring back what was hidden.</summary>
    void ToggleAll()
    {
        if (_s.ImageShowing || _s.Guides.Showing)
        {
            _restoreImage = _s.ImageShowing;
            _restoreGuides = _s.Guides.Showing;
            _s.Visible = _s.Guides.Visible = false;
            return;
        }
        // Nothing remembered that still exists: show whatever there is.
        bool all = !(_restoreImage && _s.HasImage) && !(_restoreGuides && _s.Guides.On);
        _s.Visible = all || _restoreImage;
        _s.Guides.Visible = all || _restoreGuides;
    }

    // ---------- loading pictures ----------

    void LoadFromPath(string path)
    {
        BitmapSource image;
        try
        {
            image = ImageUtil.Load(path);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"無法開啟這張圖片：\n{path}\n\n{ex.Message}", AppName,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ShowNewImage(image, path);
    }

    void ShowNewImage(BitmapSource image, string path)
    {
        // First picture: center it on the panel's screen. Later pictures replace the old one in place.
        bool firstPlacement = !_overlay.IsPlaced || !_s.Visible;
        var area = firstPlacement ? NativeMethods.GetWorkArea(_hwnd) : _overlay.GetWorkArea();
        double fit = Math.Min(area.Width * 0.85 / image.PixelWidth, area.Height * 0.85 / image.PixelHeight);

        _s.SetImage(image, path, rotation: 0, scale: Math.Min(1.0, fit));
        if (firstPlacement || !NativeMethods.IsOnAnyMonitor(_overlay.ImageRect)) _overlay.CenterIn(area);
        AvoidPanel();

        _s.Locked = false; // let the user position the new picture first
        _s.Visible = true;
    }

    /// <summary>A small picture can land right behind this panel, as if nothing had appeared: put it beside the panel.</summary>
    void AvoidPanel()
    {
        if (WindowState == WindowState.Minimized) return;
        NativeMethods.GetWindowRect(_hwnd, out var panel);
        var image = _overlay.ImageRect;
        double coveredWidth = Math.Min(image.Right, panel.Right) - Math.Max(image.Left, panel.Left);
        double coveredHeight = Math.Min(image.Bottom, panel.Bottom) - Math.Max(image.Top, panel.Top);
        if (coveredWidth <= 0 || coveredHeight <= 0 ||
            coveredWidth * coveredHeight < 0.5 * image.Width * image.Height) return;

        var area = NativeMethods.GetWorkArea(panel);
        int leftRoom = panel.Left - area.Left, rightRoom = area.Right - panel.Right;
        double x = leftRoom >= rightRoom ? panel.Left - 24 - image.Width : panel.Right + 24;
        _overlay.MoveTo(Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - image.Width)), image.Top);
    }

    void OpenImage()
    {
        var dialog = new OpenFileDialog { Title = "選擇參考圖片", Filter = ImageUtil.OpenFilter };
        if (_s.ImagePath is { } current && !IsOwnImage(current) &&
            Path.GetDirectoryName(current) is { } folder && Directory.Exists(folder))
        {
            dialog.InitialDirectory = folder;
        }
        if (dialog.ShowDialog(this) == true) LoadFromPath(dialog.FileName);
    }

    void PasteImage()
    {
        try
        {
            var (image, file) = ImageUtil.ReadClipboard();
            if (file != null)
            {
                LoadFromPath(file);
                return;
            }
            if (image == null)
            {
                MessageBox.Show(this,
                    "剪貼簿裡沒有圖片。\n\n可以先在網頁圖片上按右鍵「複製圖片」，或用 Win + Shift + S 截圖，再按「貼上剪貼簿圖片」。",
                    AppName, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string saved = AppSettings.ClipboardImagePath;
            ImageUtil.SavePng(image, saved);
            ShowNewImage(image, saved);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"讀取剪貼簿失敗：\n{ex.Message}", AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Let the user drag a box on the screen and use what is inside as the picture.</summary>
    async void SnipScreen()
    {
        if (_snipping) return;
        _snipping = true;
        nint before = NativeMethods.GetForegroundWindow();

        // Our own windows must not end up in the screenshot.
        var hidden = Application.Current.Windows.Cast<Window>()
            .Select(w => new WindowInteropHelper(w).Handle)
            .Where(h => h != 0 && NativeMethods.IsWindowVisible(h)).ToList();
        BitmapSource? picked = null;
        try
        {
            NativeMethods.DisableTransitions(_hwnd);
            foreach (nint h in hidden) NativeMethods.SetShown(h, false);
            await Task.Delay(60);
            NativeMethods.DwmFlush();
            NativeMethods.DwmFlush();

            var desktop = NativeMethods.GetDesktop();
            var snip = new SnipWindow(NativeMethods.CaptureScreen(desktop), desktop);
            snip.ShowDialog();
            picked = snip.Result;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"截圖失敗：\n{ex.Message}", AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            foreach (nint h in hidden) NativeMethods.SetShown(h, true);
            _snipping = false;
            if (before != 0) NativeMethods.SetForegroundWindow(before); // back to the drawing program
        }

        if (picked == null) return;
        try
        {
            ImageUtil.SavePng(picked, AppSettings.ScreenshotPath); // so it is still there next time
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still usable now, just not remembered.
        }
        ShowNewImage(picked, AppSettings.ScreenshotPath);
    }

    static bool IsSamePath(string? a, string b) =>
        a != null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>A pasted picture or screenshot, which lives in our own settings folder.</summary>
    static bool IsOwnImage(string? path) =>
        IsSamePath(path, AppSettings.ClipboardImagePath) || IsSamePath(path, AppSettings.ScreenshotPath);

    // ---------- UI ----------

    void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(OverlayState.Locked):
                UpdateLockUi();
                UpdatePanelTopmost();
                break;
            case nameof(OverlayState.Visible):
            case nameof(OverlayState.HasImage):
                UpdateLockUi();
                UpdatePanelTopmost();
                break;
            case nameof(OverlayState.Display):
            case nameof(OverlayState.ImagePath):
                UpdateFileText();
                break;
        }
    }

    void OnGuidesChanged(object? sender, PropertyChangedEventArgs e)
    {
        var guides = _s.Guides;
        switch (e.PropertyName)
        {
            case nameof(GuidesState.Mode):
                if (guides.On)
                {
                    if (guides.ScreenWidth <= 0) PlaceGuides();
                    guides.Visible = true;
                    _s.Locked = false; // the vanishing points need placing first
                }
                break;
            case nameof(GuidesState.Visible):
                break;
            default:
                return;
        }
        UpdateLockUi();
        UpdatePanelTopmost();
    }

    void PlaceGuides()
    {
        NativeMethods.GetWindowRect(_hwnd, out var panel);
        _s.Guides.PlaceOn(NativeMethods.GetWorkArea(_hwnd), panel);
    }

    /// <summary>Every place on the panel that mentions a hotkey.</summary>
    void UpdateHotkeyTexts()
    {
        SnipButton.Content = _hotkeys.Label("框選螢幕截圖", HotkeyAction.Snip);
        TimerButton.ToolTip = _hotkeys.Label("開始或暫停倒數", HotkeyAction.Timer);
        ResetButton.ToolTip = _hotkeys.Label("把圖片移回螢幕正中央，大小不變", HotkeyAction.Reset);
        HotkeyHelp.Text = string.Join("\n", HotkeyManager.Actions.Where(a => !_hotkeys[a].IsNone)
            .Select(a => $"{_hotkeys[a]}　{HotkeyManager.NameOf(a)}"));

        var blocked = HotkeyManager.Actions.Where(a => _hwnd != 0 && _hotkeys.IsBlocked(a)).Select(a => _hotkeys[a].ToString()).ToList();
        HotkeyWarning.Text = $"這些快速鍵已被其他程式（或另一個開著的疊圖工具）占用，可以在設定裡換一組：{string.Join("、", blocked)}";
        HotkeyWarning.Visibility = blocked.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateLockUi();
    }

    void OpenSettings()
    {
        if (_settingsWindow != null)
        {
            _settingsWindow.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow(_settings, _hotkeys) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        _settingsWindow.ThemeChanged += () => ThemeMode = _settings.ThemeMode;
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            if (!IsClosing) SaveSettings();
        };
        _settingsWindow.Show();
    }

    void UpdateLockUi()
    {
        var key = _hotkeys[HotkeyAction.Lock];
        if (_s.Locked)
        {
            LockIcon.Text = "\uE72E"; // Lock
            LockTitle.Text = _s.Guides.Showing ? "已鎖定：滑鼠會直接穿過去" : "已鎖定：滑鼠會穿過圖片";
            LockHint.Text = key.IsNone ? "現在可以直接畫。按這裡解鎖" : $"現在可以直接畫。按這裡或 {key} 解鎖";
        }
        else
        {
            LockIcon.Text = "\uE785"; // Unlock
            LockTitle.Text = !_s.Guides.Showing ? "調整中：可以拖曳、縮放圖片"
                : _s.ImageShowing ? "調整中：可以拖圖片和消失點" : "調整中：可以拖曳消失點";
            LockHint.Text = key.IsNone ? "擺好位置後，按這裡鎖定" : $"擺好位置後，按這裡或 {key} 鎖定";
        }
    }

    void UpdateFileText()
    {
        if (_s.Display is not { } image)
        {
            FileText.Text = "還沒有圖片：按「選擇圖片」，或直接把圖片檔拖進這個視窗。";
            return;
        }
        string name = IsSamePath(_s.ImagePath, AppSettings.ClipboardImagePath) ? "剪貼簿圖片"
            : IsSamePath(_s.ImagePath, AppSettings.ScreenshotPath) ? "螢幕截圖"
            : Path.GetFileName(_s.ImagePath) ?? "";
        FileText.Text = $"{name}　（{image.PixelWidth} × {image.PixelHeight}）";
    }

    /// <summary>
    /// The picture can cover the whole screen and catches clicks while it is being adjusted,
    /// so the panel has to sit above it then. Once locked, only the checkbox decides.
    /// </summary>
    void UpdatePanelTopmost()
    {
        if (_hwnd == 0) return;
        const uint keepPlace = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE;

        bool adjusting = (_s.ImageShowing || _s.Guides.Showing) && !_s.Locked;
        nint above = 0; // the lowest of our windows that the next one has to stay under
        if (adjusting || PanelTopmostBox.IsChecked == true)
        {
            Topmost = true;
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, keepPlace);
            above = _hwnd;
        }
        else if (Topmost)
        {
            _clock.StayBelow = _guides.StayBelow = _overlay.StayBelow = 0;
            nint foreground = NativeMethods.GetForegroundWindow();
            Topmost = false;
            // That leaves the panel above every normal window: tuck it behind the app being drawn in.
            if (foreground != 0 && foreground != _hwnd && foreground != _overlay.Handle &&
                (NativeMethods.GetExStyle(foreground) & NativeMethods.WS_EX_TOPMOST) == 0)
            {
                NativeMethods.SetWindowPos(_hwnd, foreground, 0, 0, 0, 0, keepPlace);
            }
        }

        // From top to bottom: panel, countdown clock, perspective lines, picture.
        _clock.StayBelow = above;
        if (_timer.IsOn)
        {
            NativeMethods.BringForward(_clock.Handle);
            above = _clock.Handle;
        }
        _guides.StayBelow = above;
        if (_s.Guides.Showing)
        {
            _guides.BringForward();
            above = _guides.Handle;
        }
        _overlay.StayBelow = above;
        if (_s.ImageShowing && above != 0) NativeMethods.BringForward(_overlay.Handle);
    }

    /// <summary>Bring the picture back to the middle of the screen, wherever it went.</summary>
    void ResetPosition()
    {
        if (!_s.HasImage) return;
        _overlay.ResetPosition();
        AvoidPanel();
        _s.Visible = true;
        _overlay.ShowToast("已回到原位");
    }

    void BringPanelToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    void Open_Click(object sender, RoutedEventArgs e) => OpenImage();
    void Paste_Click(object sender, RoutedEventArgs e) => PasteImage();
    void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();
    void TimerToggle_Click(object sender, RoutedEventArgs e) => _timer.Toggle();
    void TimerStop_Click(object sender, RoutedEventArgs e) => _timer.Stop();
    void Snip_Click(object sender, RoutedEventArgs e) => SnipScreen();
    void ActualSize_Click(object sender, RoutedEventArgs e) => _s.Scale = 1.0;
    void Fit_Click(object sender, RoutedEventArgs e) => _overlay.FitToScreen();
    void Reset_Click(object sender, RoutedEventArgs e) => ResetPosition();
    void ResetGuides_Click(object sender, RoutedEventArgs e) => PlaceGuides();
    void PanelTopmost_Changed(object sender, RoutedEventArgs e) => UpdatePanelTopmost();
    void Rotate_Click(object sender, RoutedEventArgs e) => _s.Rotation += 90;

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.V) { PasteImage(); e.Handled = true; }
        else if (e.Key == Key.O) { OpenImage(); e.Handled = true; }
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        e.Effects = ImageUtil.FirstImageFile(e.Data) != null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    protected override void OnDrop(DragEventArgs e)
    {
        if (ImageUtil.FirstImageFile(e.Data) is { } file) LoadFromPath(file);
        e.Handled = true;
    }
}
