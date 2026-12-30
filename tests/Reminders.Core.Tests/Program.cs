using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Reminders.Core;
using Reminders.Windows.Services;

var passed = 0;
{
    var attempts = 0;
    var blocked = NotificationDelivery.Send(NotificationAvailability.Blocked, () => { attempts++; return 1; }, () => { attempts++; return true; });
    Check(!blocked.Accepted && attempts == 0, "No delivery route without Windows permission");
    var normal = NotificationDelivery.Send(NotificationAvailability.WindowsAndTray, () => 42, () => { attempts++; return true; });
    Check(normal.Accepted && normal.Route == NotificationRoute.Windows && attempts == 0, "Successful notifications skip tray fallback");
    Check(NotificationDelivery.Send(NotificationAvailability.WindowsAndTray, () => 0, () => true).Route == NotificationRoute.Tray, "Missing notification ID tries the tray");
    var fallback = NotificationDelivery.Send(NotificationAvailability.WindowsAndTray, () => throw new InvalidOperationException(), () => true);
    Check(fallback.Accepted && fallback.Route == NotificationRoute.Tray, "Windows failure allows tray delivery");
    Check(!NotificationDelivery.Send(NotificationAvailability.WindowsAndTray, () => 0, () => false).Accepted, "Failed fallback leaves notification pending");
    Check(!NotificationDelivery.Send(NotificationAvailability.WindowsAndTray, () => 0, () => throw new InvalidOperationException()).Accepted, "Tray exceptions leave notification pending");
    var unsupported = NotificationDelivery.Send(NotificationAvailability.TrayOnly, () => { attempts++; return 42; }, () => true);
    Check(unsupported.Route == NotificationRoute.Tray && attempts == 0, "Unsupported app notifications go directly to the tray");
    var trayUnavailable = NotificationDelivery.Send(NotificationAvailability.TrayOnly, () => { attempts++; return 42; }, () => false);
    Check(!trayUnavailable.Accepted && attempts == 0, "An unavailable tray leaves an unsupported notification pending");
}
void Check(bool condition, string name) { if (!condition) throw new Exception(name); passed++; }
void Equal<T>(T expected, T actual, string name) => Check(Equals(expected, actual), $"{name}: expected {expected}, got {actual}");
async Task Error(Func<Task> action, string code, string name) { try { await action(); throw new Exception(name + ": expected error"); } catch (CoreException e) { Equal(code, e.Code, name); } }
string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();
var salt = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
var serverSeed = SHA256.HashData(Encoding.UTF8.GetBytes("server-public-seed"));
var serverPublic = Enumerable.Range(0, 8).SelectMany(_ => serverSeed).ToArray();
var privateValue = Srp.Integer(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
foreach (var (protocol, m1, m2) in new[] { ("s2k", "65d959dcd99bb14ebe4cdf8d57fee4fc15fd3375df8f06f8a7fd73ea83bc933f", "02927bdb75a3a2322e789cc4d0c7e90d3b8c08c449ccf9d380e9dcc19ea6fb92"), ("s2k_fo", "082a47581fdec08156bc4135d3d8d171920c3126cf307f966d459ea5043bafdf", "add0f31339cc14e4618d8d47ee1032c23897122b475b600046d96aaf7cf45579") })
{
    var challenge = J.Node(new { protocol, iteration = 1000, salt = Convert.ToBase64String(salt), b = Convert.ToBase64String(serverPublic) });
    var proof = Srp.Proof("vector@example.com", Encoding.UTF8.GetBytes("correct horse battery staple"), privateValue, challenge);
    Equal(m1, Hex(proof.M1), protocol + " M1 reference"); Equal(m2, Hex(proof.M2), protocol + " M2 reference");
    foreach (var bad in new JsonObject[] { new() { ["protocol"] = "unknown" }, new() { ["iteration"] = 0 }, new() { ["b"] = Convert.ToBase64String([0]) }, new() { ["salt"] = "" } })
    {
        var c = challenge.DeepClone(); foreach (var p in bad) c[p.Key] = p.Value?.DeepClone();
        await Error(() => Task.Run(() => Srp.Proof("u", [1], privateValue, c)), "AUTH_REQUIRED", "invalid SRP parameters");
    }
}
Equal("6b7cc6edb94620dcf9811c616742ca428fe81b5bede8478a876a895345ded185", Hex(Srp.Derive(Encoding.UTF8.GetBytes("correct horse battery staple"), Enumerable.Range(0, 16).Select(i => (byte)i).ToArray(), 1000, "s2k")), "PBKDF reference");
foreach (var text in new[] { "", "Hello", "café • 日本語 🛫", new string('x', 100000) }) Equal(text, AppleDocument.Decode(AppleDocument.Encode(text)), "Apple document round trip");
Equal<string?>(null, AppleDocument.Decode("not base64!"), "malformed document");
// Saved fixture from the previous connector, independent of this encoder.
Equal("Hello", AppleDocument.Decode("EgkaBxIFSGVsbG8="), "uncompressed protobuf fixture");
AppleDocumentEditingChecks.Run(Check);
var ny = TimeUtil.Zone("America/New_York");
foreach (var (stored, expected) in new[]
{
    ("2026-12-13T18:00:00Z", "2026-12-13T23:00:00Z"),
    ("2026-12-13T20:00:00Z", "2026-12-14T01:00:00Z"),
    ("2026-07-13T20:00:00Z", "2026-07-14T00:00:00Z"),
    ("2026-12-13T00:00:00Z", "2026-12-13T05:00:00Z")
})
{
    var raw = TimeUtil.Parse(stored).ToUnixTimeMilliseconds();
    var record = J.Node(new { recordName = "Reminder/floating", fields = new { DueDate = CloudKit.Timestamp(raw), AllDay = CloudKit.Number(0) } });
    var reminder = ICloudClient.ToReminder(record, ny)!;
    Equal(TimeUtil.Parse(expected), TimeUtil.Parse(reminder.Required("due_date")), $"floating due time in Eastern time for {stored}");
    Equal(TimeUtil.Parse(expected), TimeUtil.NotifyAt(reminder.Required("due_date"), false), "floating notification uses the local due time");
    var upload = ICloudClient.UpdateFields(record, new() { ["due_date"] = expected }, ny);
    Equal(raw, upload["DueDate"].Number("value"), "floating times round-trip through the editor without shifting");
    record["fields"]!["TimeZone"] = CloudKit.String("America/New_York");
    Equal(TimeUtil.Parse(stored), TimeUtil.Parse(ICloudClient.ToReminder(record, ny)!.Required("due_date")), "explicit Eastern timestamps stay absolute");
}
Equal(TimeUtil.Parse("2026-11-01T05:30:00Z"), TimeUtil.Anchor(new DateTime(2026, 11, 1, 1, 30, 0), ny), "DST overlap chooses first instant");
Equal(TimeUtil.Parse("2026-03-08T07:00:00Z"), TimeUtil.Anchor(new DateTime(2026, 3, 8, 2, 30, 0), ny), "DST gap advances");
var romeDue = TimeUtil.Parse("2026-12-30T11:00:00Z");
var romeRecord = J.Node(new { recordName = "Reminder/rome", fields = new { TimeZone = CloudKit.String("Europe/Rome"), DueDate = CloudKit.Timestamp(romeDue.ToUnixTimeMilliseconds()) } });
Equal(romeDue, TimeUtil.FromCloudTimestamp(TimeUtil.ToCloudTimestamp(romeDue)), "CloudKit timestamps preserve the instant");
Equal(TimeUtil.Iso(romeDue), ICloudClient.ToReminder(romeRecord)!.Text("due_date"), "Rome winter due time reads as an absolute timestamp");
var romeUpdate = ICloudClient.UpdateFields(romeRecord, new() { ["due_date"] = TimeUtil.Iso(romeDue) });
Equal(romeDue.ToUnixTimeMilliseconds(), CloudKit.Field(new JsonObject { ["fields"] = romeUpdate }, "DueDate")!.GetValue<long>(), "Rome winter due time writes as an absolute timestamp");
var midnightUtc = TimeUtil.Parse("2026-12-30T00:00:00Z");
var nativeDate = J.Node(new { recordName = "Reminder/all-day", fields = new
{
    AllDay = CloudKit.Number(1), TimeZone = CloudKit.String("America/New_York"),
    DueDate = CloudKit.Timestamp(midnightUtc.ToUnixTimeMilliseconds())
} });
Equal("2026-12-30T05:00:00.000000Z", ICloudClient.ToReminder(nativeDate, ny)!.Text("due_date"), "native all-day date stays December 30 west of UTC");
Equal("2026-12-29T23:00:00.000000Z", ICloudClient.ToReminder(nativeDate, TimeUtil.Zone("Europe/Rome"))!.Text("due_date"), "native all-day date starts at local midnight east of UTC");
var timedMidnight = nativeDate.DeepClone(); timedMidnight["fields"]!["AllDay"] = CloudKit.Number(0);
Equal(TimeUtil.Iso(midnightUtc), ICloudClient.ToReminder(timedMidnight, ny)!.Text("due_date"), "timed midnight retains the original instant");
var legacyDate = nativeDate.DeepClone(); legacyDate["fields"]!["DueDate"] = CloudKit.Timestamp(midnightUtc.AddHours(5).ToUnixTimeMilliseconds());
Equal("2026-12-30T05:00:00.000000Z", ICloudClient.ToReminder(legacyDate, ny)!.Text("due_date"), "legacy all-day local-midnight instant is preserved");
var rescheduled = ICloudClient.UpdateFields(nativeDate, new() { ["due_date"] = TimeUtil.Normalize(JsonValue.Create("2026-12-31"), true) });
Equal(midnightUtc.AddDays(1).ToUnixTimeMilliseconds(), rescheduled["DueDate"].Number("value"), "rescheduling a native all-day reminder writes midnight UTC for the selected date");
var timedEdit = ICloudClient.UpdateFields(nativeDate, new() { ["due_date"] = TimeUtil.Iso(romeDue), ["all_day"] = false });
Equal(romeDue.ToUnixTimeMilliseconds(), timedEdit["DueDate"].Number("value"), "changing a native all-day reminder to timed preserves the specified instant");
var vault = new MemorySecrets(); var secrets = new SecretStore(vault); var session = new string('a', 999) + "🛫" + new string('b', 2300);
secrets.Session("test", session); Equal(session, secrets.Session("test"), "chunked session");
Check(SecretStore.Chunks(session).All(c => c.Length <= 1000 && !char.IsHighSurrogate(c[^1])), "chunks preserve surrogate pairs");
vault.FailWriteAfter = vault.Writes + 1;
try { secrets.Session("test", new string('x', 3100)); } catch (IOException) { }
Equal(session, secrets.Session("test"), "interrupted save retains prior manifest"); vault.FailWriteAfter = int.MaxValue;
secrets.Delete("test"); Equal<string?>(null, secrets.Session("test"), "sign out clears session");
var root = Path.Combine(Path.GetTempPath(), "reminders-core-tests-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
try
{
    await DesktopChangesChecks.RunAsync(Path.Combine(root, "desktop"), Check);
    using (var cache = new Cache(Path.Combine(root, "cache-test.db")))
    {
        cache.SetMeta("cursor", "token"); cache.SetMeta("cursor", null); Equal<string?>(null, cache.Meta("cursor"), "meta clears");
        cache.ReplaceLists(new JsonArray(J.Node(new { id = "list", title = "Test", is_group = false })));
        Check(cache.Lists[0]!["is_group"]!.GetValue<bool>() == false, "cached list boolean");
        var r = J.Node(new { id = "r", list_id = "list", title = "Original", description = "", created = TimeUtil.Now }); cache.Upsert(r, true);
        cache.Enqueue("r", "update", J.Node(new { completed = true }), "old"); var first = cache.Pending()[0].Number("seq");
        cache.Edit("r", new() { ["title"] = "Newer" }); cache.Enqueue("r", "update", J.Node(new { title = "Newer" }), "old");
        cache.Acknowledge(first, "r", "new"); Equal("new", cache.Pending()[0].Text("base_tag"), "queued edits rebased");
        cache.Upsert(J.Node(new { id = "r", list_id = "list", title = "Old response" })); Equal("Newer", cache.Reminder("r").Text("title"), "upload cannot overwrite newer edit");
        Equal(1L, cache.Reminder("r").Number("dirty"), "new edit stays dirty"); cache.Acknowledge(cache.Pending()[0].Number("seq"), "r", "final"); Equal(0L, cache.Reminder("r").Number("dirty"), "last upload clears dirty");
        try { cache.Transaction<bool>(() => { cache.Edit("r", new() { ["title"] = "Failed" }); throw new IOException(); }); } catch (IOException) { }
        Equal("Newer", cache.Reminder("r").Text("title"), "edit rollback");
        Equal(1, cache.Reminders(J.Node(new { scope = "all", search = (string?)null })).Count, "null search");
        Equal(0, cache.Reminders(J.Node(new { search = "unmatched" })).Count, "search filters");
        await Error(() => Task.Run(() => cache.Reminders(J.Node(new { search = 42 }))), "BAD_REQUEST", "reject invalid search");
        for (var i = 0; i < 55; i++) cache.Upsert(J.Node(new { id = "c" + i, list_id = "list", title = "done", completed = true, completed_date = TimeUtil.Now }));
        Equal(50, cache.Reminders(J.Node(new { scope = "completed", limit = 1000 })).Count, "completed cap");

        void AddWidgetRow(string id, string? due, int priority, int minute) =>
            cache.Upsert(J.Node(new { id, list_id = "list", title = id, due_date = due, priority,
                created = $"2026-01-01T00:{minute:D2}:00Z" }));
        const string widgetDue = "2026-01-02T10:00:00Z";
        AddWidgetRow("a", widgetDue, 1, 3);
        AddWidgetRow("z", widgetDue, 1, 2);
        AddWidgetRow("low", widgetDue, 9, 1);
        AddWidgetRow("early", "2026-01-02T09:00:00Z", 0, 4);
        AddWidgetRow("undated", null, 1, 5);
        var widgetRows = cache.Reminders(J.Node(new { sort = "widget" }));
        Equal("early,a,z,low,undated,r", string.Join(",", widgetRows.Select(row => row.Text("id"))),
            "widget query sorts by due, priority, then newest creation before limiting");
        AddWidgetRow("same-time-new", widgetDue, 1, 3);
        AddWidgetRow("undated-new", null, 1, 6);
        cache.Upsert(J.Node(new { id = "missing-created", list_id = "list", title = "Missing creation time", due_date = widgetDue, priority = 1 }));
        Equal("early,same-time-new,a,z,missing-created,low,undated-new,undated,r",
            string.Join(",", cache.Reminders(J.Node(new { sort = "widget" })).Select(row => row.Text("id"))),
            "newest rows lead equal due and priority slots, including same timestamps and undated tasks; missing creation stays last in its slot");
        cache.Edit("z", new() { ["title"] = "Edited older reminder" });
        Equal("early,same-time-new,a", string.Join(",", cache.Reminders(J.Node(new { sort = "widget", limit = 3 })).Select(row => row.Text("id"))),
            "editing an older reminder does not promote it and limiting keeps the newest ties");
    }
    await using (var service = new ReminderService(root, new MemorySecrets()))
    {
        Task<JsonElement> Call(string method, object p) => service.CallAsync(method, JsonSerializer.SerializeToElement(p));
        await service.StartAsync(); Check((await Call("ping", new { })).GetProperty("pong").GetBoolean(), "in-process ping");
        var created = await Call("create_reminder", new { list_id = "list", title = "Offline 🛫" }); var id = created.GetProperty("id").GetString()!;
        await Call("update_reminder", new { id, title = "Updated" });
        Equal("Updated", (await Call("reminder", new { id })).GetProperty("title").GetString(), "offline CRUD");
        await Call("delete_reminder", new { id }); Check((await Call("reminder", new { id })).GetProperty("deleted").GetBoolean(), "offline delete");
        await Call("restore_reminder", new { id }); Check(!(await Call("reminder", new { id })).GetProperty("deleted").GetBoolean(), "offline restore");
        await Error(() => Call("unknown", new { }), "NO_METHOD", "unknown method"); await Error(() => Call("create_reminder", new { title = "no list" }), "BAD_REQUEST", "required list");
        await Error(() => Call("create_reminder", new { list_id = "l", title = new string('x', 4097) }), "BAD_REQUEST", "title cap");
        await Call("create_reminder", new { list_id = "list", title = "Due", due_date = "2026-01-01T00:00:00Z" });
        var originalCulture = CultureInfo.CurrentCulture;
        JsonElement individual;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            individual = (await Call("due_notifications", new { now = "2026-01-01T00:30:00Z" })).GetProperty("toasts");
            Equal(1, individual.GetArrayLength(), "due notification");
            var dueAt = individual[0].GetProperty("due_at").GetDateTimeOffset();
            Equal($"{dueAt:ddd dd MMM}, {dueAt:t}", individual[0].GetProperty("body").GetString(), "notification fallback uses short time");
        }
        finally { CultureInfo.CurrentCulture = originalCulture; }
        Equal("Due", individual[0].GetProperty("raw_title").GetString(), "notification keeps the reminder title separate");
        Equal(TimeUtil.Parse("2026-01-01T00:00:00Z"), individual[0].GetProperty("due_at").GetDateTimeOffset(), "notification preserves due instant");
        var retry = (await Call("due_notifications", new { now = "2026-01-01T00:30:00Z" })).GetProperty("toasts");
        Equal(individual[0].GetProperty("tokens")[0].GetString(), retry[0].GetProperty("tokens")[0].GetString(), "failed submission remains eligible");
        await Call("ack_notification", new { tokens = individual[0].GetProperty("tokens") });
        Equal(0, (await Call("due_notifications", new { now = "2026-01-01T00:30:00Z" })).GetProperty("toasts").GetArrayLength(), "notification deduplication");
        await Call("create_reminder", new { list_id = "list", title = "Missed", due_date = "2026-01-01T00:00:00Z" });
        var singleMissed = (await Call("due_notifications", new { now = "2026-01-01T02:00:00Z" })).GetProperty("toasts");
        Equal(1, singleMissed.GetArrayLength(), "one overdue reminder yields one summary");
        Equal("1 reminder was due while you were away", singleMissed[0].GetProperty("title").GetString(), "missed summary fallback uses singular wording");
        await Call("ack_notification", new { tokens = singleMissed[0].GetProperty("tokens") });
        for (var index = 0; index < 6; index++)
            await Call("create_reminder", new { list_id = "list", title = $"Reminder {index}", due_date = index < 4 ? "2026-01-01T00:00:00Z" : "2026-01-02T00:00:00Z" });
        var summaries = (await Call("due_notifications", new { now = "2026-01-02T00:30:00Z", max_individual = 1 })).GetProperty("toasts");
        Equal(2, summaries.GetArrayLength(), "missed and current notifications have separate summaries");
        Equal("missed", summaries[0].GetProperty("summary_kind").GetString(), "missed summary kind");
        Equal(4, summaries[0].GetProperty("count").GetInt32(), "missed summary includes all reminders");
        Equal(3, summaries[0].GetProperty("names").GetArrayLength(), "missed summary includes only the first three names");
        Equal("due", summaries[1].GetProperty("summary_kind").GetString(), "current summary kind");
        Equal(2, summaries[1].GetProperty("count").GetInt32(), "current summary count");
        await Call("ack_notification", new { tokens = summaries[0].GetProperty("tokens") });
        Equal(1, (await Call("due_notifications", new { now = "2026-01-02T00:30:00Z", max_individual = 1 })).GetProperty("toasts").GetArrayLength(), "only failed summary retries");
        await Call("ack_notification", new { tokens = summaries[1].GetProperty("tokens") });
        Equal(0, (await Call("due_notifications", new { now = "2026-01-02T00:30:00Z" })).GetProperty("toasts").GetArrayLength(), "summaries also deduplicate notifications");
        await Call("update_reminder", new { id = individual[0].GetProperty("reminder_id").GetString(), due_date = "2026-01-02T00:15:00Z" });
        await Call("ack_notification", individual[0]);
        Equal(1, (await Call("due_notifications", new { now = "2026-01-02T00:30:00Z" })).GetProperty("toasts").GetArrayLength(), "late acknowledgement cannot suppress a rescheduled reminder");
    }
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
using (var auth = new AppleAuth(J.Node(new { session_id = "session", session_token = "secret", scnt = "scnt", account_country = "USA" }).AsObject()))
{
    using var request = auth.Request(HttpMethod.Post, AppleAuth.AuthEndpoint, new JsonObject(), true);
    Check(!request.Headers.Contains("x-apple-webauth-token") && !request.Headers.Contains("x-apple-id-account-country"), "auth does not receive setup credentials");
    Equal("https://idmsa.apple.com/", request.Headers.Referrer!.ToString(), "auth referer");
    Check(request.Headers.Contains("scnt") && request.Headers.Contains("x-apple-id-session-id"), "challenge headers");
    auth.NoteOptions(J.Node(new { trustedPhoneNumber = new { id = 2, numberWithDialCode = "••123" }, trustedPhoneNumbers = new[] { new { id = 1 } } }));
    Check(auth.TwoFactorStatus.Flag("can_sms"), "phone options retained");
}
Check(!AppleAuth.CodeAccepted(409, new JsonObject(), false), "bare 409 not accepted");
Check(AppleAuth.CodeAccepted(409, J.Node(new { securityCode = new { valid = true } }), false), "verified 409 may continue to trust");
Check(!AppleAuth.CodeAccepted(200, J.Node(new { securityCode = new { valid = false } }), true), "explicit invalid code wins");
// HTTP mock verifies response rotation and bounded body reading without accounts.
using (var auth = new AppleAuth(handlerFactory: () => new ResponseHandler(() => { var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") }; r.Headers.Add("scnt", "rotated"); return r; })))
{
    await auth.SendAsync(auth.Request(HttpMethod.Get, AppleAuth.AuthEndpoint, null, true), 100, default); Equal("rotated", auth.State.Text("scnt"), "rotated challenge captured");
}
using (var auth = new AppleAuth(handlerFactory: () => new ResponseHandler(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('x', 101)) })))
    await Error(() => auth.SendAsync(auth.Request(HttpMethod.Get, AppleAuth.AuthEndpoint, null, true), 100, default), "NETWORK", "response cap");
var patchFields = ICloudClient.UpdateFields(new JsonObject(), new() { ["completed"] = true, ["title"] = "🛫" });
Check(CloudKit.Field(new JsonObject { ["fields"] = patchFields }, "CompletionDate") is not null, "completion timestamp");
Check(patchFields.Text("ResolutionTokenMap") is null && patchFields["ResolutionTokenMap"] is JsonObject, "merge metadata wrapper");
var verificationSent = false; var trusted = false; var handshakeCount = 0; var loginVault = new MemorySecrets();
using (var client = new ICloudClient("vector@example.com", new SecretStore(loginVault), () => new ScriptHandler(async request =>
{
    var path = request.RequestUri!.AbsolutePath;
    var body = request.Content is null ? null : J.Parse(await request.Content.ReadAsStringAsync());
    JsonNode response = new JsonObject(); var status = 200;
    if (path.EndsWith("/signin/init"))
    {
        handshakeCount++; Equal("vector@example.com", body.Text("accountName"), "Apple accountName casing");
        Check(body?["a"] is not null && body.Array("protocols").Count == 2, "SRP init payload");
        response = J.Node(new { protocol = "s2k", iteration = 1000, salt = Convert.ToBase64String(salt), b = Convert.ToBase64String(serverPublic), c = "challenge" });
    }
    else if (path.EndsWith("/signin/complete"))
    {
        Check(body?["m1"] is not null && body?["m2"] is not null && body.Flag("rememberMe"), "SRP complete payload"); status = 409;
        response = J.Node(new { trustedPhoneNumber = new { id = 7, pushMode = "sms", nonFTEU = true, numberWithDialCode = "••123" } });
    }
    else if (path.EndsWith("/accountLogin"))
    {
        Equal("web-token", body.Text("dsWebAuthToken"), "setup token payload");
        response = J.Node(new { dsInfo = new { dsid = "123", hsaVersion = 2 }, hsaChallengeRequired = !trusted, hsaTrustedBrowser = trusted, webservices = new { ckdatabasews = new { url = "https://p01.icloud.com" } } });
    }
    else if (path.EndsWith("/verify/phone"))
    {
        verificationSent = true; Equal("sms", body.Text("mode"), "SMS delivery mode"); Equal(7L, body?["phoneNumber"].Number("id"), "SMS phone id"); Check(body?["phoneNumber"].Flag("nonFTEU") == true, "nonFTEU echoed"); status = 409;
    }
    else if (path.EndsWith("/verify/phone/securitycode"))
    {
        Check(verificationSent, "code was requested first"); Equal("123456", body?["securityCode"].Text("code"), "SMS verification payload");
        Check(!request.Headers.Contains("x-apple-webauth-token"), "verifier excludes webauth token"); status = 409; response = J.Node(new { securityCode = new { valid = true } });
    }
    else if (path.EndsWith("/2sv/trust")) trusted = true;
    var result = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(response.ToJsonString()) }; result.Headers.Add("scnt", "rotated"); result.Headers.Add("x-apple-session-token", "web-token"); return result;
})))
{
    await Error(() => client.Connect("correct horse battery staple", true, false, default), "2FA_REQUIRED", "mock SRP challenge");
    Check(client.PendingTwoFactor && !client.Connected, "pending code state");
    Check(!await client.Restore(default), "restore preserves outstanding challenge"); Equal(1, handshakeCount, "restore did not reissue challenge");
    var delivery = await client.RequestCode(true, default); Check(delivery.Flag("sent") && delivery.Text("method") == "sms", "409 delivery accepted");
    Check((await client.SubmitCode("123456", default)).Flag("authenticated"), "SMS trust/accountLogin completes");
    Check(new SecretStore(loginVault).Session("vector@example.com") is not null, "session persisted in vault");
    client.Invalidate(); Check(await client.Restore(default), "trusted token restore"); Equal(1, handshakeCount, "token restore skips SRP");
    client.SignOut(); Check(new SecretStore(loginVault).Password("vector@example.com") is null, "sign out removes remembered password");
}
// A server that repeats its continuation token must fail instead of spinning.
using (var auth = new AppleAuth(J.Node(new { webservices = new { ckdatabasews = new { url = "https://p01.icloud.com" } } }).AsObject(), () => new ResponseHandler(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"records\":[],\"continuationMarker\":\"same\"}") })))
    await Error(() => new CloudKit(auth).Query("Hashtag", new(), default), "ERROR", "pagination repeated marker");
using (var auth = new AppleAuth(J.Node(new { webservices = new { ckdatabasews = new { url = "https://evil.example" } } }).AsObject()))
    await Error(() => new CloudKit(auth).Query("Hashtag", new(), default), "ERROR", "unsafe service endpoint");
using (var auth = new AppleAuth(J.Node(new { webservices = new { ckdatabasews = new { url = "https://p01.icloud.com" } } }).AsObject(), () => new ResponseHandler(() => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"reason\":\"record type is not queryable\"}") })))
{
    try { await new CloudKit(auth).Query("Hashtag", new(), default); throw new Exception("expected query rejection"); }
    catch (CoreException ex) { Equal("ERROR", ex.Code, "HTTP 400 is a request rejection"); Check(ex.Message.Contains("HTTP 400") && ex.Detail.Contains("not queryable"), "request rejection exposes useful reason"); }
}
foreach (var (status, code, attempts) in new[]
{
    (HttpStatusCode.ServiceUnavailable, "NETWORK", 3),
    (HttpStatusCode.TooManyRequests, "NETWORK", 1),
    (HttpStatusCode.Unauthorized, "AUTH_REQUIRED", 1),
    (HttpStatusCode.BadRequest, "ERROR", 1)
})
{
    var requests = 0;
    using var auth = new AppleAuth(J.Node(new { webservices = new { ckdatabasews = "https://p01.icloud.com" } }).AsObject(),
        () => new ResponseHandler(() => { requests++; return new HttpResponseMessage(status); }));
    await Error(() => new CloudKit(auth).Changes("saved", ["Reminder"], default).WaitAsync(TimeSpan.FromSeconds(15)), code, $"failed delta read: {status}");
    Equal(attempts, requests, $"bounded delta attempts for {status}");
}
{
    var requests = 0;
    using var auth = new AppleAuth(J.Node(new { webservices = new { ckdatabasews = "https://p01.icloud.com" } }).AsObject(),
        () => new ResponseHandler(() =>
        {
            requests++;
            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            response.Headers.RetryAfter = new(TimeSpan.FromMinutes(1));
            return response;
        }));
    await Error(() => new CloudKit(auth).Changes("saved", ["Reminder"], default), "NETWORK", "server backoff");
    Equal(1, requests, "a server Retry-After instruction disables short retries");
}
using (var cancel = new CancellationTokenSource())
{
    var requests = 0;
    using var auth = new AppleAuth(J.Node(new { webservices = new { ckdatabasews = "https://p01.icloud.com" } }).AsObject(),
        () => new ResponseHandler(() => { requests++; throw new TaskCanceledException("Request timed out"); }));
    var download = new CloudKit(auth).Changes("saved", ["Reminder"], cancel.Token);
    Check(!download.IsCompleted && requests == 1, "a request timeout waits before retrying");
    cancel.Cancel();
    try { await download.WaitAsync(TimeSpan.FromSeconds(1)); Check(false, "cancelled download should stop"); }
    catch (OperationCanceledException) { Equal(1, requests, "cancelling the retry delay stops further requests"); }
}
var syncRoot = Path.Combine(Path.GetTempPath(), "reminders-sync-tests-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(syncRoot);
try
{
    var syncVault = new MemorySecrets(); var syncSecrets = new SecretStore(syncVault);
    syncSecrets.Session("test@example.com", J.Node(new { session_token = "saved", client_id = "test" }).ToJsonString());
    JsonObject? serverRecord = null; var changeTag = 0; var events = new List<string>(); var tagReads = 0; var changedTags = false;
    var secondPageRequests = 0;
    Action? duringDownload = null;
    using var cache = new Cache(Path.Combine(syncRoot, "cache.db"));
    using var client = new ICloudClient("test@example.com", syncSecrets, () => new ScriptHandler(async request =>
    {
        var body = request.Content is null ? new JsonObject() : J.Parse(await request.Content.ReadAsStringAsync())!;
        var path = request.RequestUri!.AbsolutePath; JsonNode response;
        if (path.EndsWith("accountLogin")) response = J.Node(new { dsInfo = new { dsid = "123", hsaVersion = 2 }, hsaChallengeRequired = false, hsaTrustedBrowser = true, webservices = new { ckdatabasews = new { url = "https://p01.icloud.com" } } });
        else if (path.EndsWith("records/modify"))
        {
            var operation = body.Array("operations")[0]!; var record = operation["record"]!.AsObject();
            if (operation.Text("operationType") == "create") serverRecord = (JsonObject)record.DeepClone();
            else foreach (var field in record["fields"]!.AsObject()) serverRecord!["fields"]![field.Key] = field.Value?.DeepClone();
            serverRecord!["recordChangeTag"] = (++changeTag).ToString();
            // A partial update response must not blank the untouched list/title.
            response = new JsonObject { ["records"] = new JsonArray(operation.Text("operationType") == "create" ? serverRecord.DeepClone() : new JsonObject { ["recordName"] = serverRecord.Text("recordName"), ["recordChangeTag"] = serverRecord.Text("recordChangeTag"), ["fields"] = record["fields"]!.DeepClone() }) };
        }
        else if (path.EndsWith("records/lookup")) response = new JsonObject { ["records"] = new JsonArray(serverRecord!.DeepClone()) };
        else if (path.EndsWith("records/query") && body.Number("resultsLimit") == 1) response = J.Node(new { records = Array.Empty<object>(), syncToken = "cursor" });
        else if (path.EndsWith("records/query") && body["query"].Text("recordType") == "Hashtag")
            return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"reason\":\"Hashtag is not queryable\"}") };
        else if (path.EndsWith("records/query")) response = new JsonObject { ["records"] = new JsonArray(serverRecord!.DeepClone()) };
        else if (path.EndsWith("changes/zone"))
        {
            duringDownload?.Invoke();
            var zone = body.Array("zones")[0]!;
            var types = zone.Array("desiredRecordTypes");
            var cursor = zone.Text("syncToken");
            JsonObject Tag(string tagId, string name) => new() { ["recordName"] = tagId, ["recordType"] = "Hashtag", ["fields"] = new JsonObject { ["Name"] = CloudKit.String(name), ["Reminder"] = CloudKit.Reference(serverRecord!.Required("recordName")) } };
            JsonArray records;
            if (types.Count == 1 && types[0]!.GetValue<string>() == "Hashtag")
            {
                tagReads++; records = new JsonArray(Tag("Hashtag/1", "old"), Tag("Hashtag/1", changedTags ? "engineering" : "school"), Tag("Hashtag/removed", "removed"), new JsonObject { ["recordName"] = "Hashtag/removed", ["deleted"] = true }, new JsonObject { ["recordName"] = "Hashtag/tombstone", ["recordType"] = "Hashtag", ["reason"] = "deleted" });
            }
            else if (types.Count == 1) records = new JsonArray(new JsonObject { ["recordName"] = "List/1", ["recordType"] = "List", ["fields"] = new JsonObject { ["Name"] = CloudKit.String("School"), ["Count"] = CloudKit.Number(1) } });
            else if (cursor is null)
            {
                tagReads++;
                records = new JsonArray(serverRecord!.DeepClone(), new JsonObject { ["recordName"] = "List/1", ["recordType"] = "List", ["fields"] = new JsonObject { ["Name"] = CloudKit.String("School"), ["Count"] = CloudKit.Number(1) } },
                    Tag("Hashtag/1", "old"), Tag("Hashtag/1", "school"), Tag("Hashtag/removed", "removed"), new JsonObject { ["recordName"] = "Hashtag/removed", ["deleted"] = true });
            }
            else if (cursor == "page-two")
            {
                if (++secondPageRequests == 1) throw new HttpRequestException("Connection lost between pages");
                records = new JsonArray();
            }
            else records = changedTags ? new JsonArray(Tag("Hashtag/1", "engineering")) : new JsonArray();
            var more = cursor is null;
            response = new JsonObject { ["zones"] = new JsonArray(new JsonObject { ["syncToken"] = more ? "page-two" : "cursor", ["moreComing"] = more, ["records"] = records }) };
        }
        else throw new Exception("unexpected request " + path);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response.ToJsonString()) };
    }));
    var local = J.Node(new { id = "local/1", list_id = "List/1", title = "Homework 🛫", description = "Notes", priority = 0, all_day = false, flagged = false });
    cache.Upsert(local, true); cache.Enqueue("local/1", "create", local, null);
    cache.Edit("local/1", new() { ["title"] = "Newer homework" }); cache.Enqueue("local/1", "update", J.Node(new { title = "Newer homework" }), null);
    var saveProgress = new List<(long Processed, long Total)>();
    var sync = new SyncEngine(cache, client, new SemaphoreSlim(1, 1), (name, data) =>
    {
        events.Add(name);
        if (name == "sync_progress" && data.Number("total") > 0)
            saveProgress.Add((data.Number("processed"), data.Number("total")));
    });
    await sync.Sync(true, default);
    Check(secondPageRequests == 2 && tagReads == 1 && changeTag == 2, "an interrupted download retries only the failed page without repeating uploads");
    var id = serverRecord!.Required("recordName"); Equal("Newer homework", cache.Reminder(id).Text("title"), "full sync preserves queued edit after id mapping");
    Equal("List/1", cache.Reminder(id).Text("list_id"), "partial upload response preserves list");
    Equal(0, cache.Pending().Count, "outbox drained"); Equal("school", cache.Reminder(id)!.Array("tags")[0]!.GetValue<string>(), "tags refreshed");
    Equal(1, tagReads, "full sync reads tags through zone changes"); Equal(1, cache.Reminder(id)!.Array("tags").Count, "duplicate and deleted tags excluded");
    Equal("School", cache.Lists[0].Text("title"), "full sync lists"); Equal("cursor", cache.Meta("sync_cursor"), "cursor committed after full sync");
    Check(events.Contains("sync_started") && events.Contains("sync_finished"), "sync lifecycle events");
    Check(saveProgress.SequenceEqual(Enumerable.Range(0, 7).Select(processed => ((long)processed, 6L))),
        "the full sync reports measured progress from zero through the complete batch");
    saveProgress.Clear();
    cache.Edit(id, new() { ["completed"] = true }); cache.Enqueue(id, "update", J.Node(new { completed = true }), cache.Reminder(id).Text("change_tag"));
    await sync.Sync(false, default); Check(cache.Reminder(id).Flag("completed"), "completion uploads"); Check(cache.Reminder(id).Text("completed_date") is not null, "completion date round trip");
    Check(saveProgress.Count == 0, "an empty delta does not report a percentage");
    changedTags = true; await sync.Sync(false, default);
    Equal("engineering", cache.Reminder(id)!.Array("tags")[0]!.GetValue<string>(), "delta applies changed tags directly"); Equal(1, tagReads, "delta does not download tag history again");
    Check(saveProgress.SequenceEqual(new[] { (0L, 1L), (1L, 1L) }), "a nonempty delta reports the same measured save progress");
    Equal("cursor", cache.Meta("sync_cursor"), "delta cursor committed after tag refresh"); changedTags = false;
    var beforeEdit = changeTag;
    duringDownload = () =>
    {
        duringDownload = null;
        cache.Edit(id, new() { ["flagged"] = true });
        cache.Enqueue(id, "update", J.Node(new { flagged = true }), cache.Reminder(id).Text("change_tag"));
    };
    events.Clear();
    await sync.Sync(false, default).WaitAsync(TimeSpan.FromSeconds(5));
    Check(!events.Contains("sync_warning") && events.Last() == "sync_finished", "an edit arriving during download is not a blocked subtask");
    Check(changeTag == beforeEdit + 1 && cache.PendingCount == 0 && cache.Reminder(id).Flag("flagged"), "a concurrent edit uploads once");
    cache.Edit(id, new() { ["title"] = "My local version" }); cache.Enqueue(id, "update", J.Node(new { title = "My local version" }), cache.Reminder(id).Text("change_tag"));
    serverRecord!["recordChangeTag"] = "externally-changed"; serverRecord["fields"]!["TitleDocument"] = CloudKit.String(AppleDocument.Encode("Remote version"));
    await sync.Sync(false, default); Equal(1, cache.Conflicts.Count, "remote change becomes conflict");
    Equal("My local version", cache.Conflicts[0]!["local"].Text("title"), "conflict preserves local"); Equal("Remote version", cache.Conflicts[0]!["remote"].Text("title"), "conflict preserves remote");
    Equal(0, cache.Pending().Count, "conflicting upload leaves normal queue");
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(syncRoot, true); }
var shutdownRoot = Path.Combine(Path.GetTempPath(), "reminders-shutdown-tests-" + Guid.NewGuid().ToString("N"));
try
{
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var service = new ReminderService(shutdownRoot, new MemorySecrets(), () => new BlockingHandler(started));
    var login = service.CallAsync("login", JsonSerializer.SerializeToElement(new { apple_id = "test@example.com", password = "test" }));
    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check((await service.CallAsync("auth_status", JsonSerializer.SerializeToElement(new { }))).ValueKind == JsonValueKind.Object, "status remains available during sign-in");
    await service.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    try { await login; throw new Exception("shutdown should cancel sign-in"); } catch (OperationCanceledException) { Check(true, "shutdown cancels active direct call"); }
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(shutdownRoot, true); }
await AuthVerificationChecks.RunAsync(Check);
await BrowserSessionTrustChecks.RunAsync(Check);
await ICloudRegionChecks.RunAsync(Check);
await SignOutChecks.RunAsync(Check);
await CacheRecoveryChecks.RunAsync(Check);
await UnsyncedRecoveryChecks.RunAsync(Check);
await WriteCompatibilityChecks.RunAsync(Check);
await ReminderListEditingChecks.RunAsync(Check);
await SubtaskChecks.RunAsync(Check);
await SubtaskSyncChecks.RunAsync(Check);
await BugAuditChecks.RunAsync(Check);
await LatestRequestChecks.RunAsync(Check);
await ReminderEditPatchChecks.RunAsync(Check);
AppleSignInPolicyChecks.Run(Check);
RecurrenceWireFormatChecks.Run(Check);
await RecurrenceAndSyncChecks.RunAsync(Check);
await NativeReminderWriteChecks.RunAsync(Check);
await NotesChecks.RunAsync(Check);
NoteFormattingChecks.Run(Check);
await RecurrenceEditingChecks.RunAsync(Check);
await ReadOnlyTagChecks.RunAsync(Check);
await DemoAccountChecks.RunAsync(Check);
SignInTroubleshootingChecks.Run(Check);
EnglishUiResourceChecks.Run(Check);
ReminderGroupingChecks.Run(Check);
PaneSizingChecks.Run(Check);
OnboardingChecks.Run(Check);
Console.WriteLine($"Passed {passed} backend and scheduling checks.");

sealed class MemorySecrets : ISecrets
{
    private readonly Dictionary<string, string> data = new(); public int Writes; public int FailWriteAfter = int.MaxValue;
    public string? Read(string service, string account) => data.GetValueOrDefault(service + ":" + account);
    public void Write(string service, string account, string value) { if (Writes++ >= FailWriteAfter) throw new IOException("injected write failure"); data[service + ":" + account] = value; }
    public void Delete(string service, string account) => data.Remove(service + ":" + account);
}
sealed class ResponseHandler(Func<HttpResponseMessage> response) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(response());
}
sealed class ScriptHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> response) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => response(request);
}
sealed class BlockingHandler(TaskCompletionSource started) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        started.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); throw new InvalidOperationException();
    }
}
