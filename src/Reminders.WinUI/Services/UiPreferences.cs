using System.Text.Json;

namespace Reminders.Windows.Services;

internal static class UiPreferences
{
    private static readonly object Gate = new();
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RemindersForWindows");
#if DEBUG
    static UiPreferences()
    {
        if (Environment.GetEnvironmentVariable("REMINDERS_DATA_DIR") is { Length: > 0 } developmentData)
            DirectoryPath = Path.Combine(Path.GetFullPath(developmentData), "ui");
    }
#endif
    private static string FilePath(bool localDemo) => Path.Combine(DirectoryPath, localDemo ? "demo-ui-settings.json" : "ui-settings.json");
    private static string LanguagePath => Path.Combine(DirectoryPath, "ui-language.txt");
    private static readonly Lazy<string> InstallerLanguage = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "installed-language.txt");
        try { return File.Exists(path) ? UiLanguages.Normalize(File.ReadAllText(path).Trim()) : ""; }
        catch (Exception error) { AppLog.Error("Could not read the installer language", error); return ""; }
    });

    public static bool IsLanguageInstalled(string tag) => UiLanguages.IsInstalled(tag, InstallerLanguage.Value);

    public static string LoadLanguage()
    {
        try
        {
            lock (Gate)
                return UiLanguages.ResolvePreference(File.Exists(LanguagePath) ? File.ReadAllText(LanguagePath).Trim() : null,
                    InstallerLanguage.Value);
        }
        catch (Exception error) { AppLog.Error("Could not load the app language", error); return InstallerLanguage.Value; }
    }

    public static void SaveLanguage(string languageTag)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(DirectoryPath);
            var temporary = LanguagePath + ".tmp";
            File.WriteAllText(temporary, UiLanguages.Normalize(languageTag));
            File.Move(temporary, LanguagePath, true);
        }
    }

    public static bool LoadNavigationPaneOpen(bool localDemo = false)
    {
        var filePath = FilePath(localDemo);
        try
        {
            lock (Gate)
            {
                if (!File.Exists(filePath)) return true;
                using var document = JsonDocument.Parse(File.ReadAllText(filePath));
                return !document.RootElement.TryGetProperty("navigation_pane_open", out var value) || value.GetBoolean();
            }
        }
        catch (Exception error)
        {
            AppLog.Error("Could not load UI preferences", error);
            return true;
        }
    }

    public static void SaveNavigationPaneOpen(bool isOpen, bool localDemo = false)
    {
        var filePath = FilePath(localDemo);
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(DirectoryPath);
                var temporary = filePath + ".tmp";
                var settings = Load(localDemo);
                settings.NavigationPaneOpen = isOpen;
                File.WriteAllText(temporary, JsonSerializer.Serialize(settings));
                File.Move(temporary, filePath, true);
            }
        }
        catch (Exception error) { AppLog.Error("Could not save UI preferences", error); }
    }

    public static UiPreferenceData Load(bool localDemo = false)
    {
        var filePath = FilePath(localDemo);
        try
        {
            lock (Gate)
                return File.Exists(filePath) ? JsonSerializer.Deserialize<UiPreferenceData>(File.ReadAllText(filePath)) ?? new() : new();
        }
        catch (Exception error) { AppLog.Error("Could not load UI preferences", error); return new(); }
    }

    public static void Save(UiPreferenceData settings, bool localDemo = false)
    {
        var filePath = FilePath(localDemo);
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(DirectoryPath);
                var temporary = filePath + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(settings));
                File.Move(temporary, filePath, true);
            }
        }
        catch (Exception error) { AppLog.Error("Could not save UI preferences", error); }
    }
}

internal sealed class UiPreferenceData
{
    [System.Text.Json.Serialization.JsonPropertyName("navigation_pane_open")]
    public bool NavigationPaneOpen { get; set; } = true;
    public List<string> ListOrder { get; set; } = [];
    public Dictionary<string, ListAppearance> Lists { get; set; } = [];
    public double? DetailPaneFraction { get; set; }
    public bool CompletionAnimation { get; set; } = true;
    public string InterfaceStyle { get; set; } = "windows";
    public bool ICloudSetupCompleted { get; set; }
    public bool WelcomeCompleted { get; set; }
    public bool AppTourCompleted { get; set; }
    public bool CloseToTray { get; set; } = true;
    public DesktopWidgetPreferences DesktopWidget { get; set; } = new();
    public Dictionary<string, List<string>> WidgetOrders { get; set; } = [];
    public int LastSeenWhatsNewRevision { get; set; }

    // Existing installations have already passed setup and should go straight
    // to their account. New installs see the welcome before the iCloud guide.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ShouldShowWelcome => !WelcomeCompleted && !ICloudSetupCompleted;

    public bool ShouldOfferAppTour(bool authenticated) => authenticated && !AppTourCompleted;

    public bool ShouldOfferWhatsNew(int currentRevision) => LastSeenWhatsNewRevision < currentRevision
        && (LastSeenWhatsNewRevision > 0 || WelcomeCompleted || ICloudSetupCompleted);
}

internal sealed class ListAppearance
{
    public string Glyph { get; set; } = "\uE8FD";
    public string? Color { get; set; }
}
