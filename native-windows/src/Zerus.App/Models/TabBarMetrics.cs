namespace Zerus.App.Models;

/// <summary>
/// Width rules for the tab strip (port of macOS <c>MacTabBarMetrics</c>).
/// Tabs share the available width between a minimum and maximum; once they
/// reach the minimum, the tabs that no longer fit move into the overflow
/// "+N" chip. The strip never scrolls.
/// </summary>
internal readonly record struct TabBarMetrics
{
    public const double Minimum = 110;
    public const double Maximum = 200;
    public const double Spacing = 4;
    public const double Chip = 58;

    public bool Overflowing { get; }

    /// <summary>Number of tabs drawn in the strip; the rest are listed by the chip.</summary>
    public int Shown { get; }
    public double Tab { get; }
    public double Active { get; }

    /// <param name="activeIdeal">The width the active tab needs for its full title.</param>
    public TabBarMetrics(double available, int count, double activeIdeal)
    {
        available = Math.Max(0, available);
        if (count <= 0)
        {
            return;
        }
        var active = Math.Min(Maximum, Math.Max(Minimum, activeIdeal));
        var others = count - 1;
        Overflowing = active + others * (Minimum + Spacing) > available;
        var room = Overflowing ? Math.Max(0, available - Chip - 6) : available;
        active = Math.Min(active, room);
        var fit = (int)Math.Max(0, (room - active) / (Minimum + Spacing));
        Shown = Overflowing ? Math.Min(count, 1 + fit) : count;
        var rest = Shown - 1;
        var gaps = Spacing * rest;
        var tab = rest == 0 ? active : Math.Min(Maximum, Math.Max(Minimum, (room - active - gaps) / rest));
        // With room to spare, the active tab matches the others rather than standing out.
        if (tab > active)
        {
            tab = Math.Min(Maximum, (room - gaps) / Shown);
            active = tab;
        }
        Tab = tab;
        Active = active;
    }

    /// <summary>The tabs drawn in the strip: leading tabs in order, always including the active one.</summary>
    public List<T> Visible<T>(IReadOnlyList<T> tabs, T? active)
    {
        var result = tabs.Take(Shown).ToList();
        if (active is not null && tabs.Contains(active) && !result.Contains(active) && result.Count > 0)
        {
            result[^1] = active;
        }
        return result;
    }
}
