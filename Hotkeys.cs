using System.Windows.Input;

namespace RefOverlay;

public enum HotkeyAction { Lock = 1, ShowHide, MoreOpaque, LessOpaque, Reset, Snip, Peek, Timer }

/// <summary>A key with its modifiers. Key.None = no hotkey.</summary>
public readonly record struct Hotkey(ModifierKeys Modifiers, Key Key)
{
    public static readonly Hotkey None = new(ModifierKeys.None, Key.None);
    static readonly ModifierKeys[] Order = [ModifierKeys.Control, ModifierKeys.Alt, ModifierKeys.Shift, ModifierKeys.Windows];

    public bool IsNone => Key == Key.None;
    bool IsFunctionKey => Key is >= Key.F1 and <= Key.F24;

    /// <summary>Why this can't be a system-wide hotkey, or null if it can.</summary>
    public string? Problem =>
        IsNone || IsFunctionKey || (Modifiers & ~ModifierKeys.Shift) != 0 ? null
            : "要搭配 Ctrl、Alt 或 Win（F1～F24 可以單獨用），不然平常打字會誤觸。";

    /// <summary>Ctrl+Z and the like would stop working in the drawing program.</summary>
    public bool LikelyTaken => !IsNone && !IsFunctionKey && Modifiers is ModifierKeys.Control or ModifierKeys.Alt
        or (ModifierKeys.Control | ModifierKeys.Shift);

    /// <summary>For people: Ctrl+Alt+↑</summary>
    public override string ToString() => IsNone ? "" : Prefix() + Key switch
    {
        Key.Up => "↑",
        Key.Down => "↓",
        Key.Left => "←",
        Key.Right => "→",
        >= Key.D0 and <= Key.D9 => ((char)('0' + (Key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => "數字鍵" + (Key - Key.NumPad0),
        Key.PageUp => "PageUp",
        Key.PageDown => "PageDown",
        Key.Return => "Enter",
        Key.Back => "Backspace",
        Key.Snapshot => "PrintScreen",
        Key.OemPlus => "=",
        Key.OemMinus => "-",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.OemSemicolon => ";",
        Key.OemQuotes => "'",
        Key.OemQuestion => "/",
        Key.OemPipe => "\\",
        Key.OemTilde => "`",
        _ => Key.ToString(),
    };

    /// <summary>For the settings file: Ctrl+Alt+Up</summary>
    public string Save() => IsNone ? "" : Prefix() + Key;

    public static bool TryParse(string? text, out Hotkey hotkey)
    {
        hotkey = None;
        if (text == null) return false;
        if (text.Length == 0) return true;
        string[] parts = text.Split('+');
        var modifiers = ModifierKeys.None;
        foreach (string part in parts[..^1])
        {
            var modifier = Order.FirstOrDefault(m => NameOf(m) == part);
            if (modifier == ModifierKeys.None) return false;
            modifiers |= modifier;
        }
        if (!Enum.TryParse(parts[^1], out Key key) || !Enum.IsDefined(key)) return false;
        hotkey = new Hotkey(modifiers, key);
        return hotkey.Problem == null;
    }

    string Prefix()
    {
        var modifiers = Modifiers;
        return string.Concat(Order.Where(m => modifiers.HasFlag(m)).Select(m => NameOf(m) + "+"));
    }

    static string NameOf(ModifierKeys modifier) => modifier switch
    {
        ModifierKeys.Control => "Ctrl",
        ModifierKeys.Windows => "Win",
        _ => modifier.ToString(),
    };
}

/// <summary>The system-wide hotkeys: what they are set to, and registering them with Windows.</summary>
public sealed class HotkeyManager
{
    const ModifierKeys CtrlAlt = ModifierKeys.Control | ModifierKeys.Alt;

    static readonly Dictionary<HotkeyAction, Hotkey> Defaults = new()
    {
        [HotkeyAction.Lock] = new(CtrlAlt, Key.L),
        [HotkeyAction.ShowHide] = new(CtrlAlt, Key.H),
        [HotkeyAction.Peek] = new(CtrlAlt, Key.Q),
        [HotkeyAction.MoreOpaque] = new(CtrlAlt, Key.Up),
        [HotkeyAction.LessOpaque] = new(CtrlAlt, Key.Down),
        [HotkeyAction.Reset] = new(CtrlAlt, Key.Home),
        [HotkeyAction.Snip] = new(CtrlAlt, Key.Insert),
        [HotkeyAction.Timer] = new(CtrlAlt, Key.End),
    };

    public static IEnumerable<HotkeyAction> Actions => Defaults.Keys;

    readonly Dictionary<string, string> _saved;
    readonly Dictionary<HotkeyAction, Hotkey> _keys = new();
    readonly HashSet<HotkeyAction> _registered = [];
    nint _hwnd;

    /// <param name="saved">The settings entry; only changes from the defaults are kept in it.</param>
    public HotkeyManager(Dictionary<string, string> saved)
    {
        _saved = saved;
        foreach (var action in Actions)
            _keys[action] = saved.TryGetValue(action.ToString(), out string? text) && Hotkey.TryParse(text, out var key)
                ? key : Defaults[action];
    }

    public event Action? Changed;

    public Hotkey this[HotkeyAction action] => _keys[action];

    /// <summary>Set, but some other program already owns it.</summary>
    public bool IsBlocked(HotkeyAction action) => !_keys[action].IsNone && !_registered.Contains(action);

    public static string NameOf(HotkeyAction action) => action switch
    {
        HotkeyAction.Lock => "鎖定／解鎖",
        HotkeyAction.ShowHide => "顯示／隱藏圖片和透視線",
        HotkeyAction.Peek => "按住比對（放開恢復）",
        HotkeyAction.MoreOpaque => "提高不透明度",
        HotkeyAction.LessOpaque => "降低不透明度",
        HotkeyAction.Reset => "圖片回到原位",
        HotkeyAction.Snip => "框選螢幕截圖",
        HotkeyAction.Timer => "計時開始／暫停",
        _ => action.ToString(),
    };

    /// <summary>Is the hotkey still physically held down? Windows only reports the press, not the release.</summary>
    public bool IsHeld(HotkeyAction action)
    {
        const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
        var (modifiers, key) = _keys[action];
        return key != Key.None && NativeMethods.IsKeyDown(KeyInterop.VirtualKeyFromKey(key)) &&
            (!modifiers.HasFlag(ModifierKeys.Shift) || NativeMethods.IsKeyDown(VK_SHIFT)) &&
            (!modifiers.HasFlag(ModifierKeys.Control) || NativeMethods.IsKeyDown(VK_CONTROL)) &&
            (!modifiers.HasFlag(ModifierKeys.Alt) || NativeMethods.IsKeyDown(VK_MENU)) &&
            (!modifiers.HasFlag(ModifierKeys.Windows) || NativeMethods.IsKeyDown(VK_LWIN) || NativeMethods.IsKeyDown(VK_RWIN));
    }

    /// <summary>"text（Ctrl+Alt+L）", or just the text when there is no hotkey.</summary>
    public string Label(string text, HotkeyAction action) => _keys[action].IsNone ? text : $"{text}（{_keys[action]}）";

    public void Attach(nint hwnd)
    {
        _hwnd = hwnd;
        Resume();
    }

    /// <summary>Let go of all hotkeys, e.g. while the user is pressing a new one.</summary>
    public void Suspend()
    {
        foreach (var action in _registered) NativeMethods.UnregisterHotKey(_hwnd, (int)action);
        _registered.Clear();
    }

    public void Resume()
    {
        Suspend();
        foreach (var action in Actions) Register(action);
        Changed?.Invoke();
    }

    /// <summary>Returns what went wrong, or null. On failure the old hotkey stays.</summary>
    public string? Set(HotkeyAction action, Hotkey hotkey)
    {
        if (hotkey.Problem is { } problem) return problem;
        if (!hotkey.IsNone)
        {
            foreach (var other in Actions)
                if (other != action && _keys[other] == hotkey)
                    return $"{hotkey} 已經給「{NameOf(other)}」用了。";
        }

        var old = _keys[action];
        if (_registered.Remove(action)) NativeMethods.UnregisterHotKey(_hwnd, (int)action);
        _keys[action] = hotkey;
        string? error = null;
        if (!hotkey.IsNone && !Register(action))
        {
            _keys[action] = old;
            Register(action);
            error = $"{hotkey} 已經被其他程式占用，換一組試試。";
        }
        else if (hotkey == Defaults[action]) _saved.Remove(action.ToString());
        else _saved[action.ToString()] = hotkey.Save();

        Changed?.Invoke();
        return error;
    }

    public void ResetToDefaults()
    {
        _saved.Clear();
        foreach (var (action, key) in Defaults) _keys[action] = key;
        Resume();
    }

    bool Register(HotkeyAction action)
    {
        var hotkey = _keys[action];
        if (_hwnd == 0 || hotkey.IsNone) return false;
        // ModifierKeys has the same bit values as the MOD_ constants.
        bool ok = NativeMethods.RegisterHotKey(_hwnd, (int)action, (uint)hotkey.Modifiers | NativeMethods.MOD_NOREPEAT,
            (uint)KeyInterop.VirtualKeyFromKey(hotkey.Key));
        if (ok) _registered.Add(action);
        return ok;
    }
}
