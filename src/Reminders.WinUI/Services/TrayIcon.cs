using System.Runtime.InteropServices;

namespace Reminders.Windows.Services;

internal sealed class TrayIcon : IDisposable
{
    private const uint Callback = 0x8001;
    private const uint LeftUp = 0x0202, RightUp = 0x0205;
    private const int AcceptsNotifications = 5;
    private readonly nint _window;
    private readonly nint _icon;
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly Subclass _callback;
    private readonly Action _open;
    private readonly Func<MenuItem[]> _menu;
    private bool _disposed;
    private bool _menuOpen;

    internal sealed record MenuItem(string Label, Action Invoke);

    public TrayIcon(nint window, Action open, Func<MenuItem[]> menu)
    {
        _window = window;
        _open = open;
        _menu = menu;
        _callback = HandleMessage;
        _icon = LoadImage(0, Path.Combine(AppContext.BaseDirectory, "Assets", "icon-v2.ico"), 1, 0, 0, 0x0050);
        if (!SetWindowSubclass(window, _callback, 1, 0))
        {
            if (_icon != 0) DestroyIcon(_icon);
            throw new InvalidOperationException("Could not register the tray window callback.");
        }
        EnsureVisible();
    }

    public bool EnsureVisible()
    {
        if (_disposed) return false;
        var data = CreateData();
        return Shell_NotifyIcon(1, ref data) || Shell_NotifyIcon(0, ref data);
    }

    private IconData CreateData() => new()
    {
        Size = (uint)Marshal.SizeOf<IconData>(), Window = _window, Id = 1, Flags = 7,
        Message = Callback, Icon = _icon != 0 ? _icon : LoadIcon(0, 32512), Tip = L10n.Get("AppTitle")
    };

    public bool TryNotify(string title, string body)
    {
        if (SHQueryUserNotificationState(out var state) != 0 || state != AcceptsNotifications) return false;
        if (!EnsureVisible()) return false;
        static string Fit(string value, int limit) => value.Length <= limit ? value :
            value[..(char.IsHighSurrogate(value[limit - 1]) ? limit - 1 : limit)];
        var data = CreateData();
        data.Flags = 0x10; // NIF_INFO
        data.InfoTitle = Fit(title, 63);
        data.Info = Fit(string.IsNullOrWhiteSpace(body) ? title : body, 255);
        data.InfoFlags = 0x01 | 0x80; // NIIF_INFO | NIIF_RESPECT_QUIET_TIME
        return Shell_NotifyIcon(1, ref data);
    }

    private nint HandleMessage(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        try
        {
            if (message == _taskbarCreated) EnsureVisible();
            if (message == Callback)
            {
                if (lParam == LeftUp || lParam == 0x405 /* NIN_BALLOONUSERCLICK */) _open();
                if (lParam == RightUp) ShowMenu();
                return 0;
            }
        }
        catch (Exception error) { AppLog.Error("Tray callback failed", error); }
        return DefSubclassProc(window, message, wParam, lParam);
    }

    private void ShowMenu()
    {
        if (_menuOpen || !GetCursorPos(out var point)) return;
        var menu = CreatePopupMenu();
        if (menu == 0) return;
        _menuOpen = true;
        try
        {
            var items = _menu();
            for (var index = 0; index < items.Length; index++)
                AppendMenu(menu, 0, (nuint)(index + 1), items[index].Label);
            SetForegroundWindow(_window);
            var selected = TrackPopupMenu(menu, 0x0102, point.X, point.Y, 0, _window, 0);
            PostMessage(_window, 0, 0, 0);
            if (selected > 0 && selected <= items.Length) items[selected - 1].Invoke();
        }
        finally
        {
            _menuOpen = false;
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var data = CreateData();
        Shell_NotifyIcon(2, ref data);
        RemoveWindowSubclass(_window, _callback, 1);
        if (_icon != 0) DestroyIcon(_icon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct IconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Message;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    private delegate nint Subclass(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(uint message, ref IconData data);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint hwnd, Subclass callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint hwnd, Subclass callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd, uint msg, nuint wp, nint lp);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint LoadImage(nint instance, string name, uint type, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "LoadIconW")] private static extern nint LoadIcon(nint instance, nint name);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(nint menu, uint flags, nuint id, string caption);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint window, nint rect);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(nint hwnd, uint message, nuint wParam, nint lParam);
}
