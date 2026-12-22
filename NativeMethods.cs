using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RefOverlay;

[StructLayout(LayoutKind.Sequential)]
internal struct NativeRect
{
    public int Left, Top, Right, Bottom;
    public readonly int Width => Right - Left;
    public readonly int Height => Bottom - Top;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativePoint
{
    public int X, Y;
}

/// <summary>Win32 calls. All coordinates here are physical screen pixels.</summary>
internal static class NativeMethods
{
    public const int GWL_EXSTYLE = -20;
    public const long WS_EX_TOPMOST = 0x8;
    public const long WS_EX_TRANSPARENT = 0x20;
    public const long WS_EX_TOOLWINDOW = 0x80;
    public const long WS_EX_LAYERED = 0x80000;
    public const long WS_EX_NOACTIVATE = 0x08000000;

    public const int WM_WINDOWPOSCHANGING = 0x0046, WM_DISPLAYCHANGE = 0x007E, WM_HOTKEY = 0x0312;
    public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000;

    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4,
        SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20, SWP_NOOWNERZORDER = 0x200;
    public static readonly nint HWND_TOPMOST = -1;

    const uint MONITOR_DEFAULTTONULL = 0, MONITOR_DEFAULTTONEAREST = 2;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern nint GetWindowLongPtr64(nint hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetWindowLong32(nint hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern nint SetWindowLongPtr64(nint hWnd, int index, nint value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    static extern int SetWindowLong32(nint hWnd, int index, int value);

    public static long GetExStyle(nint hWnd) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, GWL_EXSTYLE) : GetWindowLong32(hWnd, GWL_EXSTYLE);

    public static void SetExStyle(nint hWnd, long value)
    {
        if (IntPtr.Size == 8) SetWindowLongPtr64(hWnd, GWL_EXSTYLE, (nint)value);
        else SetWindowLong32(hWnd, GWL_EXSTYLE, (int)value);
    }

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(nint hWnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(nint hWnd, out NativeRect rect);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(nint hWnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll")]
    public static extern bool UnregisterHotKey(nint hWnd, int id);

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vk);

    public static bool IsKeyDown(int vk) => GetAsyncKeyState(vk) < 0;

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    static extern nint MonitorFromWindow(nint hWnd, uint flags);

    [DllImport("user32.dll")]
    static extern nint MonitorFromRect(ref NativeRect rect, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public uint dwFlags;
    }

    /// <summary>What WM_WINDOWPOSCHANGING points at: a window position that can still be changed.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct WindowPos
    {
        public nint hwnd, hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    /// <summary>
    /// Answer to WM_WINDOWPOSCHANGING: whenever the window would be raised, slot it in right below
    /// another topmost window instead. 0 = leave it alone.
    /// </summary>
    public static void KeepBelow(nint above, nint windowPos)
    {
        if (above == 0) return;
        var pos = Marshal.PtrToStructure<WindowPos>(windowPos);
        if ((pos.flags & SWP_NOZORDER) != 0) return;
        pos.hwndInsertAfter = above;
        Marshal.StructureToPtr(pos, windowPos, false);
    }

    /// <summary>Raise a window above all others without giving it the focus.</summary>
    public static void BringForward(nint hWnd) =>
        SetWindowPos(hWnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    /// <summary>The rectangle around all monitors.</summary>
    public static NativeRect GetDesktop()
    {
        const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;
        int left = GetSystemMetrics(SM_XVIRTUALSCREEN), top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        return new NativeRect
        {
            Left = left,
            Top = top,
            Right = left + GetSystemMetrics(SM_CXVIRTUALSCREEN),
            Bottom = top + GetSystemMetrics(SM_CYVIRTUALSCREEN),
        };
    }

    /// <summary>Work area (screen minus taskbar) of the monitor the window is on.</summary>
    public static NativeRect GetWorkArea(nint hWnd) => WorkAreaOf(MonitorFromWindow(hWnd, MONITOR_DEFAULTTONEAREST));

    /// <summary>Work area of the monitor showing most of the rectangle, or the nearest one if it is off every screen.</summary>
    public static NativeRect GetWorkArea(NativeRect rect) => WorkAreaOf(MonitorFromRect(ref rect, MONITOR_DEFAULTTONEAREST));

    static NativeRect WorkAreaOf(nint monitor)
    {
        var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(monitor, ref info);
        return info.rcWork;
    }

    // ---------- screenshot ----------

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    static extern bool ShowWindow(nint hWnd, int command);

    /// <summary>Hide or show behind WPF's back: no focus change, no z-order change, no state events.</summary>
    public static void SetShown(nint hWnd, bool shown) => ShowWindow(hWnd, shown ? 8 /* SW_SHOWNA */ : 0 /* SW_HIDE */);

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint hWnd, int attribute, ref int value, int size);

    /// <summary>Waits until the screen has been redrawn.</summary>
    [DllImport("dwmapi.dll")]
    public static extern int DwmFlush();

    /// <summary>Appear and disappear at once instead of fading.</summary>
    public static void DisableTransitions(nint hWnd)
    {
        int on = 1;
        DwmSetWindowAttribute(hWnd, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, ref on, sizeof(int));
    }

    public static void SetCloaked(nint hWnd, bool cloaked)
    {
        int value = cloaked ? 1 : 0;
        DwmSetWindowAttribute(hWnd, 13 /* DWMWA_CLOAK */, ref value, sizeof(int));
    }

    [DllImport("user32.dll")]
    static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    static extern int ReleaseDC(nint hWnd, nint dc);

    [DllImport("gdi32.dll")]
    static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll")]
    static extern nint CreateCompatibleBitmap(nint dc, int width, int height);

    [DllImport("gdi32.dll")]
    static extern nint SelectObject(nint dc, nint obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    static extern bool BitBlt(nint dc, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);

    [DllImport("gdi32.dll")]
    static extern bool DeleteDC(nint dc);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(nint obj);

    /// <summary>Copy part of the screen, pixel for pixel.</summary>
    public static BitmapSource CaptureScreen(NativeRect area)
    {
        nint screen = GetDC(0), memory = CreateCompatibleDC(screen);
        nint bitmap = CreateCompatibleBitmap(screen, area.Width, area.Height);
        nint previous = SelectObject(memory, bitmap);
        try
        {
            const uint SRCCOPY = 0x00CC0020;
            if (!BitBlt(memory, 0, 0, area.Width, area.Height, screen, area.Left, area.Top, SRCCOPY))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            SelectObject(memory, previous);
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var opaque = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0); // screen pixels have no usable alpha
            var copy = new CachedBitmap(opaque, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            copy.Freeze();
            return copy;
        }
        finally
        {
            DeleteDC(memory);
            DeleteObject(bitmap);
            ReleaseDC(0, screen);
        }
    }

    /// <summary>True if any part of the rectangle is on some monitor.</summary>
    public static bool IsOnAnyMonitor(NativeRect rect) => MonitorFromRect(ref rect, MONITOR_DEFAULTTONULL) != 0;
}
