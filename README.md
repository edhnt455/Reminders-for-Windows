<div align="center">
<img src="src/Reminders.WinUI/Assets/icon-v2.png" width="112" alt="Reminders app icon">

# Reminders for Windows

**A native WinUI 3 client for iCloud Reminders, written in C#/.NET.**

[Website](https://remindersforwindows.paulsavvas.com/) · [Downloads](https://remindersforwindows.paulsavvas.com/#download) · [Changelog](https://remindersforwindows.paulsavvas.com/changelog/)

<a href="https://apps.microsoft.com/detail/9PH6GW0M6G86">
  <img src="https://get.microsoft.com/images/en-us%20dark.svg" width="200" alt="Get Reminders for Windows from the Microsoft Store">
</a>
</div>

Apple does not ship Reminders for Windows. This project provides an offline-capable
Windows client with background sync and due-date notifications. The UI and iCloud
engine run in one process. Apple-device verification opens Apple's sign-in page
in Microsoft Edge WebView2; the reminder interface uses native Windows controls.

> This independent project is not authorized, sponsored, endorsed, or otherwise
> approved by Apple Inc. It uses private, undocumented iCloud interfaces that may
> change or stop working without notice. Read [LEGAL.md](LEGAL.md) before use.

Read the [Privacy Policy](PRIVACY.md) for account data, iCloud syncing, local
storage, notifications, update checks, and removal instructions. The same policy
is available offline from the sign-in screen and **Settings → About → Privacy policy**.

## Develop in Visual Studio

Open **Reminders.Windows.sln** in Visual Studio 2022 or newer with .NET desktop
development and Windows Application Packaging Project tools installed. Select
**x64** or **ARM64** and set **Reminders.Package** as the startup project to debug
the MSIX application. Configure a local signing certificate in the packaging
project before deploying; no signing key is committed to this repository.

The solution contains the WinUI app, its C# backend library, the MSIX packaging
project, and account-free backend/updater tests. Existing SQLite caches and Windows
Credential Manager entries retain their formats and names.

## Repository layout

- `src/`: WinUI application, C# backend, and MSIX packaging project.
- `tests/`: account-free backend, layout, and updater checks.
- `scripts/`: development, build, packaging, and CI verification tools.
- `docs/`: setup, architecture, protocol findings, research, and release notes.
- [`website/`](website/README.md) contains the Astro website, screenshots, and Vercel configuration.

See the [documentation index](docs/README.md) for user guides, developer notes,
validation and protocol research.

To help with the project, read [Contributing](CONTRIBUTING.md) and our
[Code of Conduct](CODE_OF_CONDUCT.md).

## Quick start: demo mode

To test the installed app without an iCloud account, use the
[local test account](docs/demo-account.md) through the normal sign-in form.
Its sample reminders and edits are stored separately on this PC and never sync
to iCloud. The credentials are documented on GitHub only.

With the .NET 8 SDK or newer installed on Windows:

```powershell
.\scripts\run-windows.ps1 -Demo
```

Demo mode keeps sample reminders and notes in memory, without opening the real
cache or connecting to iCloud. For a normal unpackaged development launch, omit
`-Demo`.

Choose **Settings → General → Appearance → Interface style → Apple-style** for an alternate
three-pane layout with colored sidebar icons, circular completion controls, and
a rounded details form. **Windows (original)** switches back immediately. The
choice is saved on this PC, and both styles support **Match Windows**, **Light**,
and **Dark** under Theme. Demo-mode settings stay in memory.

## Before signing in

On first launch, a welcome screen introduces the app and lets you explore sample
reminders without an account. **Get started** opens a five-screen guide explaining this version's account setup:
iCloud Reminders enabled, two-factor authentication using an Apple device or a
trusted phone number for SMS codes, Advanced Data Protection off, web data access allowed, and account
setup/updated terms completed on iCloud.com. Turning Advanced Data Protection off
changes encryption protection for the whole iCloud account; the guide explains
that choice and links to Apple's help. The app does not inspect or change these
settings for you.

For **iCloud account region**, choose **China mainland** for an account using iCloud
operated by GCBD. That option uses `www.icloud.com.cn` and `setup.icloud.com.cn`.
Choose **All other countries and regions** for the worldwide iCloud service at
`www.icloud.com` and `setup.icloud.com`. Both use `idmsa.apple.com` for Apple
authentication and the CloudKit server returned for the signed-in account.
The app remembers the region with the signed-in account. Sync pending changes
and resolve conflicts before switching regions. [Apple’s iCloud guidance for China mainland](https://support.apple.com/en-us/111754) · [China-region fork](https://github.com/0Gemini/Reminders-for-Windows-cn)

Completion is remembered on this PC. Reopen the guide from the sign-in screen,
an error's **Review iCloud setup** button, or **Settings → Sync & storage → iCloud setup and
troubleshooting**. Error guidance preserves Apple's message and offers next
steps without guessing an unreported cause. Troubleshooting can copy the error
and open the actual diagnostic-log folder, including in a Store installation.
Opening or closing the guide does not send another verification code or restart
the current sign-in session.

After your first successful login, a short, skippable app tour introduces the
sidebar, search, new reminders, details, completion, and sync. Finishing or skipping
the tour is remembered on this PC. Replay it from **Settings → About → Take the app tour**.

## Build and package

```powershell
.\scripts\check-prereqs.ps1 -Msix
.\scripts\build-msix.ps1 -Architecture x64
.\scripts\build-msix.ps1 -Architecture ARM64
```

Packages are written to `dist-msix`. Windows requires a signed MSIX; use a
certificate whose publisher matches the package identity:

```powershell
.\scripts\build-msix.ps1 -Architecture x64 -CertificateThumbprint YOUR_THUMBPRINT
```

Visual Studio's **Create App Packages** command also builds the package from the
same checked-in manifest and assets. For Microsoft Store distribution, associate
the packaging project with the assigned Store identity. Package versions must
increase for upgrades. See [Getting started](docs/getting-started.md).

Portable builds remain available through `scripts/build-windows.ps1`; the optional
Inno Setup installer remains available through `scripts/build-installer.ps1` for
existing users. MSIX installations use Windows/Store package deployment for
upgrades. The app's GitHub updater executes installers only for Inno installations;
MSIX and portable builds show a release link.

## App updates

Installer builds check GitHub for updates on launch and every six hours while
running. A banner offers **Install and restart** when a newer stable release is
available. You can also use **Settings → About → Check for updates**. The app downloads
the matching x64 or ARM64 installer, checks its size and GitHub SHA-256 digest,
then upgrades the existing installation and reopens. Reminder data, queued
changes, preferences and sign-in credentials are kept. Save unfinished edits
before restarting. Failed checks never prevent normal app use.

After an update with new highlights, **What's new** opens once with a summary
and the settings for those features.

Install a build containing the updater once to enable it. Portable, development
and MSIX builds offer a link to the release instead of running an installer.

To ship an update, increase `<Version>` in the WinUI project and the MSIX version
in `src/Reminders.Package/Package.appxmanifest` together, commit the changes,
and push a matching tag (for
example `v1.0.0`). The tagged commit must be on `main`. CI creates a draft with
installers, portable ZIPs, and Store submission packages for both architectures. Review and publish
that draft as a stable GitHub release; drafts and prereleases are ignored by
the updater. Committing code alone does not distribute an update.

## iCloud Notes (experimental)

Open **iCloud Notes** in the sidebar with your existing iCloud account. Opening this view downloads the private Notes folder list and note text to the local cache. The view refreshes on opening, on request and at the configured sync interval while idle. Searches stay on this PC.

The [notes view](docs/images/notes.png) puts the list and editor side by side. In a narrow window, select a note to open it and use **Back** to return to the list. **Ctrl+F** focuses search and **Ctrl+N** starts a note. If you leave with unsaved changes, you can save, discard or cancel.

Select the date in a note to see that day's reminders. **Add reminder** opens a draft with just the note title. Review the list and schedule before saving.

Select a folder and use **+** to create a note. **All notes** creates in the default folder. The first line becomes the title. **Save** writes directly to iCloud. If the cloud version changes during editing, the app can merge independent paragraph edits when line counts and checklist identities still match. For conflicting edits, compare the draft, iCloud content and starting version, then continue editing, save a copy or confirm discarding the draft. An unsaved draft lives only in the open editor. Deleting a note moves it to **Recently Deleted** in Apple Notes.

Use **Aa** to toggle title formatting on the first line. Select text and use **Ctrl+B**, **Ctrl+I** or **Ctrl+U** for bold, italic or underline. **Ctrl+S** saves changes while online. Paste inserts plain text. The cache stores the current inline document with its formatting and version in addition to searchable text. Older cached notes remain readable offline and load their formatting when reopened online. Clearing the app cache or switching accounts or iCloud regions removes these local documents.

Use the list menu to switch selected paragraphs to bullets, dashes, numbering or a checklist, adjust indentation or toggle completion. Choose the same type again to return to plain paragraphs. **Enter** continues a list and **Enter** on an empty item exits it. Click a checkbox to mark an item complete. **Ctrl+Z** and **Ctrl+Y** undo and redo text and formatting changes together.

Select text on one line and press **Ctrl+K** to add a web link. With no selection, the address becomes the link text. Place the caret in a link and press **Ctrl+K** to edit, open or remove it. Only HTTP and HTTPS links are supported. Opening a link sends its address to the default browser.

Use the history button beside a note to compare local versions. The history button beside the folder picker lists versions across notes, including notes moved to Recently Deleted. Select **Save a copy** to prepare a new draft in the selected folder, or explicitly choose replacement in an individual note. Review the result and press **Save** to write online. A replacement stops if iCloud changed in the meantime.

History only covers supported, editable private notes seen on this PC. It excludes attachments, shared notes and locked notes. **Sync and storage** shows the version count and estimated data size and lets you remove local history without changing iCloud. Clearing the app cache also removes this history.

This experimental feature uses undocumented interfaces. Try it with a disposable note first and verify the result on another device. Notes with unsupported formatting, attachments, locks or large external bodies may show a read-only text preview, a snippet or no content. Shared databases and local-only Apple notes are outside this view.

## What works

Choose the display language under **Settings → General → Appearance → App language**, save changes, and reopen the app. You can also follow your preferred Windows languages, with English as the fallback.

The app supports English, Simplified Chinese, Hindi, Spanish, Arabic, French, Bengali, Brazilian Portuguese, Indonesian, Urdu, Greek, German, and Italian. The first ten follow [Ethnologue’s 2026 worldwide ranking by total speakers](https://www.ethnologue.com/insights/ethnologue200/).

The Windows `.exe` setup asks which app language to install. A single-language install keeps that language and English. Choose **All languages** to switch among all 13 from Settings. To add languages later, run setup again. Silent upgrades retain the setup choice. For a silent install, pass `/APPLANGUAGE=de-DE` or `/APPLANGUAGE=all` with the usual Inno Setup silent flags. Portable and Store builds include all languages.

| Feature | Support |
|---|---|
| iCloud Notes (experimental) | Browse private folders, search locally, edit text and basic formatting, edit lists and checklists, manage web links and move supported notes to Recently Deleted |
| Lists and reminders | Read lists; read and write reminders |
| Subtasks | Nested display, expand/collapse and creation from task details ([behavior and validation](docs/subtasks.md)) |
| Titles, notes, due dates, priorities, completion and flags | Read and write |
| Smart lists | Today, Upcoming, All, Completed and Deleted |
| Search and sorting | Local SQLite queries |
| Tags | View and filter existing iCloud tags; manage tags in Apple Reminders ([research](docs/tag-sync-research.md)) |
| Repeated reminders | Create daily/weekly/monthly/yearly schedules; preserve supported repeats when completing |
| Sidebar list order | Saved on this PC across refreshes and restarts |
| Offline use | Read cached reminders and notes. Reminder edits queue for upload. Saving notes requires a connection. |
| Automatic sync | Launch/return, after edits, and every minute by default; incremental list/tag/rule updates |
| Authentication | Apple-hosted device verification or native SMS, terms acceptance, saved trust tokens and cookies |
| Conflicts | Preserve local/remote versions; discard selected unsynced changes in Settings without clearing the cache |
| Windows integration | Native controls, theme, badges and due notifications |

Creating or changing lists is unsupported: CloudKit Web Services list records do
not propagate to Apple devices. **Sign in with an Apple device** opens Apple's
own sign-in page in an isolated WebView2 window, allowing Apple to handle its
current device-verification flow. Choose **Trust** when Apple offers it. The
trusted session is saved in Windows Credential Manager; Apple can still expire
or revoke it. App-specific passwords do not authenticate this Reminders service.
Custom repeat rules the app cannot safely advance must be completed on an Apple
device. Live Apple interoperability still requires account validation. See
[sign-in options](docs/authentication.md) and [protocol findings](docs/protocol-findings.md).

## Windows controls

Under **Settings → General**, choose a notification sound and the alert time
for all-day reminders. Individual alerts let you complete a reminder, snooze
for ten minutes, or get a new alert tomorrow at your all-day alert time.
Snoozing leaves the iCloud due date unchanged.

- Under **Settings → Desktop widget**, choose whether closing the window hides
  it in the system tray (on by default) and whether to start with Windows.
  Right-click the tray icon to add a reminder, show or hide the desktop widget,
  or choose **Exit** to quit.
- Under **Windows integration**, enable **Quick add from any app**. Keep
  **Ctrl+Alt+R** or choose a modifier combination and a letter, digit, Space,
  or F1–F11. Use the reset button to restore the default. Save changes to
  apply the shortcut while Reminders is running.
- Press the shortcut and start typing. Add a date, time, repeat schedule,
  priority, flag or notes as needed. **Enter** saves, **Shift+Enter** adds a
  line in notes, and **Esc** closes quick add.
- In either creation window, try `Call the Doctor on 12/3 @ 4PM !!!`. Slash
  dates follow the Windows date order and use the next occurrence when the
  year is omitted. English weekdays, today, tomorrow, ISO dates and 12-hour
  or 24-hour times also work. A separate `!`, `!!` or `!!!` sets low, medium
  or high priority. Uncheck the preview to keep the literal title.
- With no reminder selected, the [side pane](docs/images/overview.png) shows
  a small calendar and up to three recent notes. Pick a date to open its
  agenda, select a note to read it, or use **+** beside recent notes to write one.
- In [Calendar](docs/images/calendar.png), dots match the list colors of open
  reminders. Gray marks completed reminders. A gold dash marks cached notes
  by their last edit date in local time. Select a day to see its reminders
  and up to four note previews. Select the note count to open the filtered
  list. **+** starts a reminder due that day.
- Choose **… → Edit multiple reminders** and check open reminders directly
  in the list. The side pane shows your selection. Use **×** to uncheck an
  item. In a narrow window, choose an action below the list. Choose
  **Save changes** to apply the action, or **Cancel** to leave
  selection mode without applying it. Moving or completing a parent also
  affects its children. Rescheduling keeps existing local times. Use **Ctrl+Z**
  to undo the last completion or deletion in this session, except advancing repeats.
- Enable the overdue badge to show a count on the taskbar. On Windows 11
  with the MSIX app, add **Today** to the Widgets board and enable reminder
  titles in Settings. The widget shows the first four open reminders due by
  today, including overdue items. Open the app to sync newer iCloud changes.

## Recovering unsynced changes

Open **Settings → Sync & storage → Discard unsynced changes** to review tasks
with queued uploads or conflicts. Select only the tasks to recover: new tasks
that never reached iCloud are removed locally, and existing tasks are restored
from fresh iCloud copies. This does not delete tasks in iCloud or clear the rest
of the cache. Unselected edits and saved sign-in are preserved.

**Clear app cache** in the same section resets the entire local reminder cache
and downloads it again. It requires confirmation when uploads or conflicts
would be lost. **Settings → Account → Sign out** removes saved sign-in while
retaining cached tasks and queued edits for a later sign-in.

## Architecture

```text
Reminders.WinUI (C# / WinUI 3)
        | direct asynchronous calls and events
Reminders.Core (C# / .NET 8)
        +-- Apple SRP authentication and Windows Credential Manager
        +-- CloudKit records, text documents and sync/conflict handling
        +-- SQLite cache, durable outbox and notification planning
Reminders.Package (Visual Studio MSIX project)
```

Cache and account operations execute off the UI dispatcher. Local reads remain
available during network requests. Edits and outbox entries commit together;
upload acknowledgments preserve and rebase newer queued edits. Sync has bounded
responses, pagination and a ten-minute deadline. Timed reminders without a
time zone use the local clock. Reminders with an explicit time zone retain
their absolute timestamps. Repeats keep their scheduled clock time across
daylight saving changes.

Unpackaged data is under `%LOCALAPPDATA%\RemindersSync`; Windows may virtualize
LocalAppData for packaged installations. Passwords and session tokens remain in
Windows Credential Manager, never SQLite. Review logs before sharing. See
[the frontend notes](docs/native-windows-frontend.md).

## Updating translations

Edit the [English WinUI resource catalog](src/Reminders.WinUI/Strings/en-US/Resources.resw) and its translations when changing UI text. All 13 catalogs can be edited and built without a translation service.

To use [General Translation](https://generaltranslation.com/en-US/docs/cli/reference/formats/resx-files) for a future refresh, confirm the project has sufficient translation quota. In GitHub, set `GT_API_KEY` as an Actions repository secret and `GT_PROJECT_ID` as an Actions repository variable. Once the workflow is on `main`, open **Actions → Update translations → Run workflow** and select `main`. Download the `translated-resources` artifact from the successful run and extract it into the repository root to review the catalogs and any updated lockfile.

From the repository root, run the CLI with Node.js 20 or later:

```sh
npx --yes gt@2.28.5 translate --config gt.config.json --dry-run
```

To refresh translations, set `GT_PROJECT_ID` and `GT_API_KEY` for your General Translation project in your shell, then run:

```sh
npx --yes gt@2.28.5 translate --config gt.config.json --save-local
```

On the first run, review the generated strings against the existing catalogs. After the first download, `--save-local` syncs edits tracked by `gt-lock.json`. Run the backend tests below and commit the reviewed catalogs and the generated lockfile together. The Windows build packages the checked-in resources and works without General Translation credentials.

## Tests

```powershell
dotnet run --project .\tests\Reminders.Core.Tests\Reminders.Core.Tests.csproj -c Release
dotnet run --project .\tests\AppUpdater.Tests\AppUpdater.Tests.csproj -c Release
dotnet build .\src\Reminders.WinUI\Reminders.WinUI.csproj -c Release -p:Platform=x64
```

Tests are account-free and cover independent SRP vectors, credential chunk recovery,
Apple text documents, cache/outbox behavior, DST dates and mocked HTTP. Live iCloud
interoperability requires a disposable account; see [SECURITY_AUDIT.md](SECURITY_AUDIT.md).

## Credits

Maintained and published by [Paul Savvas](https://paulsavvas.com).
Apple and iCloud are trademarks of Apple Inc., registered in the U.S. and other
countries and regions. Windows is a trademark of Microsoft Corporation.
Product names describe compatibility only; this project is not affiliated with
Apple or Microsoft.
