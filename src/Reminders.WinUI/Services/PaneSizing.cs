namespace Reminders.Windows.Services;

internal readonly record struct PaneWidths(bool Compact, double List, double Details);

internal static class PaneSizing
{
    public const double MinimumWidth = 320;
    public const double DividerWidth = 8;

    public static PaneWidths Calculate(double width, double? detailFraction, bool detailSelected = false)
    {
        width = double.IsFinite(width) ? Math.Max(0, width) : 0;
        var custom = detailFraction is { } value && double.IsFinite(value);
        if (width < MinimumWidth * 2 + DividerWidth) return new(true, width, width);
        var available = width - DividerWidth;
        var fraction = custom ? Math.Clamp(detailFraction!.Value, 0, 1) : 0.5;
        // Either endpoint uses list -> full-width task navigation. Keep an edge
        // divider on the list so dragging inward can restore a readable split.
        if (fraction is 0 or 1)
            return detailSelected ? new(true, width, width) : new(false, available, 0);
        // Intermediate shares stay readable rather than creating a sliver.
        var details = Math.Clamp(available * fraction, MinimumWidth, available - MinimumWidth);
        return new(false, available - details, details);
    }

    public static (double Month, double Agenda) CalendarHeights(PaneWidths panes, double height, bool showLegend = false)
    {
        // Allow six 34-DIP day rows plus native month controls. Below this
        // height only the month scrolls, leaving a usable agenda in view.
        var header = panes.Compact ? 48 : 64;
        var chrome = header + 28 + (showLegend ? 36 : 0);
        var minimumMonth = panes.Compact ? 308 : 352;
        var agenda = panes.Compact ? Math.Clamp(Math.Min(height - chrome - minimumMonth, height * .38), 156, 340) : 0;
        var month = Math.Clamp(Math.Min(panes.List * .9 + 52, height - chrome - agenda), minimumMonth, 652);
        return (month, agenda);
    }

    public static PaneWidths Notes(double width)
    {
        if (!double.IsFinite(width)) width = 0;
        width = Math.Max(0, width);
        if (width < 648) return new(true, width, width);
        var list = Math.Clamp(width * .36, 288, 380);
        return new(false, list, width - list);
    }

    public static double? Resize(double width, double? detailFraction, double delta)
    {
        var sizes = Calculate(width, detailFraction);
        if (sizes.Compact || !double.IsFinite(delta) || delta == 0) return detailFraction;
        var available = sizes.List + sizes.Details;
        var requested = sizes.Details - delta;
        if (requested <= 0) return sizes.Details == 0 ? Math.Clamp(detailFraction ?? 0, 0, 1) : 0;
        if (requested >= available) return 1;
        var minimumFraction = MinimumWidth / available;
        return Math.Clamp(requested / available, minimumFraction, 1 - minimumFraction);
    }
}
