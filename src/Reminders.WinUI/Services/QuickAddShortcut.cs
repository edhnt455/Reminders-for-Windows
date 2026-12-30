using System.Globalization;

namespace Reminders.Windows.Services;

internal sealed record QuickAddShortcut(string Modifiers, string Key)
{
    public static readonly QuickAddShortcut Default = new("Ctrl+Alt", "R");
    // Win32 MOD_* flags. Windows-key combinations and F12 are reserved.
    private static readonly Dictionary<string, uint> ModifierFlags = new()
    {
        ["Ctrl+Alt"] = 3, ["Ctrl+Shift"] = 6, ["Alt+Shift"] = 5, ["Ctrl+Alt+Shift"] = 7,
        ["Ctrl"] = 2, ["Alt"] = 1
    };

    public static readonly string[] ModifierChoices = ModifierFlags.Keys.ToArray();
    public static readonly string[] KeyChoices = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789".Select(c => c.ToString())
        .Concat(Enumerable.Range(1, 11).Select(i => "F" + i.ToString(CultureInfo.InvariantCulture))).Append("Space").ToArray();
    public uint Flags => ModifierFlags[Modifiers] | 0x4000; // MOD_NOREPEAT
    public uint VirtualKey => Key switch
    {
        "Space" => 0x20,
        { Length: 1 } => Key[0],
        _ => 0x70u + uint.Parse(Key.AsSpan(1), CultureInfo.InvariantCulture) - 1
    };
    public override string ToString() => $"{Modifiers}+{Key}";

    public static QuickAddShortcut FromSetting(string value)
    {
        var split = value.LastIndexOf('+');
        return split > 0 && ModifierFlags.ContainsKey(value[..split]) && KeyChoices.Contains(value[(split + 1)..])
            ? new(value[..split], value[(split + 1)..]) : Default;
    }
}

// Reserve the new combination while Settings is still open. Keep the previous
// registration until the preference has been saved successfully.
internal sealed class ShortcutRegistration(Func<int, QuickAddShortcut, bool> register, Action<int> unregister)
{
    private int activeId = 42;
    private int SpareId => activeId == 42 ? 43 : 42;
    private QuickAddShortcut? active;
    private QuickAddShortcut? pending;

    public bool Handles(nuint id) => active is not null && id == (nuint)activeId;

    public bool TryReserve(QuickAddShortcut? next)
    {
        if (pending == next && next is not null) return true;
        CancelReservation();
        if (next is null || next == active) return true;
        if (!register(SpareId, next)) return false;
        pending = next;
        return true;
    }

    public void CancelReservation()
    {
        if (pending is not null) unregister(SpareId);
        pending = null;
    }

    public bool Apply(QuickAddShortcut? next)
    {
        if (!TryReserve(next)) return false;
        if (active == next) return true;
        if (active is not null) unregister(activeId);
        activeId = SpareId;
        active = next;
        pending = null;
        return true;
    }
}
