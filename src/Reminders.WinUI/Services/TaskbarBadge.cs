using System.Runtime.InteropServices;

namespace Reminders.Windows.Services;

internal static class TaskbarBadge
{
    // Windows' taskbar overlay works for unpackaged and MSIX windows.
    [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        void HrInit();
        void AddTab(nint hwnd);
        void DeleteTab(nint hwnd);
        void ActivateTab(nint hwnd);
        void SetActiveAlt(nint hwnd);
        void MarkFullscreenWindow(nint hwnd, bool fullscreen);
        void SetProgressValue(nint hwnd, ulong value, ulong total);
        void SetProgressState(nint hwnd, uint state);
        void RegisterTab(nint tab, nint owner);
        void UnregisterTab(nint tab);
        void SetTabOrder(nint tab, nint before);
        void SetTabActive(nint tab, nint owner, uint reserved);
        void ThumbBarAddButtons(nint hwnd, uint count, nint buttons);
        void ThumbBarUpdateButtons(nint hwnd, uint count, nint buttons);
        void ThumbBarSetImageList(nint hwnd, nint list);
        void SetOverlayIcon(nint hwnd, nint icon, [MarshalAs(UnmanagedType.LPWStr)] string description);
    }

    [DllImport("user32")] private static extern nint CreateIcon(nint module, int width, int height, byte planes, byte bits, byte[] mask, uint[] pixels);
    [DllImport("user32")] private static extern bool DestroyIcon(nint icon);

    public static void Set(nint window, int count)
    {
        var type = Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), true)!;
        var taskbar = (ITaskbarList3)Activator.CreateInstance(type)!;
        var icon = count > 0 ? Render(count > 99 ? "99+" : count.ToString()) : 0;
        try
        {
            taskbar.HrInit();
            taskbar.SetOverlayIcon(window, icon, count == 0 ? "" : L10n.Get("OverdueBadge") + " " + count);
        }
        finally
        {
            if (icon != 0) DestroyIcon(icon);
            Marshal.ReleaseComObject(taskbar);
        }
    }

    private static nint Render(string text)
    {
        // A 32-bit alpha icon, with 3x5 numerals drawn on a 32px circle.
        int[] digits = [0x7b6f, 0x2c97, 0x73e7, 0x73cf, 0x5bc9, 0x79cf, 0x79ef, 0x7249, 0x7bef, 0x7bcf, 0x05d0];
        var pixels = new uint[32 * 32];
        for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++)
                if (Math.Pow(x - 15.5, 2) + Math.Pow(y - 15.5, 2) <= 256) pixels[y * 32 + x] = 0xffc52236;
        int scale = text.Length == 3 ? 2 : 3;
        var left = (32 - (text.Length * 4 - 1) * scale) / 2;
        foreach (var ch in text)
        {
            var glyph = digits[ch == '+' ? 10 : ch - '0'];
            for (int y = 0; y < 5 * scale; y++)
                for (int x = 0; x < 3 * scale; x++)
                    if ((glyph & (1 << (14 - (y / scale * 3 + x / scale)))) != 0)
                        pixels[((32 - 5 * scale) / 2 + y) * 32 + left + x] = 0xffffffff;
            left += 4 * scale;
        }
        return CreateIcon(0, 32, 32, 1, 32, new byte[128], pixels);
    }
}
