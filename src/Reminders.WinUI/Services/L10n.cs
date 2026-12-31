using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Windows.ApplicationModel.Resources;
using Reminders.Core;

namespace Reminders.Windows.Services;

internal static class L10n
{
    private const int AppModelErrorNoPackage = 15700;
    private static readonly Lazy<ResourceManager> Manager = new(CreateManager);
    private static readonly Lazy<ResourceMap> Strings = new(() => Manager.Value.MainResourceMap.GetSubtree("Resources"));

    internal static string Get(string key) => Strings.Value.GetValue(key).ValueAsString;
    internal static string ForRegion(string text, ICloudRegion region) => region == ICloudRegion.MainlandChina
        ? Regex.Replace(text, @"icloud\.com(?!\.cn)", region.Domain, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) : text;

    internal static string Format(string key, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), arguments);

    // Use the interface language for weekday and month names, while keeping
    // the user's Windows choice of short time (12/24 hours).
    private static readonly Lazy<CultureInfo> DueDateCulture = new(() =>
    {
        var language = Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride;
        if (string.IsNullOrEmpty(language)) return CultureInfo.CurrentCulture;
        var culture = new CultureInfo(language);
        culture.DateTimeFormat.ShortTimePattern = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern;
        return culture;
    });

    internal static string FormatDueDate(string key, DateTime due) =>
        string.Format(DueDateCulture.Value, Get(key), due);

    internal static string DateLabel(DateTime date, string format = "d") =>
        date.ToString(format, DueDateCulture.Value);

    internal static string Message(PresentationMessage message) => Format(message.Key, message.Arguments);

    internal static string Error(Exception exception) =>
        exception.GetPresentation() is { } presentation ? Message(presentation) : exception.Message;

    internal static string EventMessage(JsonElement payload, string fallback)
    {
        var presentation = payload.Property("presentation");
        return presentation.Text("Key") is { Length: > 0 } key
            ? Format(key, presentation.GetProperty("Arguments").EnumerateArray().Select(FormatArgument).ToArray())
            : payload.Text("message", fallback);
    }

    private static object FormatArgument(JsonElement argument) => argument.ValueKind switch
    {
        JsonValueKind.Number when argument.TryGetInt64(out var integer) => integer,
        JsonValueKind.Number => argument.GetDouble(),
        _ => argument.ToString()
    };

    internal static bool IsPackaged
    {
        get
        {
            uint length = 0;
            return GetCurrentPackageFullName(ref length, IntPtr.Zero) != AppModelErrorNoPackage;
        }
    }

    private static ResourceManager CreateManager()
    {
        return !IsPackaged
            ? new ResourceManager(Path.Combine(AppContext.BaseDirectory, "Reminders.pri"))
            : new ResourceManager();
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, IntPtr packageFullName);
}
