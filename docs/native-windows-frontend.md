# Native Windows frontend

The desktop client is a C# WinUI 3 application using the Windows App SDK. Its
shell is composed from Windows controls including `NavigationView`, `InfoBar`,
`CommandBar`, `ListView`, `ContentDialog`, `CalendarDatePicker`, `TimePicker`,
`ToggleSwitch`, `InfoBadge`, and the platform theme resources.

The reminder interface uses native Windows controls. Apple-device sign-in opens
Apple's page in a full-window WebView2 with an isolated profile. The toolbar
shows the site, **Back**, **Reload** and **Open in app**. Native SMS sign-in
remains available. A Debug build with `--preview-apple-popup` loads the
account-free popup fixture for checking navigation and the return to the app.

## Integrated C# backend

Reminders.Core runs in the WinUI process. SyncClient makes asynchronous calls
and forwards authentication, sync and conflict events onto the UI dispatcher.
SQLite and authentication work run off the UI thread. The service cancels outstanding
work before disposing its cache and HTTP client.

The SQLite schema and Windows Credential Manager target names remain compatible.
There is no executable discovery, child process or JSON pipe. Unpackaged data is
under %LOCALAPPDATA%\RemindersSync; Windows may virtualize it for an MSIX app.

## Demo mode

`--demo` is a first-class, side-effect-free UI testing mode. It does not start
the backend or access the real cache. Sample lists, reminders and notes live
only in memory. The sign-in screen exposes the same path through an **Explore
the UI with sample data** button. The separate local test account supports
reminders only.

## UI strings

The WinUI project stores its English UI text in `Strings/en-US/Resources.resw`.
Use `x:Uid` for static XAML and enter each property as `ElementId.Property` in the
catalog. Use the fully qualified WinUI namespace for attached properties, including
tooltips and accessibility names. Use `L10n.Get` for dynamic labels and `L10n.Format`
for complete messages with positional placeholders. Add a resource comment when a
placeholder's meaning needs context and use separate keys for singular and plural
sentences. C# lookups of XAML property resources use a slash, such as `DetailNotes/Header`.

Keep display keys independent of navigation, sorting, and sync identifiers. The
in-process backend can attach a resource key and arguments to an error or sync
event. WinUI formats those messages and retains the original diagnostic messages
for logging. Notification plans pass reminder names, counts, and dates to WinUI
for display. Calendar headings and note dates use the interface language.
The short time format follows Windows regional settings.

The portable build loads `Reminders.pri`. MSIX imports it into `resources.pri`
under the package identity and verifies the default English strings during
packaging. Run the Core and updater tests, then verify the x64 Demo and MSIX on
Windows. Check a button and its accessible name, open the reminder editor and
Settings, and repeat on Windows with a non-English display language to verify
the English resource fallback.

## Reminder and sidebar controls

Tasks with subtasks have an expand/collapse arrow. Select an unfinished task
and use **Add subtask** in its details pane to create a child in the same list.
See [subtask behavior and validation](subtasks.md) for family edits, filtered
views, offline sync and repeat limitations.

Select a task, choose its destination in the details pane's **List** picker,
then click **Save changes** to move it. The picker follows sidebar list order
and excludes groups. Moves are saved locally and queued for iCloud when offline;
the task leaves its previous list as soon as it is saved. Demo mode supports
the same interaction with its sample lists.

Only Today shows a count badge. Today includes unfinished reminders due today
or earlier; Upcoming shows all unfinished dated reminders, including overdue
work. Overdue dates include an **Overdue** label and use the Windows critical
(red) color. All-day reminders become overdue on the following day; timed
reminders become overdue after their due time.

Right-click a list (or press Shift+F10 while it is focused) to change its icon
and color or move it up/down. These preferences are stored on this PC in
`%LOCALAPPDATA%\RemindersForWindows\ui-settings.json`; they do not modify
list metadata in iCloud. The existing sidebar open/collapsed preference is
preserved when customization is saved.

Sync now acts as a command and leaves the active list selected. Settings is a
scrollable dialog with General, Sync & storage, Account, and About pages. General
includes theme, default list, notifications, animation and pane sizing. Sync &
storage includes status, sync interval, setup help, selective unsynced-change
recovery and full cache reset. Account contains Sign out; About contains update
checks and the offline privacy policy. Update checks and recovery review remain
inside Settings, preserving unsaved preferences when returning.

The New reminder popup accepts notes, list, optional due date, all-day/time,
priority, flag, and a repeating schedule before saving. Details uses the same
grouped layout and allows daily/weekly/monthly/yearly recurrence changes after
creation. Tags remain visible and filterable, but are edited in Apple Reminders.
Opening New reminder from Today defaults the due date to today; opening it from
a list uses that list. Completion holds the checked
row for 180 ms, then fades it over 420 ms before refreshing. Windows' reduced
motion preference and the app's animation toggle disable that delay.

Demo mode includes an overdue reminder and supports filtering, creation,
completion, customization, settings, and deletion in memory.

Drag the divider to either extreme to use the full-width reminder list. Selecting
a reminder then opens full-width details with **Back to reminders**, as in a
narrow window. Back restores the list. Intermediate splits keep both panes
readable; double-click the divider, press Home, or choose automatic detail sizing
in Settings to restore automatic layout. Saved custom endpoint sizes use the
same navigation after restarting.

Sync notices occupy a separate row above the page. Their drop-down animation
respects reduced motion. The title bar and divider match the
selected theme. The Completed page hides the completed-reminders switch and
retains the reminder count; other views retain the switch.

## Calendar and notes

With no reminder selected, the details pane shows a month and recent notes.
The overview requests only list IDs, due dates and completion states for the
month. The overview and full calendar share a local index of note IDs, titles
and last edit times. Only cached notes with a readable document qualify.
The app groups notes by local date and discards this index on leaving Notes
or changing accounts. Opening the Notes page starts its own sync.

Below 648 DIPs of available content width, the agenda moves below the month.
The notes list and editor use one pane at a time, and selecting a note opens
its editor. A pending edit stays visible across a resize. The same save prompt
guards Back, switching pages and closing the window.

### Manual UI verification

Run `scripts\run-windows.ps1 -Demo`, then check:

- Today is the only sidebar item with a badge; the sample overdue item is red
  and labeled in Today and Upcoming.
- Sync now can be clicked repeatedly without replacing the selected list.
- Right-click a list, change its icon/color, and move it up/down; tags and the
  active list remain available.
- The add popup validates an empty title, allows an undated reminder, and saves
  due date, time, priority, flag, and recurrence together. Tags are read-only.
- Open a task from Inbox, change **List** to Work, and save. It should leave
  Inbox and appear in Work. From All, moving it again should retain selection
  and update the details header. Other task fields should keep their values.
- Settings opens on the current theme; Save applies changes and Cancel keeps
  the prior settings. Reopening shows the saved values.
- Completing a reminder visibly checks it before it leaves the list; disabling
  animation removes the pause.
- Drag the divider to either endpoint, then select a reminder:
  full-width details and Back must be available. Back returns to the list with
  the divider still collapsed. Reopen the divider and check split-view editing.
- Repeat with Settings' Custom detail share at both endpoints, then check
  automatic detail sizing in a narrow window and an intermediate custom split.
- Completed hides the completed-reminders switch; returning to All or a list
  shows it again. The reminder count stays visible.
- About checks for updates without closing Settings. Sync & storage keeps the
  unsynced-task review and Back navigation within the same dialog.

For persistence checks, run the regular app and restart after customizing a
list. Demo mode intentionally does not write preferences.

### Desktop integration checks

Use the in-memory demo for list tools. For shell integration use a disposable
profile with a test account and no other instance of this build running.

- In each appearance, narrow the list pane with a long list name. The title
  should shrink on one line and regain its normal size when the pane widens.
- Choose **… → Edit multiple reminders**. Check that each open row has one
  outlined selection box in light and dark modes. Selecting a row should
  fill the box and highlight the row without completing it. Check all five
  actions in the side pane, then remove a selection with **×**. Select all,
  filter the list, collapse a parent and check the count against visible rows.
  Try **Cancel** and **Esc**. Check that moving and scheduling require a
  destination and date respectively. Resize with an action selected and check
  that the dropdown below the list retains it.
- Complete a parent and a selected child together. **Ctrl+Z**
  restores only their prior states. While typing in a text field, verify
  that undo stays in the editor. Completed repeating occurrences cannot be
  undone. Direct child counts include completed children hidden by the view.
- Open **Calendar** below **Upcoming** in both sidebars, starting from a
  filtered list. Check that dots match the distinct list colors of open
  reminders and a gray dot marks completed reminders on their due date.
  Switch light and dark themes without closing Calendar. Verify that today
  stays readable and pressing a date keeps the number visible. In Apple
  style, resize the window and check that both highlights stay circular.
  Try **Today**, an empty day and a day with enough reminders
  to scroll the agenda. Narrow the window until the agenda moves below the
  month and verify the weekday headings and outer weeks fit. Use **+**
  to add a reminder for another date and open its editor. Change days with
  unsaved edits, cancel, then use Back. Complete the last reminder on that
  date and verify its dot turns gray without resetting the month. Uncheck
  the reminder to restore its list color. Delete it to clear the dot.
  The calendar reads up to 10,000 dated rows across all lists, prioritizing
  open reminders and then the most recent completed due dates.
- Select a date with a gold dash in the reminder overview. Check that the
  calendar shows the matching notes under the agenda. On a busy day, use the
  note count beside the date to reach the filtered list without scrolling.
  Clear the filter and verify that notes from other dates return.
- Edit a sample note, narrow the window and choose Back. Try canceling,
  discarding and saving. Check that a saved note moves to the top of recent
  notes and that its date opens the correct agenda. Use **Add reminder** and
  verify that only the title is prefilled, even if it contains a date.
- Review a sync conflict. The dialog always shows both titles, then only
  differing notes, list, date, repeat, priority, flag and completion/deletion.
- On an installed build, opt into startup, tray mode and quick add. Close the
  main window, add a reminder with **Ctrl+Alt+R**, then reopen using the tray.
  Check that launching the same build again opens the existing window.
  Verify the tray's Exit command checks for unsaved changes.
- Change the quick add shortcut in **General → Windows integration**.
  Check that a collision keeps the dialog open and the old binding active.
  Save a free combination, relaunch, verify only the new keys work, then
  reset to the default. Disabling quick add should release the shortcut.
- Open quick add while another app has focus. Type immediately, without
  clicking, and press **Enter**. Try `Call the Doctor on 12/3 @ 4PM !!!`
  in both forms. Check the saved title, local date order, time and priority.
  Test unchecking the preview, overriding fields, Shift+Enter in notes,
  repeating a reminder and pressing the shortcut again with a draft open.
  A Debug build with `--preview-quick-add` opens the form with sample data.
- Verify a single due alert can be completed, snoozed for ten minutes or
  deferred to tomorrow. Check for retry after a failed Windows submission.
  A reschedule invalidates old buttons. The planner acknowledges each
  individual notification or group only after Windows assigns an ID.
- Verify the overdue badge, system notification sounds and silent option.
  MSIX also includes the Chime sound. On Windows 11, pin Today to the Widgets
  board, enable titles and check that signing out clears them.
- Confirm the next launch after an upgrade shows the new highlights once,
  and a clean profile still starts at Welcome.

## Build

Node.js and npm are not used. Run these commands from the repository root:

```powershell
.\scripts\run-windows.ps1
.\scripts\run-windows.ps1 -Demo
.\scripts\build-windows.ps1
.\scripts\build-windows.ps1 -Architecture ARM64
.\scripts\build-msix.ps1 -Architecture x64
```

The release output is a self-contained x64 folder under `dist-windows`.
ARM64 output is written to `dist-windows-arm64`, and MSIX packages are written
to `dist-msix`.
For prerequisites, direct executable commands, tests, and troubleshooting, see
[Getting started on Windows](getting-started.md).
