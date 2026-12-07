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
    /// triangle, the reset times Narrator reads and the popover's lines): the
    /// rows and their order, each row's tile badge, bars or sentence, percents,
    /// way out and selection, 「其余 N 个」 and 「刷新额度」. Equal before and after
    /// a tick, the card's controls stay and only those parts move; different
    /// (a window passed its reset, a pace alert came or went), the card is drawn
    /// again, as for a new reading.
    /// </summary>
    /// <param name="foldOpen">The box under 「其余 N 个」 is drawn: its rows count like the others;
    /// folded, only which subscriptions it holds and its badge are drawn.</param>
    public static string Shape(QuotaPanelDisplay display, bool busy, bool foldOpen)
    {
        var s = new StringBuilder();
        s.Append(display.IsEmpty).Append('|').Append(display.Selectable).Append('|').Append(display.Selected)
            .Append('|').Append(display.IsRefreshing).Append('|').Append(busy).Append('|').Append(display.Overview.Gap).Append('|');
        foreach (var row in display.Overview.Rows) Row(s, row);
        if (display.Overview.Remainder is { } fold)
        {
            s.Append("fold ").Append(fold.BadgeAttention).Append(' ').Append(string.Join(",", fold.Providers)).Append('|');
            if (foldOpen)
                foreach (var row in fold.HiddenRows) Row(s, row);
        }
        return s.ToString();
    }

    private static void Row(StringBuilder s, QuotaSubscriptionDisplay row)
    {
        s.Append(row.Provider).Append(' ').Append(row.Mode).Append(' ').Append(row.ShowsSkeleton).Append(' ')
            .Append(row.Attention).Append(' ').Append(row.TileAttention).Append(' ').Append(row.KeepsStateBesideMeters).Append(' ')
            .Append(row.RecoveryLabel).Append(' ').Append(row.Recovery);
        // The sentence in the bars' place is drawn only without bars (QuotaCard.MeterContents);
        // with bars its words are the pace comment, which only the popover shows.
        if (row.RowWindows.Count == 0 && !row.ShowsSkeleton) s.Append(" \"").Append(row.EmptyRowMessage).Append('"').Append(row.StrongMessage);
        foreach (var m in row.RowWindows)
        {
            s.Append(" [").Append(m.Label).Append(' ')
                .Append(m.Percent(row.Mode) is double percent ? QuotaFormat.Percent(percent, row.Mode) : "-").Append(' ')
                .Append(m.ExpectedPercent(row.Mode).HasValue).Append(']');
        }
        s.Append('|');
    }

    /// <summary>Where each of the row's bars has its triangle (0–1 of the bar), in the order drawn; null without one.</summary>
    public static double?[] Paces(QuotaSubscriptionDisplay row) =>
        row.RowWindows.Select(m => m.ExpectedPercent(row.Mode) / 100).ToArray();
}
