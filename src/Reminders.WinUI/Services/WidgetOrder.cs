namespace Reminders.Windows.Services;

internal static class WidgetOrder
{
    // Keep new reminders in their due-date slots until the user moves them.
    public static IReadOnlyList<T> Apply<T>(IReadOnlyList<T> items, IReadOnlyList<string> order, Func<T, string> id)
    {
        if (order.Count == 0 || items.Count < 2) return items;
        var byId = items.ToDictionary(id);
        var saved = order.Where(byId.ContainsKey).Distinct().ToArray();
        var known = saved.ToHashSet();
        var index = 0;
        return items.Select(item => known.Contains(id(item)) ? byId[saved[index++]] : item).ToArray();
    }

    public static List<string> Move(IEnumerable<string> order, IEnumerable<string> visible,
        List<string> group, int from, int to)
    {
        var item = group[from];
        group.RemoveAt(from);
        group.Insert(to, item);
        var remaining = visible.Except(group).ToHashSet();
        return order.Where(remaining.Contains).Concat(group).ToList();
    }
}
