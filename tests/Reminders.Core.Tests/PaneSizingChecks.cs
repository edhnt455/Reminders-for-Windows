using Reminders.Windows.Services;

internal static class PaneSizingChecks
{
    public static void Run(Action<bool, string> check)
    {
        foreach (var width in new[] { 0d, 320, 480, 647, 648, 720, 1024, 1920 })
        {
            var notes = PaneSizing.Notes(width);
            check(width < 648 ? notes.Compact && notes.List == width && notes.Details == width :
                !notes.Compact && notes.List is >= 288 and <= 380 && notes.Details >= 360 && notes.List + notes.Details == width,
                "Notes collapse to a single pane before the editor toolbar would clip");
        }
        var justAfterMidnight = new DateTimeOffset(new DateTime(2026, 12, 31, 0, 0, 1, DateTimeKind.Local));
        check(NoteDates.LocalTime(justAfterMidnight.ToUnixTimeMilliseconds())?.Date == justAfterMidnight.Date &&
            NoteDates.LocalTime(justAfterMidnight.AddSeconds(-2).ToUnixTimeMilliseconds())?.Date == justAfterMidnight.Date.AddDays(-1),
            "Last-edit dates use local midnight");
        check(new long[] { -1, 0, 253402300800000, long.MaxValue }.All(stamp => NoteDates.LocalTime(stamp) is null),
            "Unspecified and invalid times never create calendar marks");
        var balanced = PaneSizing.Calculate(1008, null);
        check(!balanced.Compact && balanced.List == 500 && balanced.Details == 500, "Automatic panes share usable width equally");
        var custom = PaneSizing.Calculate(1008, 0.65);
        check(custom.List == 350 && custom.Details == 650, "Custom detail share applies to usable width");
        var smaller = PaneSizing.Calculate(808, 0.65);
        check(smaller.List == 320 && smaller.Details == 480, "Shrinking the window preserves a readable list despite its saved custom share");
        check(PaneSizing.Calculate(1008, 0.65) == custom, "Custom share returns when window grows");
        var narrow = PaneSizing.Calculate(647, null);
        check(narrow.Compact && narrow.List == 647 && narrow.Details == 647, "Automatic sizing uses full-width single panes in narrow windows");
        var boundary = PaneSizing.Calculate(648, null);
        check(!boundary.Compact && boundary.List == 320 && boundary.Details == 320, "Automatic panes fit exactly at minimum width");
        var wideCalendar = PaneSizing.CalendarHeights(balanced, 720);
        check(wideCalendar.Month > 352 && wideCalendar.Agenda == 0, "Side-by-side calendar expands the month and reserves no bottom row");
        var stacked = PaneSizing.CalendarHeights(narrow, 680);
        check(stacked.Agenda >= 200 && stacked.Month >= 308 && stacked.Month + stacked.Agenda + 76 <= 680,
            "Stacked calendar fits six weeks and the selected day's agenda");
        var compact = PaneSizing.CalendarHeights(PaneSizing.Calculate(404, null), 551);
        check(compact.Month >= 308 && compact.Agenda >= 156 && compact.Month + compact.Agenda + 76 <= 551,
            "Compact calendar fits all six weeks in a short desktop window");
        var legend = PaneSizing.CalendarHeights(balanced, 560, showLegend: true);
        check(legend.Month >= 352 && legend.Month + 128 <= 560, "Calendar reserves room for the note marker legend");
        var shortCalendar = PaneSizing.CalendarHeights(narrow, 400);
        check(shortCalendar.Month == 308 && shortCalendar.Agenda == 156, "Short windows keep the agenda usable while the month scrolls");
        foreach (var fraction in new double?[] { null, 0, 0.001, 0.05, 0.2, 0.8, 0.999, 1, -1, 2, double.NaN, double.PositiveInfinity })
        {
            foreach (var width in new[] { 648d, 649, 808, 1008, 2008 })
            {
                var sizes = PaneSizing.Calculate(width, fraction);
                var edge = fraction is { } saved && double.IsFinite(saved) && (saved <= 0 || saved >= 1);
                check(edge
                    ? !sizes.Compact && sizes.List == width - 8 && sizes.Details == 0
                    : !sizes.Compact && sizes.List >= 320 && sizes.Details >= 320 && Math.Abs(sizes.List + sizes.Details + 8 - width) < 0.001,
                    "Edge preferences keep a full-width list; intermediate splits keep both panes readable");
                var selected = PaneSizing.Calculate(width, fraction, detailSelected: true);
                check(edge ? selected.Compact && selected.List == width && selected.Details == width : selected == sizes,
                    "Selecting a task at either endpoint uses full-width details without changing ordinary splits");
            }
            foreach (var width in new[] { 0d, 8, 300, 400, 647 })
            {
                var sizes = PaneSizing.Calculate(width, fraction);
                check(sizes.Compact && sizes.List == width && sizes.Details == width, "Narrow windows use a full-width single pane even with a custom split");
                check(PaneSizing.Calculate(width, fraction, detailSelected: true) == sizes, "Selection and Back retain the full content width in narrow windows");
            }
        }
        var formerFullPreview = PaneSizing.Calculate(1008, 1);
        check(formerFullPreview.List == 1000 && formerFullPreview.Details == 0, "An old fully expanded preview preference starts with the task list instead of an empty preview");
        var formerSliver = PaneSizing.Calculate(1008, 0.01);
        check(formerSliver.List == 680 && formerSliver.Details == 320, "An old sliver preference cannot squash the placeholder or editor");
        check(PaneSizing.Calculate(1008, double.NaN) == balanced, "Invalid saved share falls back to automatic sizing");
        check(PaneSizing.Calculate(647, double.NaN).Compact, "Invalid custom preference uses compact automatic sizing");
        check(PaneSizing.Calculate(double.NaN, null).Compact, "Invalid or unmeasured width stays compact");
        check(PaneSizing.Calculate(8, 0.5).Compact, "A window smaller than the divider cannot split");

        foreach (var endpoint in new[] { 0d, 1 })
        {
            foreach (var width in new[] { 648d, 1008, 2008 })
            {
                var listOnly = PaneSizing.Calculate(width, endpoint);
                var opened = PaneSizing.Calculate(width, endpoint, detailSelected: true);
                check(opened.Compact && opened.List == width && opened.Details == width,
                    "Clicking a task at either extreme opens full-width details with Back navigation");
                check(PaneSizing.Calculate(width, endpoint, detailSelected: false) == listOnly && !listOnly.Compact && listOnly.Details == 0,
                    "Back restores the full-width list and its reachable resize handle for either extreme");
            }
            var restored = PaneSizing.Calculate(1008, PaneSizing.Resize(1008, endpoint, -24));
            check(!restored.Compact && restored.List == 680 && restored.Details == 320,
                "Dragging inward from either endpoint restores a readable split immediately");
        }
        check(PaneSizing.Resize(1008, null, 1000) == 0, "Dragging all the way right intentionally selects the collapsed-details endpoint");
        check(PaneSizing.Resize(1008, null, -1000) == 1, "Dragging all the way left intentionally selects the expanded-details endpoint");
        var minimumDetails = PaneSizing.Resize(1008, null, 200);
        var minimumList = PaneSizing.Resize(1008, null, -200);
        check(Math.Abs(minimumDetails!.Value - 0.32) < 0.000001, "Intermediate resizing still stops at a readable editor width");
        check(Math.Abs(minimumList!.Value - 0.68) < 0.000001, "Intermediate resizing still stops at a readable list width");
        check(PaneSizing.Resize(1008, null, 499) == minimumDetails && PaneSizing.Resize(1008, null, 500) == 0,
            "Cumulative dragging can pass the minimum-width stop and reach the endpoint");
        check(Math.Abs(PaneSizing.Resize(1008, minimumDetails, -24)!.Value - 0.344) < 0.000001, "Dragging away from the minimum expands details immediately");
        check(Math.Abs(PaneSizing.Resize(1008, minimumList, 24)!.Value - 0.656) < 0.000001, "Dragging away from the maximum expands the list immediately");
        check(Math.Abs(PaneSizing.Resize(1008, 0.01, -24)!.Value - 0.344) < 0.000001, "An old tiny saved share resizes from its visible width without a dead zone");
        check(Math.Abs(PaneSizing.Resize(1008, 0.99, 24)!.Value - 0.656) < 0.000001, "An old expanded saved share resizes from its visible width without a dead zone");
        check(PaneSizing.Resize(1008, 0.5, double.NaN) == 0.5, "An invalid drag delta leaves the split unchanged");
        check(PaneSizing.Resize(647, null, 24) is null, "Resizing does not change a compact automatic layout");
        check(PaneSizing.Resize(400, 0.65, -24) == 0.65, "Compact resizing leaves the saved preference intact for a wider window");
        check(PaneSizing.Resize(1008, null, 0) is null, "A zero drag does not change automatic sizing into a custom split");
        check(PaneSizing.Resize(1008, 1, 24) == 1, "The list's outer edge preserves the chosen expanded endpoint");
    }
}
