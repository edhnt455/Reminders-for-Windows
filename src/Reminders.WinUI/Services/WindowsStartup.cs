using System.Runtime.InteropServices;
using Windows.ApplicationModel;

namespace Reminders.Windows.Services;

internal static class WindowsStartup
{
    private static string Shortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        "Reminders for Windows.lnk");

    private const string TaskId = "RemindersStartup";

    public static async Task<(bool Enabled, bool CanChange)> GetStateAsync()
    {
        if (!IsPackaged()) return (File.Exists(Shortcut), true);
        var task = await StartupTask.GetAsync(TaskId);
        return task.State switch
        {
            StartupTaskState.Enabled => (true, true),
            StartupTaskState.EnabledByPolicy => (true, false),
            StartupTaskState.Disabled => (false, true),
            _ => (false, false)
        };
    }

    public static async Task SetEnabledAsync(bool enabled)
    {
        if (IsPackaged())
        {
            var task = await StartupTask.GetAsync(TaskId);
            if (enabled)
            {
                var state = await task.RequestEnableAsync();
                if (state is not (StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy))
                    throw new InvalidOperationException(L10n.Get("DesktopStartupUnavailable"));
            }
            else task.Disable();
            return;
        }

        if (!enabled)
        {
            File.Delete(Shortcut);
            return;
        }

        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Executable path is unavailable.");
        // Use the same Startup shortcut as the installer.
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        try
        {
            dynamic shortcut = ((dynamic)shell).CreateShortcut(Shortcut);
            try
            {
                shortcut.TargetPath = executable;
                shortcut.Arguments = "--background";
                shortcut.WorkingDirectory = Path.GetDirectoryName(executable)!;
                shortcut.Save();
            }
            finally { Marshal.FinalReleaseComObject((object)shortcut); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }
    private static bool IsPackaged()
    {
        uint length = 0;
        return GetCurrentPackageFullName(ref length, 0) == 122; // ERROR_INSUFFICIENT_BUFFER
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref uint length, nint name);
}
