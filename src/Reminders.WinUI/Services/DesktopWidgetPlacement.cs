using System.Runtime.InteropServices;

namespace Reminders.Windows.Services;

internal sealed class DesktopWidgetPlacement(nint window)
{
    private const int Style = -16, ExtendedStyle = -20;
    private const int Child = 0x40000000, Popup = unchecked((int)0x80000000);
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
            desktop = FindWindowEx(candidate, 0, "SHELLDLL_DefView", null);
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
            var style = GetWindowLong(window, Style);
            if (parent != 0)
            {
                if (_topmost) SetWindowPos(window, -2, 0, 0, 0, 0, NoActivate | 3);
                SetWindowLong(window, Style, (style | Child) & ~Popup);
            }

            Marshal.SetLastPInvokeError(0);
            if (SetParent(window, parent) == 0 && Marshal.GetLastPInvokeError() != 0)
            {
                SetWindowLong(window, Style, style);
                return false;
            }

            if (parent == 0) SetWindowLong(window, Style, (style | Popup) & ~Child);
            _parent = parent;
            TransparentWidgetBackdrop.Configure(window);
            _placed = false;
        }

        var bounds = GetBounds(settings);
        var current = ReadBounds();
        if (_placed && _topmost == settings.AlwaysOnTop && current.Equals(bounds) && IsWindowVisible(window)
            && (_parent == 0 || GetWindow(window, 3) == 0))
            return true;

        var origin = new Point { X = bounds.Left, Y = bounds.Top };
        if (_parent != 0 && !ScreenToClient(_parent, ref origin)) return false;
        _topmost = settings.AlwaysOnTop;
        _placed = SetWindowPos(window, _topmost ? -1 : 0, origin.X, origin.Y, bounds.Width, bounds.Height,
            NoActivate | FrameChanged | ShowWindowFlag);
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
        var height = Math.Min(info.Work.Height, (int)Math.Round(Math.Clamp(settings.Height, 220, 2400) * scale));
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
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetParent(nint hwnd, nint parent);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint hwnd, uint color, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint hwnd, ref Point point);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("shcore.dll")] private static extern int GetScaleFactorForMonitor(nint monitor, out int percent);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point, uint defaultBehavior);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
