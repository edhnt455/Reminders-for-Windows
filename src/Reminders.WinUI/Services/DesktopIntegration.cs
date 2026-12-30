using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Reminders.Windows.Services;

// Keep all shell resources on the dispatcher that owns the WinUI window.
internal sealed class DesktopIntegration : IDisposable
{
    private readonly nint window;
    private readonly SubclassProc callback;
    private readonly Action add;
    public ShortcutRegistration Shortcut { get; }
    public static bool Packaged
    {
        get => L10n.IsPackaged;
    }

    public DesktopIntegration(nint handle, Action add)
    {
        window = handle;
        Shortcut = new((id, keys) => RegisterHotKey(window, id, keys.Flags, keys.VirtualKey),
            id => UnregisterHotKey(window, id));
        this.add = add;
        callback = OnMessage;
        if (!SetWindowSubclass(window, callback, 42, 0)) throw new Win32Exception();
    }

    internal static bool BringForward(nint handle)
    {
        ShowWindow(handle, IsIconic(handle) ? 9 : 5);
        return GetForegroundWindow() == handle || SetForegroundWindow(handle);
    }

    internal static bool IsForeground(nint handle) => GetForegroundWindow() == handle;

    private nint OnMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        try
        {
            if (message == 0x312 && Shortcut.Handles(wParam)) { add(); return 0; }
        }
        catch (Exception error) { AppLog.Error("Shell action failed", error); }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        Shortcut.Apply(null);
        RemoveWindowSubclass(window, callback, 42);
    }

    private delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("comctl32")] private static extern bool SetWindowSubclass(nint window, SubclassProc proc, nuint id, nuint data);
    [DllImport("comctl32")] private static extern bool RemoveWindowSubclass(nint window, SubclassProc proc, nuint id);
    [DllImport("comctl32")] private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32", SetLastError = true)] private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32")] private static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32")] private static extern bool IsIconic(nint hwnd);
}
