using Reminders.Windows.Services;
using Reminders.Windows;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

internal static class AppleSignInPolicyChecks
{
    private static string Message(AppleSignInFailure failure) => EnglishUiResourceChecks.Format(failure.Message);

    private static void CheckStartup(Action<bool, string> check)
    {
        var missing = new FileNotFoundException("private path");
        var runtime = AppleSignInPolicy.InitializationFailure(AppleSignInStartupStep.Environment, missing);
        check(Message(runtime).Contains("WebView2 Runtime") &&
            !AppleSignInPolicy.CanRetryWithAlternateFolder(AppleSignInStartupStep.Environment, missing),
            "a missing runtime prompts installation without retrying in another profile");
        var uninstalled = new COMException("private path", unchecked((int)0x8007064E));
        var absent = AppleSignInPolicy.InitializationFailure(AppleSignInStartupStep.Environment, uninstalled, runtimeDetected: false);
        check(absent.Message.Key == "AppleSignInRuntimeUnavailable" && absent.RuntimeSetupCode == "0x8007064E" &&
            absent.Diagnostic.Contains("0x8007064E") && absent.Diagnostic.Contains("runtime_detected=False"),
            "an uninstalled runtime offers WebView2 setup and records the failed detection");
        var detected = AppleSignInPolicy.InitializationFailure(AppleSignInStartupStep.Environment, missing, runtimeDetected: true);
        check(detected.RuntimeSetupCode is null && Message(detected).Contains("0x80070002") &&
            detected.Diagnostic.Contains("runtime_detected=True") && !detected.Diagnostic.Contains("private"),
            "a different missing file with WebView2 present shows the original error without prompting installation");
        var sync = AppleSignInPolicy.InitializationFailure(AppleSignInStartupStep.Sync, missing);
        check(sync.Message.Key == "SyncServiceUnavailable" && !Message(sync).Contains("WebView2"),
            "the same file error during backend startup does not blame WebView2");
        var locked = new COMException("private path", unchecked((int)0x8007139F));
        var controller = AppleSignInPolicy.InitializationFailure(AppleSignInStartupStep.Controller, locked);
        check(controller.Diagnostic == "apple sign-in: stage=initialization step=Controller type=COMException hresult=0x8007139F" &&
            Message(controller).Contains("0x8007139F") && Message(controller).Contains("Reload") && !Message(controller).Contains("private"),
            "startup preserves the controller error code and retry action without disclosing exception details");
        check(AppleSignInPolicy.CanRetryWithAlternateFolder(AppleSignInStartupStep.Folder, new IOException()) &&
            AppleSignInPolicy.CanRetryWithAlternateFolder(AppleSignInStartupStep.Environment, new UnauthorizedAccessException()) &&
            AppleSignInPolicy.CanRetryWithAlternateFolder(AppleSignInStartupStep.Controller, locked),
            "an unusable or busy WebView2 folder can be retried in isolation");
        foreach (var step in new[] { AppleSignInStartupStep.Sync, AppleSignInStartupStep.Options, AppleSignInStartupStep.Configure, AppleSignInStartupStep.Navigate })
            check(!AppleSignInPolicy.CanRetryWithAlternateFolder(step, locked), $"no profile retry during {step}");
        check(!AppleSignInPolicy.CanRetryWithAlternateFolder(AppleSignInStartupStep.Controller, new OperationCanceledException()),
            "cancelling sign-in never starts a fallback browser");
        check(AppleSignInPolicy.CanRetryWithAlternateFolder(AppleSignInStartupStep.Controller, new InvalidOperationException()),
            "a missing WebView2 controller without an event error gets one recovery attempt");
        check(AppleSignInPolicy.InitializationFailure(AppleSignInStartupStep.Navigate, missing).Message.Key == "AppleSignInNavigationFailed",
            "a navigation failure after browser setup offers a page reload");
    }

    public static void Run(Action<bool, string> check)
    {
        CheckStartup(check);
        var account = JsonNode.Parse("""{"hsaTrustedBrowser":false,"hsaChallengeRequired":false,"dsInfo":{"appleId":"test@example.com"},"webservices":{"ckdatabasews":{"url":"https://p01-ckdatabasews.icloud.com"}}}""")!;
        check(AppleSignInPolicy.CanImportAccount(account), "observed completed web sign-in is eligible even when remembered browser trust is false");
        account["hsaTrustedBrowser"] = true;
        check(AppleSignInPolicy.CanImportAccount(account), "remembered browser sign-in remains eligible");
        account["hsaChallengeRequired"] = true;
        check(!AppleSignInPolicy.CanImportAccount(account), "unfinished challenge is not eligible for native handoff");
        account["hsaChallengeRequired"] = "false";
        check(!AppleSignInPolicy.CanImportAccount(account), "malformed challenge metadata is not treated as verified");
        account["hsaChallengeRequired"] = false; account["webservices"] = new JsonObject();
        check(!AppleSignInPolicy.CanImportAccount(account), "incomplete account response is not treated as a completed sign-in");
        check(!AppleSignInPolicy.CanImportAccount(new JsonObject()), "missing account identity cannot trigger handoff");
        foreach (var endpoint in new[] { "records/query", "changes/zone" })
            check(AppleSignInPolicy.IsRemindersResponse(new Uri("https://p01-ckdatabasews.icloud.com/database/1/com.apple.reminders/production/private/" + endpoint), 200), "loaded Reminders can trigger handoff without an observed account response: " + endpoint);
        foreach (var address in new[]
        {
            "https://example.com/database/1/com.apple.reminders/production/private/records/query",
            "https://p01-ckdatabasews.icloud.com.example.com/database/1/com.apple.reminders/production/private/records/query",
            "http://p01-ckdatabasews.icloud.com/database/1/com.apple.reminders/production/private/records/query",
            "https://p01-ckdatabasews.icloud.com/database/1/com.apple.notes/production/private/records/query",
            "https://p01-ckdatabasews.icloud.com/database/1/com.apple.reminders/production/private/records/modify"
        }) check(!AppleSignInPolicy.IsRemindersResponse(new Uri(address), 200), "unrelated or unsafe traffic cannot trigger cookie handoff");
        check(!AppleSignInPolicy.IsRemindersResponse(new Uri("https://p01-ckdatabasews.icloud.com/database/1/com.apple.reminders/production/private/records/query"), 401), "failed web data access does not imply a finished sign-in");
        check(AppleSignInPolicy.IsPopupUri("about:blank"), "blank popup preserves the opener while Apple prepares navigation");
        check(AppleSignInPolicy.IsPopupUri("https://idmsa.apple.com/appleauth/auth/authorize/signin"), "Apple authentication popups are permitted");
        foreach (var address in new[] { "http://www.icloud.com/", "https://apple.com.example.com/", "https://user@www.icloud.com/", "file:///C:/test", "javascript:alert(1)", "about:config" })
            check(!AppleSignInPolicy.IsPopupUri(address), "popup rejects unsafe destination " + address);
        var auth = new Uri("https://idmsa.apple.com/appleauth/auth/signin/complete?account=private@example.com&token=private-token");
        foreach (var status in new[] { 200, 204, 400, 401, 403, 409 })
            check(AppleSignInPolicy.HttpFailure(auth, status) is null, "authentication status is left to Apple's page " + status);
        var failure = AppleSignInPolicy.HttpFailure(auth, 503)!;
        check(Message(failure).Contains("sign-in service returned HTTP 503"), "authentication server failure is distinct from iCloud account transfer");
        check(failure.Diagnostic == "apple sign-in: stage=authentication HTTP 503", "HTTP diagnostics exclude URL and account parameters");
        check(Message(AppleSignInPolicy.HttpFailure(new Uri("https://setup.icloud.com/setup/ws/1/accountLogin"), 500)!).Contains("iCloud account"), "account server failure identifies the right stage");
        check(Message(AppleSignInPolicy.HttpFailure(auth, 429)!).Contains("Wait a little"), "rate limiting does not encourage immediate repeated sign-in");
        check(AppleSignInPolicy.HttpFailure(new Uri("https://www.apple.com/legal/privacy/"), 503) is null, "unrelated page failure is not labelled authentication failure");
        check(AppleSignInPolicy.AccountEndpoint(new Uri("https://setup.icloud.com/setup/ws/1/validate?secret=hidden")) == "validate", "validation endpoint is recognized without logging query strings");
        check(AppleSignInPolicy.AccountEndpoint(new Uri("https://setup.icloud.com/setup/ws/1/private-user-id")) == "other", "unknown endpoint names are not copied into diagnostics");
        foreach (var error in new Exception[] { new SyncException("NETWORK", "private-token", "private@example.com"), new IOException("private-token"), new SyncException("private-token", "private@example.com") })
        {
            var result = AppleSignInPolicy.ImportFailure(error);
            check(!Message(result).Contains("private") && !result.Diagnostic.Contains("private"), "import diagnostics and UI omit arbitrary exception contents");
        }
        check(Message(AppleSignInPolicy.ImportFailure(new SyncException("NETWORK", "hidden"))).Contains("finished verification"), "post-verification network failure is not reported as a missing device prompt");
    }
}
