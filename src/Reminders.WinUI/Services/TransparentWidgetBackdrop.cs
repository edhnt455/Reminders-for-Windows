using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Reminders.Windows.Services;

internal sealed partial class TransparentWidgetBackdrop(nint window) : SystemBackdrop
{
    // Windows.UI.Composition requires its own DispatcherQueue on this UI thread.
    private static nint _queueController;
    private global::Windows.UI.Composition.Compositor? _compositor;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        try
        {
            if (global::Windows.System.DispatcherQueue.GetForCurrentThread() is null && _queueController == 0)
            {
                var options = new QueueOptions { Size = Marshal.SizeOf<QueueOptions>(), ThreadType = 2, ApartmentType = 2 };
                Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options, out _queueController));
            }

            _compositor = new global::Windows.UI.Composition.Compositor();
            target.SystemBackdrop = _compositor.CreateColorBrush(Microsoft.UI.Colors.Transparent);
            Configure(window);
        }
        catch (Exception error) { AppLog.Error("Could not configure desktop widget transparency", error); }
        base.OnTargetConnected(target, xamlRoot);
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        var brush = target.SystemBackdrop;
        target.SystemBackdrop = null;
        brush?.Dispose();
        _compositor?.Dispose();
        _compositor = null;
        base.OnTargetDisconnected(target);
    }

    public static void Configure(nint hwnd)
    {
        // Give DWM an alpha channel for the client area so the XAML surface can
        // draw an adjustable background while keeping the text fully opaque.
        // Suppress the Windows 11 outline outside the rounded XAML surface.
        const int borderColor = 34;
        uint none = 0xFFFFFFFE;
        DwmSetWindowAttribute(hwnd, borderColor, in none, sizeof(uint));
        DwmExtendFrameIntoClientArea(hwnd, new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 });
        var region = CreateRectRgn(0, 0, 0, 0);
        if (region == 0) return;
        try
        {
            var blur = new BlurBehind { Flags = 3, Enabled = true, Region = region };
            DwmEnableBlurBehindWindow(hwnd, blur);
        }
        finally { DeleteObject(region); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueueOptions { public int Size, ThreadType, ApartmentType; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlurBehind
    {
        public uint Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Enabled;
        public nint Region;
        [MarshalAs(UnmanagedType.Bool)] public bool TransitionOnMaximized;
    }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(QueueOptions options, out nint controller);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, in uint value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(nint hwnd, in Margins margins);
    [DllImport("dwmapi.dll")] private static extern int DwmEnableBlurBehindWindow(nint hwnd, in BlurBehind options);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
}
