using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace RefOverlay;

/// <summary>Hotkeys and preferences. Every change takes effect at once; there is nothing to confirm.</summary>
public partial class SettingsWindow : Window
{
    static readonly Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0x68, 0x3A));

    readonly AppSettings _settings;
    readonly HotkeyManager _hotkeys;
    readonly Dictionary<HotkeyAction, (Button Key, Button Clear)> _rows = new();

    HotkeyAction? _capturing;
    Hotkey _pressed;

    public event Action? ThemeChanged;

    public SettingsWindow(AppSettings settings, HotkeyManager hotkeys)
    {
        _settings = settings;
        _hotkeys = hotkeys;
        InitializeComponent();
        DataContext = settings;
        ThemeMode = settings.ThemeMode;

        foreach (var action in HotkeyManager.Actions) AddRow(action);
        UpdateRows();
        _hotkeys.Changed += UpdateRows;
        Closed += (_, _) =>
        {
            StopCapture();
            _hotkeys.Changed -= UpdateRows;
        };
        Deactivated += (_, _) => StopCapture();
    }

    void AddRow(HotkeyAction action)
    {
        string name = HotkeyManager.NameOf(action);
        var key = new Button { Width = 190, Margin = new Thickness(0, 0, 6, 0) };
        key.Click += (_, _) => StartCapture(action);
        var clear = new Button
        {
            Content = new TextBlock { Text = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12 },
            ToolTip = "不要這個快速鍵",
        };
        clear.Click += (_, _) =>
        {
            StopCapture();
            _hotkeys.Set(action, Hotkey.None);
            Say($"「{name}」已經沒有快速鍵。");
        };
        AutomationProperties.SetName(clear, "清除 " + name);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { key, clear } };
        DockPanel.SetDock(buttons, Dock.Right);
        HotkeyRows.Children.Add(new DockPanel
        {
            Margin = new Thickness(0, 3, 0, 3),
            Children = { buttons, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center } },
        });
        _rows[action] = (key, clear);
    }

    void UpdateRows()
    {
        foreach (var (action, row) in _rows)
        {
            var hotkey = _hotkeys[action];
            bool blocked = _capturing == null && _hotkeys.IsBlocked(action);
            string text = _capturing == action ? "請按新的組合…" : hotkey.IsNone ? "未設定" : blocked ? $"{hotkey}（被占用）" : hotkey.ToString();
            row.Key.Content = text;
            AutomationProperties.SetName(row.Key, $"{HotkeyManager.NameOf(action)}：{text}");
            if (blocked) row.Key.Foreground = ErrorBrush;
            else row.Key.ClearValue(ForegroundProperty);
            row.Clear.IsEnabled = !hotkey.IsNone;
        }
    }

    void Say(string text, bool error = false)
    {
        Message.Text = text;
        if (error) Message.Foreground = ErrorBrush;
        else Message.ClearValue(TextBlock.ForegroundProperty);
    }

    // ---------- pressing a new hotkey ----------

    void StartCapture(HotkeyAction action)
    {
        _capturing = action;
        _pressed = Hotkey.None;
        _hotkeys.Suspend(); // otherwise the current hotkeys would fire instead of reaching us
        UpdateRows();
        Say("按下新的組合，或按 Esc 取消。");
    }

    void StopCapture()
    {
        if (_capturing == null) return;
        _capturing = null;
        Say("");
        _hotkeys.Resume();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (_capturing == null)
        {
            if (e.Key == Key.Escape) Close();
            return;
        }
        e.Handled = true;

        var key = RealKey(e);
        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None) StopCapture();
        else if (!IsModifier(key)) _pressed = new Hotkey(Keyboard.Modifiers, key);
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        if (_capturing is not { } action) return;
        e.Handled = true;

        // Windows only reports PrintScreen when it is let go.
        if (_pressed.IsNone && RealKey(e) == Key.Snapshot) _pressed = new Hotkey(Keyboard.Modifiers, Key.Snapshot);
        // Ctrl, Alt… came and went without a key: another program's hotkey swallowed it before it got here.
        if (_pressed.IsNone && IsModifier(RealKey(e)) && Keyboard.Modifiers == ModifierKeys.None)
            Say("沒有收到完整的組合。如果你有按到別的鍵，代表那組已經被其他程式占用，換一組試試。", error: true);
        // Wait for the key to be released: set while still held down, the new hotkey would fire right away.
        if (_pressed.IsNone || RealKey(e) != _pressed.Key) return;

        var hotkey = _pressed;
        StopCapture();
        if (_hotkeys.Set(action, hotkey) is { } error)
            Say(error, error: true);
        else if (hotkey.LikelyTaken)
            Say($"已設定。提醒：在繪圖軟體裡按 {hotkey} 會變成觸發這個工具，原本的功能會用不到。");
        else
            Say($"「{HotkeyManager.NameOf(action)}」改成 {hotkey}。");
    }

    static Key RealKey(KeyEventArgs e) => e.Key switch
    {
        Key.System => e.SystemKey, // with Alt held
        Key.ImeProcessed => e.ImeProcessedKey, // with a Chinese input method on
        _ => e.Key,
    };

    static bool IsModifier(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.None or Key.DeadCharProcessed;

    // ---------- the rest ----------

    void Theme_Changed(object sender, SelectionChangedEventArgs e)
    {
        ThemeMode = _settings.ThemeMode;
        ThemeChanged?.Invoke();
    }

    void Defaults_Click(object sender, RoutedEventArgs e)
    {
        StopCapture();
        _settings.ResetPreferences();
        DataContext = null; // plain settings object: rebind to show the new values
        DataContext = _settings;
        _hotkeys.ResetToDefaults();
        ThemeMode = _settings.ThemeMode;
        ThemeChanged?.Invoke();
        Say("快速鍵和這一頁的設定都恢復預設值了。");
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
