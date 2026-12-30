using Reminders.Core;
using System.Text.Json.Nodes;
using System.Diagnostics.CodeAnalysis;

namespace Reminders.Windows.Services;

internal sealed record AppleSignInFailure(PresentationMessage Message, string Diagnostic, string? RuntimeSetupCode = null);
internal enum AppleSignInStartupStep { Sync, Folder, Environment, Options, Controller, Configure, Navigate }

internal static class AppleSignInPolicy
{
    public static bool CanRetryWithAlternateFolder(AppleSignInStartupStep step, Exception error)
    {
        if (step == AppleSignInStartupStep.Folder) return error is IOException or UnauthorizedAccessException;
        if (step is not (AppleSignInStartupStep.Environment or AppleSignInStartupStep.Controller)) return false;

        // A browser process with different options can still own the folder
        // after a view closes. WinUI sometimes only reports E_FAIL or no core.
        return (uint)error.HResult switch
        {
            0x80070005 or 0x80070020 or 0x80070021 => true, // Access denied or locked
            0x80070050 or 0x800700B7 or 0x80070570 => true, // Conflicting file or corruption
            0x8007139F or 0x80004005 => true, // ERROR_INVALID_STATE or E_FAIL
            _ => step == AppleSignInStartupStep.Controller && error is InvalidOperationException
        };
    }

    public static bool IsRuntimeMissingError(Exception error) =>
        (uint)error.HResult is 0x80070002 or 0x8007064E; // FILE_NOT_FOUND or PRODUCT_UNINSTALLED

    public static AppleSignInFailure InitializationFailure(AppleSignInStartupStep step, Exception error, bool? runtimeDetected = null)
    {
        var hresult = $"0x{error.HResult:X8}";
        var diagnostic = $"apple sign-in: stage=initialization step={step} type={error.GetType().Name} hresult={hresult}";
        if (runtimeDetected.HasValue) diagnostic += $" runtime_detected={runtimeDetected.Value}";
        if (step == AppleSignInStartupStep.Environment && runtimeDetected != true && IsRuntimeMissingError(error))
            return new(new("AppleSignInRuntimeUnavailable"), diagnostic, hresult);

        var message = step switch
        {
            AppleSignInStartupStep.Sync => new PresentationMessage("SyncServiceUnavailable"),
            AppleSignInStartupStep.Navigate => new PresentationMessage("AppleSignInNavigationFailed"),
            _ => new PresentationMessage("AppleSignInCouldNotOpen", hresult)
        };
        return new(message, diagnostic);
    }

    public static bool IsRemindersResponse(Uri uri, int status, ICloudRegion? region = null)
    {
        region ??= ICloudRegion.Worldwide;
        if (status != 200 || !region.IsAppleUri(uri)) return false;
        var service = "ckdatabasews." + region.Domain;
        var path = uri.AbsolutePath;
        return (uri.Host == service || uri.Host.EndsWith("-" + service, StringComparison.OrdinalIgnoreCase)) &&
            path.StartsWith("/database/1/com.apple.reminders/production/private/", StringComparison.Ordinal) &&
            (path.EndsWith("/records/query", StringComparison.Ordinal) || path.EndsWith("/changes/zone", StringComparison.Ordinal));
    }

    public static bool CanImportAccount([NotNullWhen(true)] JsonNode? response)
    {
        if (response is not JsonObject account || account["dsInfo"] is not JsonObject identity || account["webservices"] is not JsonObject { Count: > 0 }) return false;
        if (account["hsaChallengeRequired"] is { } challenge && (challenge is not JsonValue flag || !flag.TryGetValue<bool>(out var required) || required)) return false;
        static bool HasText(JsonNode? value) => value is JsonValue text && text.TryGetValue<string>(out var result) && !string.IsNullOrWhiteSpace(result);
        // hsaTrustedBrowser controls remembered trust. A verified session can
        // legitimately be usable without that optional browser preference.
        return HasText(identity["appleId"]) || HasText(identity["primaryEmail"]);
    }

    // window.open() can create a blank child before navigating it. Keep that
    // child attached to its opener; all subsequent navigations are checked.
    public static bool IsPopupUri(string address, ICloudRegion? region = null) => address == "about:blank" ||
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && (region ?? ICloudRegion.Worldwide).IsAppleUri(uri);

    public static string? Stage(Uri uri, ICloudRegion? region = null)
    {
        region ??= ICloudRegion.Worldwide;
        if (!region.IsAppleUri(uri)) return null;
        if (uri.Host == "idmsa.apple.com" && uri.AbsolutePath.StartsWith("/appleauth/auth", StringComparison.Ordinal)) return "authentication";
        if (region.IsSetupUri(uri) && uri.AbsolutePath.StartsWith("/setup/ws/1/", StringComparison.Ordinal)) return "account";
        return null;
    }

    public static string AccountEndpoint(Uri uri) => uri.AbsolutePath switch
    {
        "/setup/ws/1/accountLogin" => "accountLogin",
        "/setup/ws/1/validate" => "validate",
        "/setup/ws/1/loginOrCreateAccount" => "loginOrCreateAccount",
        _ => "other"
    };

    public static AppleSignInFailure? HttpFailure(Uri uri, int status, ICloudRegion? region = null)
    {
        var stage = Stage(uri, region);
        // Apple's normal authentication exchange uses 401 and 409 for
        // challenges. Neither means that a device prompt failed to arrive.
        if (stage is null || status is not (>= 500 and <= 599) and not 429) return null;
        var message = status == 429
            ? new PresentationMessage("AppleSignInRateLimited")
            : new PresentationMessage(stage == "authentication" ? "AppleSignInServiceUnavailable" : "AppleAccountServiceUnavailable", status);
        return new(message, $"apple sign-in: stage={stage} HTTP {status}");
    }

    public static AppleSignInFailure ImportFailure(Exception exception)
    {
        var code = exception is SyncException sync && sync.Code is "NETWORK" or "AUTH_REQUIRED" or "2FA_REQUIRED" or "TERMS_REQUIRED" ? sync.Code : "ERROR";
        var message = code switch
        {
            "NETWORK" => "AppleSignInImportNetwork",
            "TERMS_REQUIRED" => "AppleSignInImportTerms",
            "2FA_REQUIRED" => "AppleSignInImportPending",
            "AUTH_REQUIRED" => "AppleSignInImportRejected",
            _ => "AppleSignInImportFailed"
        };
        // No exception messages, URLs, headers, bodies, or account identifiers.
        return new(new(message), $"apple sign-in: stage=import code={code} type={exception.GetType().Name} hresult=0x{exception.HResult:X8}");
    }
}
