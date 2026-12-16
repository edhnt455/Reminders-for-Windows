using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Reminders.Core;
using Reminders.Windows.Services;

internal static class EnglishUiResourceChecks
{
    private static readonly Dictionary<string, string> Strings = ReadStrings("EnglishUiResources.resw");

    internal static string Format(PresentationMessage message) =>
        string.Format(CultureInfo.GetCultureInfo("en-US"), Strings[message.Key], message.Arguments);

    internal static void Run(Action<bool, string> check)
    {
        const string xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var uids = Load("MainWindow.xaml").Root!.DescendantsAndSelf().Attributes(XName.Get("Uid", xaml))
            .Select(attribute => attribute.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var uid in uids)
            check(Strings.Keys.Any(key => key.StartsWith(uid + ".", StringComparison.Ordinal)), $"XAML resource for {uid}");
        foreach (var key in Strings.Keys.Where(key => key.Contains('.')))
            check(uids.Contains(key.Split('.', 2)[0]), $"XAML owner for {key}");
        foreach (var section in Enum.GetValues<ReminderSectionId>())
            check(Strings.ContainsKey($"ReminderSection{section}"), $"group title for {section}");
        foreach (var value in Strings.Values)
            _ = CompositeFormat.Parse(value);

        CheckTranslations(check);

        check(Format(new("ReminderCountMany", 1200)) == "1,200 reminders", "count retains English number formatting");
        check(Format(new("NotifyNamesAndMore", "One, Two, Three", 2)) == "One, Two, Three, and 2 more", "notification names and count placeholders");
        var due = new DateTime(2026, 10, 12, 15, 30, 0);
        check(Format(new("DueDateAndTime", due)) == "Mon, Oct 12 · " + due.ToString("t", CultureInfo.GetCultureInfo("en-US")),
            "date template retains English rendering");
        var timedDue = new DateTimeOffset(due, TimeSpan.Zero);
        var notificationCulture = new CultureInfo("en-US", useUserOverride: false);
        notificationCulture.DateTimeFormat.ShortTimePattern = "h:mm tt";
        check(string.Format(notificationCulture, Strings["NotifyTimedDate"], timedDue) == "Mon 12 Oct, 3:30 PM",
            "timed notification honors a 12-hour short time pattern");
        notificationCulture.DateTimeFormat.ShortTimePattern = "HH:mm";
        check(string.Format(notificationCulture, Strings["NotifyTimedDate"], timedDue) == "Mon 12 Oct, 15:30",
            "timed notification honors a 24-hour short time pattern");
        check(Format(new("NotifyMissedOne", 1)) == "1 reminder was due while you were away",
            "one missed reminder uses singular wording");
        check(Format(new("NotifyMissedMany", 2)) == "2 reminders were due while you were away",
            "multiple missed reminders use plural wording");
        var exception = new CoreException("NETWORK", "diagnostic message", "private detail").WithPresentation("SignInReasonWithHttpStatus", "display reason", "HTTP 503");
        var presentation = exception.Body.Property("presentation");
        check(exception.Body.Text("message") == "diagnostic message" && presentation.Text("Key") == "SignInReasonWithHttpStatus"
            && presentation.Array("Arguments").Count == 2 && !presentation!.ToJsonString().Contains("private detail"), "event carries display metadata alongside unmodified diagnostics");
    }

    private static void CheckTranslations(Action<bool, string> check)
    {
        const string resourcePrefix = "UiResources.";
        const string resourceFilename = "Resources.resw";
        using var configStream = OpenResource("gt.config.json");
        using var config = JsonDocument.Parse(configStream);
        var sourceLocale = config.RootElement.GetProperty("defaultLocale").GetString()!;
        var targetLocales = config.RootElement.GetProperty("locales").EnumerateArray()
            .Select(locale => locale.GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var resources = typeof(EnglishUiResourceChecks).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(resourcePrefix, StringComparison.Ordinal)).ToArray();
        var catalogLocales = resources.Select(name => name[resourcePrefix.Length..^resourceFilename.Length].TrimEnd('/', '\\'));
        check(sourceLocale == "en-US", "General Translation uses the English source catalog");
        check(targetLocales.Append(sourceLocale).ToHashSet(StringComparer.OrdinalIgnoreCase)
            .SetEquals(UiLanguages.Options.Select(option => option.Tag)), "language selector matches General Translation locales");
        check(UiLanguages.Normalize("zh-cn") == "zh-CN" && UiLanguages.Normalize("invalid-language") == "",
            "language preference normalizes saved locale and falls back to Windows when unavailable");
        check(UiLanguages.ResolvePreference(null, "de-DE") == "de-DE", "first run uses the installer language");
        check(UiLanguages.ResolvePreference("it-IT", "de-DE") == "de-DE", "installer language replaces an unavailable preference");
        check(UiLanguages.ResolvePreference("en-US", "de-DE") == "en-US", "English remains available after slim installation");
        check(UiLanguages.ResolvePreference("", "de-DE") == "", "explicit Windows language preference survives an upgrade");
        check(UiLanguages.ResolvePreference("it-it", "") == "it-IT", "full installation accepts every bundled language");
        check(targetLocales.SetEquals(catalogLocales), "General Translation targets match the localized catalogs");

        var manifest = Load("Package.appxmanifest").Root!;
        var ns = manifest.Name.Namespace;
        var packageLocales = manifest.Element(ns + "Resources")!.Elements(ns + "Resource")
            .Select(resource => (string)resource.Attribute("Language")!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        check(packageLocales.SetEquals(catalogLocales.Append(sourceLocale)),
            "MSIX declares the bundled locales");

        var startupNamespace = XNamespace.Get("http://schemas.microsoft.com/appx/manifest/uap/windows10/5");
        var startup = manifest.Descendants(startupNamespace + "Extension")
            .Single(extension => (string?)extension.Attribute("Category") == "windows.startupTask");
        var startupTask = startup.Element(startupNamespace + "StartupTask");
        check(startupTask is not null && (string?)startupTask.Attribute("TaskId") == "RemindersStartup"
            && (string?)startupTask.Attribute("Enabled") == "false" && startup.Attribute("Executable") is null
            && startup.Attribute("EntryPoint") is null,
            "Packaged startup is opt-in and uses the app's own activation entry point");

        foreach (var resource in resources)
        {
            var translation = ReadStrings(resource);
            check(Strings.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(translation.Keys),
                $"{resource} matches English resource keys");
            foreach (var (key, value) in translation)
            {
                check(!string.IsNullOrWhiteSpace(value), $"{resource} has a value for {key}");
                _ = CompositeFormat.Parse(value);
                if (Strings.TryGetValue(key, out var english))
                    check(ArgumentIndices(english).SequenceEqual(ArgumentIndices(value)),
                        $"{resource} preserves the format arguments for {key}");
            }
        }
    }

    private static IEnumerable<string> ArgumentIndices(string value) =>
        Regex.Matches(value, @"(?<!\{)\{(\d+)").Select(match => match.Groups[1].Value).Order();

    private static Dictionary<string, string> ReadStrings(string name) => Load(name).Root!.Elements("data")
        .ToDictionary(entry => (string)entry.Attribute("name")!, entry => (string)entry.Element("value")!, StringComparer.Ordinal);

    private static XDocument Load(string name)
    {
        using var stream = OpenResource(name);
        return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
    }

    private static Stream OpenResource(string name) =>
        typeof(EnglishUiResourceChecks).Assembly.GetManifestResourceStream(name)
        ?? throw new InvalidOperationException($"Missing test resource {name}");
}
