using System.Runtime.InteropServices;

namespace Reminders.Windows.Services;

internal sealed class DesktopWidgetPlacement(nint window)
{
    private const int Style = -16, ExtendedStyle = -20;
    // WinUI can retain WS_DLGFRAME even after SetBorderAndTitleBar(false, false).
    private const int NativeFrame = 0x00C00000 | 0x00040000 | 0x00080000;
    private const int Owner = -8;
    private const int ToolWindow = 0x80, AppWindow = 0x40000, Transparent = 0x20, Layered = 0x80000;
    private const uint NoActivate = 0x10, FrameChanged = 0x20, ShowWindowFlag = 0x40;
    private nint _parent;
    private bool _placed;
    private bool _topmost;

    public bool IsAlive => IsWindow(window);

    private static nint FindDesktop()
    {
        nint desktop = 0;
        EnumWindows((candidate, _) =>
        {
            // Explorer may host the desktop view in Progman or in a WorkerW.
            if (FindWindowEx(candidate, 0, "SHELLDLL_DefView", null) != 0) desktop = candidate;
            return desktop == 0;
        }, 0);
        return desktop;
    }

    public bool Apply(DesktopWidgetPreferences settings)
    {
        if (!IsAlive) return false;
        var parent = settings.AlwaysOnTop ? 0 : FindDesktop();
        if (!settings.AlwaysOnTop && parent == 0)
        {
            Hide();
            return false;
        }

        var currentStyle = GetWindowLong(window, Style);
        if ((currentStyle & NativeFrame) != 0)
        {
            SetWindowLong(window, Style, currentStyle & ~NativeFrame);
            _placed = false;
        }

        var extended = (GetWindowLong(window, ExtendedStyle) | ToolWindow) & ~AppWindow;
        extended = settings.LockMode == "transparent" ? extended | (Layered | Transparent) : extended & ~(Layered | Transparent);
        if (GetWindowLong(window, ExtendedStyle) != extended)
        {
            SetWindowLong(window, ExtendedStyle, extended);
            if (settings.LockMode == "transparent") SetLayeredWindowAttributes(window, 0, 255, 2);
        }

        if (parent != _parent)
        {
            ShowWindow(window, 0);
            // A child HWND loses per-pixel transparency. Keep the composition
            // surface top-level and associate it with the desktop via its owner.
            if (_topmost) SetWindowPos(window, -2, 0, 0, 0, 0, NoActivate | 3);
            Marshal.SetLastPInvokeError(0);
            var previousOwner = IntPtr.Size == 4
                ? SetWindowLong(window, Owner, (int)parent)
                : SetWindowLongPtr(window, Owner, parent);
            if (previousOwner == 0 && Marshal.GetLastPInvokeError() != 0)
                return false;
            _parent = parent;
            TransparentWidgetBackdrop.Configure(window);
            _placed = false;
        }

        var bounds = GetBounds(settings);
        var current = ReadBounds();
        // Place the widget immediately above the desktop, below ordinary apps.
        var aboveDesktop = parent == 0 ? 0 : GetWindow(parent, 3); // GW_HWNDPREV
        var inPlace = parent == 0 || aboveDesktop == window;
        if (_placed && _topmost == settings.AlwaysOnTop && current.Equals(bounds) && IsWindowVisible(window) && inPlace)
            return true;

        _topmost = settings.AlwaysOnTop;
        var after = _topmost ? -1 : aboveDesktop;
        const uint noZOrder = 4, noOwnerZOrder = 0x200;
        _placed = SetWindowPos(window, after, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
            NoActivate | FrameChanged | ShowWindowFlag | noOwnerZOrder | (aboveDesktop == window ? noZOrder : 0));
        return _placed;
    }

    public void Hide()
    {
        if (IsAlive) ShowWindow(window, 0);
        _placed = false;
    }

    private static Rect GetBounds(DesktopWidgetPreferences settings)
    {
        var x = settings.X ?? 0;
        var y = settings.Y ?? 0;
        var anchor = new Point { X = x + 20, Y = y + 20 };
        var monitor = MonitorFromPoint(anchor, settings.X is null ? 1u : 0u);
        var useDefault = monitor == 0 || settings.X is null || settings.Y is null;
        if (monitor == 0) monitor = MonitorFromPoint(default, 1);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return new Rect { Left = x, Top = y, Right = x + 320, Bottom = y + 480 };

        var scale = GetScaleFactorForMonitor(monitor, out var percent) == 0 ? percent / 100d : 1;
        var width = Math.Min(info.Work.Width, (int)Math.Round(Math.Clamp(settings.Width, 240, 2400) * scale));
        var height = Math.Min(info.Work.Height, (int)Math.Round(Math.Clamp(settings.Height, 150, 2400) * scale));
        x = useDefault ? info.Work.Right - width - 24 : x;
        y = useDefault ? info.Work.Top + 36 : y;
        x = Math.Clamp(x, info.Work.Left, info.Work.Right - width);
        y = Math.Clamp(y, info.Work.Top, info.Work.Bottom - height);
        return new Rect { Left = x, Top = y, Right = x + width, Bottom = y + height };
    }

    public (int X, int Y, int Width, int Height) Bounds
    {
        get
        {
            var rect = ReadBounds();
            return (rect.Left, rect.Top, rect.Width, rect.Height);
        }
    }

    private Rect ReadBounds() => GetWindowRect(window, out var bounds) ? bounds : default;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public uint Size; public Rect Monitor, Work; public uint Flags; }

    private delegate bool EnumWindow(nint hwnd, nint data);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string name, string? title);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint relationship);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)] private static extern int SetWindowLong(nint hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint hwnd, uint color, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("shcore.dll")] private static extern int GetScaleFactorForMonitor(nint monitor, out int percent);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point, uint defaultBehavior);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
