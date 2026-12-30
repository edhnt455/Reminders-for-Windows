using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;

namespace Reminders.Windows;

public partial class App : Application
{
    private MainWindow? _window;
    private AppInstance? _instance;
    public App()
    {
        UnhandledException += (_, args) => Services.AppLog.Error("Unhandled UI exception", args.Exception);
        Services.AppLog.Info("Starting Reminders " + typeof(App).Assembly.GetName().Version + " build=" +
            System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(App).Assembly)?.InformationalVersion);
        try
        {
            var language = Services.UiPreferences.LoadLanguage();
            if (Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride != language)
                Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = language;
            InitializeComponent();
        }
        catch (Exception error)
        {
            Services.AppLog.Error("Application resources could not be initialized", error);
            throw;
        }
    }
    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            var arguments = Environment.GetCommandLineArgs();
            if (arguments.Contains("--widget-provider"))
            {
                TodayWidget.StartServer();
                return;
            }
            var instanceKey = "RemindersForWindows";
#if DEBUG
            // Development sessions may intentionally use an isolated data directory.
            if (Environment.GetEnvironmentVariable("REMINDERS_DATA_DIR") is { Length: > 0 } developmentData)
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(developmentData).ToUpperInvariant());
                instanceKey += "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            }
#endif
            _instance = AppInstance.FindOrRegisterForKey(instanceKey);
            // Register notification activation before reading the launch arguments.
            if (_instance.IsCurrent) _window = new MainWindow();
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            var background = activation.Kind == ExtendedActivationKind.StartupTask || arguments.Contains("--background", StringComparer.OrdinalIgnoreCase) || arguments.Contains("--startup");
            if (_window is null)
            {
                if (!background)
                {
                    AllowSetForegroundWindow(_instance.ProcessId);
                    await _instance.RedirectActivationToAsync(activation);
                }
                Exit();
                return;
            }

            _instance.Activated += Instance_Activated;
            _window.Closed += (_, _) => _instance.Activated -= Instance_Activated;
            if (activation.Data is AppNotificationActivatedEventArgs alert) _window.HandleActivation(alert);
#if DEBUG
            if (Environment.GetCommandLineArgs().Contains("--preview-editor", StringComparer.OrdinalIgnoreCase))
                _window.Title = Services.L10n.Get("EditorPreviewWindowTitle");
            if (Environment.GetCommandLineArgs().Contains("--test-apple-sign-in", StringComparer.OrdinalIgnoreCase))
                _window.Title = Services.L10n.Get("SignInTestWindowTitle");
#endif
            await _window.LaunchAsync(background);
        }
        catch (Exception error)
        {
            Services.AppLog.Error("Main window could not be launched", error);
            throw;
        }
    }
    private void Instance_Activated(object? sender, AppActivationArguments args)
    {
        var window = _window;
        window?.DispatcherQueue.TryEnqueue(() => window.HandleActivation(args.Data as AppNotificationActivatedEventArgs));
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
