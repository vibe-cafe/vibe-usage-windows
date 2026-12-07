using System.Collections.Generic;
using System.Linq;
using System.Text;
using VibeUsage.Display;

namespace VibeUsage.App.Panel;

/// <summary>
/// What the panel's 30 s clock does to 订阅配额 (Mac <c>ModernQuotaCardBody</c>,
/// a <c>TimelineView</c> every 30 s that works the display out again). Pure, so
/// the split is unit-tested.
/// </summary>
internal static class QuotaClock
{
    /// <summary>
    /// Everything the card draws except what moves with the clock (each bar's
    /// triangle, the reset times Narrator reads and the popover's lines): its
    /// frame (<see cref="Structure"/>), 「刷新额度」 and each drawn row's inside
    /// (<see cref="RowContent"/>). Equal before and after a tick, only those
    /// moving parts move; different (a window passed its reset, a pace alert
    /// came or went), the card takes the change as for a new reading.
    /// </summary>
    /// <param name="foldOpen">The box under 「其余 N 个」 is drawn: its rows count like the others;
    /// folded, only which subscriptions it holds and its badge are drawn.</param>
    public static string Shape(QuotaPanelDisplay display, bool busy, bool foldOpen)
    {
        var s = new StringBuilder(Structure(display, foldOpen)).Append(display.IsRefreshing).Append(' ').Append(busy).Append('|');
        // What 「其余 N 个」 reads changes on the same button (a folded row paused, gone stale).
        if (display.Overview.Remainder is { } fold) s.Append(fold.AccessibilityLabel).Append('|');
        foreach (var row in DrawnRows(display, foldOpen)) s.Append(RowContent(row, busy)).Append('|');
        return s.ToString();
    }

    /// <summary>
    /// The card's frame: empty or not, which rows in which order, whether a
    /// click picks one and which is picked, 「其余 N 个」 (which subscriptions,
    /// its badge, whether its box is drawn). A change here draws the card again
    /// (#163: subscriptions enabled or reordered, a pick, the fold's badge);
    /// anything else changes the rows in place.
    /// </summary>
    public static string Structure(QuotaPanelDisplay display, bool foldOpen)
    {
        var s = new StringBuilder();
        s.Append(display.IsEmpty).Append('|').Append(display.Selectable).Append('|').Append(display.Selected)
            .Append('|').Append(display.Overview.Gap).Append('|').Append(string.Join(",", display.Overview.Rows.Select(r => r.Provider))).Append('|');
        if (display.Overview.Remainder is { } fold)
            s.Append("fold ").Append(fold.BadgeAttention).Append(' ').Append(string.Join(",", fold.Providers)).Append(' ').Append(foldOpen).Append('|');
        return s.ToString();
    }

    /// <summary>The rows the card draws: the first ones, and the folded ones when their box is drawn.</summary>
    public static IEnumerable<QuotaSubscriptionDisplay> DrawnRows(QuotaPanelDisplay display, bool foldOpen) =>
        display.Overview.Rows.Concat(foldOpen && display.Overview.Remainder is { } fold ? fold.HiddenRows : []);

    /// <summary>
    /// A row's inside as drawn: its tile badge, name, bars (label, fill, percent,
    /// whether a triangle shows) or the sentence in their place, and its way
    /// out (「重试」 waits while quotas read). A reading that changes it redraws
    /// the row's inside; the row's control stays (#163).
    /// </summary>
    public static string RowContent(QuotaSubscriptionDisplay row, bool busy)
    {
        var s = new StringBuilder();
        s.Append(row.Provider).Append(' ').Append(row.RowName).Append(' ').Append(row.Mode).Append(' ').Append(row.ShowsSkeleton).Append(' ')
            .Append(row.Attention).Append(' ').Append(row.TileAttention).Append(' ').Append(row.KeepsStateBesideMeters).Append(' ')
            .Append(row.RecoveryLabel).Append(' ').Append(row.Recovery).Append(' ').Append(row.Recovery == QuotaRecovery.Retry && busy);
        // The sentence in the bars' place is drawn only without bars (QuotaCard.MeterContents);
        // with bars its words are the pace comment, which only the popover shows.
        if (row.RowWindows.Count == 0 && !row.ShowsSkeleton) s.Append(" \"").Append(row.EmptyRowMessage).Append('"').Append(row.StrongMessage);
        foreach (var m in row.RowWindows)
        {
            // The fill follows the exact percent (the ticks' brightness too), the label its rounding.
            s.Append(" [").Append(m.Label).Append(' ')
                .Append(m.Percent(row.Mode) is double percent ? QuotaFormat.Percent(percent, row.Mode) + " " + percent.ToString("R", System.Globalization.CultureInfo.InvariantCulture) : "-").Append(' ')
                .Append(m.ExpectedPercent(row.Mode).HasValue).Append(']');
        }
        return s.ToString();
    }

    /// <summary>Where each of the row's bars has its triangle (0–1 of the bar), in the order drawn; null without one.</summary>
    public static double?[] Paces(QuotaSubscriptionDisplay row) =>
        row.RowWindows.Select(m => m.ExpectedPercent(row.Mode) / 100).ToArray();
}
