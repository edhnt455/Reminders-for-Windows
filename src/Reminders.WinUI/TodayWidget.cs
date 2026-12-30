using Microsoft.Windows.Widgets.Providers;
using Microsoft.UI.Xaml;
using Reminders.Core;
using Reminders.Windows.Services;
using System.Runtime.InteropServices;
using System.Text.Json;
using WinRT;

namespace Reminders.Windows;

internal sealed class TodayWidget : IWidgetProvider
{
    private static readonly Guid ClassId = new("06ad967a-d31d-4321-a964-786132f10f78");
    private static readonly SemaphoreSlim Publishing = new(1, 1);
    private static long _lastRequest;
    private static DispatcherTimer? _idleTimer;

    public void Activate(WidgetContext context) => _ = RefreshAsync();
    public void CreateWidget(WidgetContext context) => _ = RefreshAsync();
    public void OnWidgetContextChanged(WidgetContextChangedArgs args) => _ = RefreshAsync();
    public void OnActionInvoked(WidgetActionInvokedArgs args) => _ = RefreshAsync();
    public void Deactivate(string id) { }
    public void DeleteWidget(string id, string state) { }

    public static async Task RefreshAsync()
    {
        if (!DesktopIntegration.Packaged || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        Interlocked.Exchange(ref _lastRequest, Environment.TickCount64);
        await Publishing.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                var manager = WidgetManager.GetDefault();
                var ids = manager.GetWidgetIds();
                if (ids.Length == 0) return;
                var snapshot = WidgetSnapshot.Read(SyncClient.DataDirectory);
                var lines = snapshot.Enabled ? snapshot.Titles.DefaultIfEmpty(L10n.Get("NoRemindersHere"))
                    : new[] { L10n.Get("Settings") + " → " + L10n.Get("TodayWidget") };
                // Pass user text as data, never as template expressions or card markup.
                var body = new List<object> { new { type = "TextBlock", text = L10n.Get("Today"), weight = "Bolder", size = "Medium" } };
                var data = new Dictionary<string, string>();
                foreach (var line in lines)
                {
                    var key = "item" + data.Count;
                    data[key] = string.IsNullOrWhiteSpace(line) ? L10n.Get("UntitledReminder") : line;
                    body.Add(new { type = "TextBlock", text = "${" + key + "}", wrap = true, maxLines = 1 });
                }
                var template = JsonSerializer.Serialize(new { type = "AdaptiveCard", version = "1.5", body });
                foreach (var id in ids)
                    manager.UpdateWidget(new WidgetUpdateRequestOptions(id) { Template = template, Data = JsonSerializer.Serialize(data) });
            });
        }
        catch (Exception error) { AppLog.Info($"Widget refresh failed ({error.HResult:X8})"); }
        finally { Publishing.Release(); }
    }

    public static void StartServer()
    {
        if (!DesktopIntegration.Packaged) { Application.Current.Exit(); return; }
        var factory = new Factory();
        Marshal.ThrowExceptionForHR(CoRegisterClassObject(ClassId, factory, 4, 1, out var cookie));
        _lastRequest = Environment.TickCount64;
        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _idleTimer.Tick += (_, _) =>
        {
            if (Environment.TickCount64 - Interlocked.Read(ref _lastRequest) < 60000 || Publishing.CurrentCount == 0) return;
            _idleTimer.Stop();
            CoRevokeClassObject(cookie);
            GC.KeepAlive(factory);
            Application.Current.Exit();
        };
        _idleTimer.Start();
    }

    [DllImport("ole32")] private static extern int CoRegisterClassObject(in Guid id,
        [MarshalAs(UnmanagedType.IUnknown)] object factory, uint context, uint flags, out uint cookie);
    [DllImport("ole32")] private static extern int CoRevokeClassObject(uint cookie);

    [ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClassFactory
    {
        [PreserveSig] int CreateInstance(nint outer, in Guid iid, out nint instance);
        [PreserveSig] int LockServer(bool locked);
    }

    [ComVisible(true)]
    private sealed class Factory : IClassFactory
    {
        public int LockServer(bool locked) => 0;
        public int CreateInstance(nint outer, in Guid iid, out nint instance)
        {
            instance = 0;
            if (outer != 0) return unchecked((int)0x80040110);
            nint provider = 0;
            try
            {
                provider = MarshalInspectable<IWidgetProvider>.FromManaged(new TodayWidget());
                return Marshal.QueryInterface(provider, in iid, out instance);
            }
            catch (Exception error) { return Marshal.GetHRForException(error); }
            finally { if (provider != 0) Marshal.Release(provider); }
        }
    }
}
