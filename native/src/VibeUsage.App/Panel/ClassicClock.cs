using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using VibeUsage.Display;

namespace VibeUsage.App.Panel;

/// <summary>
/// What the panel's 30 s clock changes on the classic panel (#161). The frozen
/// Tauri panel re-rendered through React, which changes the words in place;
/// these are the words and widths that move with the time, worked out here so
/// a tick sets them on the controls already drawn. Pure, so they are unit-tested.
/// </summary>
internal static class ClassicClock
{
    /// <summary>The footer's left words (Tauri <c>FooterBar</c>).</summary>
    public static string SyncText(bool configured, string status, string? message, DateTimeOffset? lastSuccess, DateTimeOffset now) =>
        !configured ? "本地配额可直接使用" : status == "syncing" ? "同步中..." : status == "error" ? message ?? "同步失败" :
        lastSuccess is { } last ? "上次同步: " + SyncLabel.Relative(last, now) : "就绪";

    /// <summary>How much of a window has passed, 0–100; null without its reset time and length.</summary>
    public static double? Elapsed(QuotaWindow window, DateTimeOffset now)
    {
        var left = (window.ResetsAt - now)?.TotalSeconds;
        if (!left.HasValue || window.WindowSeconds is not (> 0 and double seconds)) return null;
        return Math.Clamp(100 * (1 - Math.Max(0, left.Value) / seconds), 0, 100);
    }

    private static string ElapsedPercent(double n) =>
        // Always a point, as the frozen panel's toFixed: 「0.5%」, never 「0,5%」.
        n < .05 ? "0%" : (n < 1 ? n.ToString("F1", CultureInfo.InvariantCulture) : Math.Round(n, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture)) + "%";

    /// <summary>A meter's hover lines: the window, its use, time passed and left, the breakdown, and whose numbers they are (<see cref="ClassicQuota.AccountNote"/>).</summary>
    public static string Tip(QuotaMeter meter, QuotaDisplayMode mode, DateTimeOffset now, string? account = null)
    {
        var w = meter.Window;
        var quotaText = ClassicQuota.PercentText(w.Utilization, mode);
        var left = (w.ResetsAt - now)?.TotalSeconds;
        var remaining = left > 0 ? ClassicUsage.Duration(left.Value) : "已重置";
        var time = left != null ? "重置  剩余 " + remaining : "时间  未知";
        if (Elapsed(w, now) is double elapsed) time = $"时间  已过去 {ElapsedPercent(elapsed)} · 剩余 {remaining}";
        string heading = meter.Label switch { "5h" => "5 小时窗口", "7d" => "7 天窗口", "Month" => "月度窗口", _ => meter.Label };
        string quotaLabel = mode == QuotaDisplayMode.Used ? "已使用" : "剩余";
        var lines = new List<string> { heading, $"Token 用量  {quotaLabel} {quotaText}", time };
        lines.AddRange(meter.Breakdown.Select(p => p.Label + "  " + ClassicQuota.BreakdownText(p.Utilization, mode)));
        if (account != null) lines.Add(account);
        return string.Join("\n", lines);
    }

    /// <summary>
    /// The card a scroll of the classic quota strip leaves in front (Mac
    /// <c>selectTabAfterUserScroll</c>): at the right edge the last card, which the strip
    /// cannot bring to the leading edge; otherwise the card nearest the leading edge.
    /// <paramref name="scrollable"/> is how far the strip scrolls, <paramref name="step"/> a card and its gap.
    /// </summary>
    public static int FrontCard(double offset, double scrollable, int count, double step)
    {
        if (count <= 0) return -1;
        if (scrollable > 0 && offset >= scrollable - 0.5) return count - 1;
        return Math.Clamp((int)Math.Round(Math.Max(0, offset) / step), 0, count - 1);
    }

    /// <summary>
    /// The card in front after a drag on the classic strip let go at <paramref name="letGo"/>
    /// (the user's own scroll, before the strip snaps to a card): <see cref="FrontCard"/> there,
    /// or null when the strip never moved from <paramref name="start"/> (dragged against its
    /// end), which changes nothing.
    /// </summary>
    public static int? FrontAfterDrag(double start, double letGo, double scrollable, int count, double step) =>
        Math.Abs(letGo - start) < 0.5 ? null : FrontCard(letGo, scrollable, count, step);

    /// <summary>The card a drag let go at <paramref name="letGo"/> snaps to: the nearest card's leading edge.</summary>
    public static int SnapCard(double letGo, int count, double step) =>
        count <= 0 ? -1 : Math.Clamp((int)Math.Round(Math.Max(0, letGo) / step), 0, count - 1);

    /// <summary>
    /// What a classic quota card draws that only drawing it again can change: its title, its
    /// plan and reset credits, which meters it lists and whether each has an elapsed bar, its
    /// status words and notes. The reading spinner, the meters' figures, bars and hover lines
    /// and the record time are left out: equal across a reading, the card takes those in place
    /// (Mac's classic panel redraws only what changed), so a hover line that is up stays up.
    /// <paramref name="status"/> is the words a card that is not ok shows, null for an ok one.
    /// </summary>
    public static string CardShape(QuotaSnapshot q, string name, bool signIn, bool expanded, string? fiveHourPlaceholder, string? status, DateTimeOffset now)
    {
        var meters = q.Status == QuotaStatus.Ok ? ClassicQuota.Meters(q).ToArray() : Array.Empty<QuotaMeter>();
        var shown = meters.Take(expanded ? meters.Length : 3).Select(m => $"{m.Label}:{Elapsed(m.Window, now) != null}");
        bool recordTime = q.Status == QuotaStatus.Ok && q.Source == QuotaSource.DesktopRecord && q.DataAsOf != null;
        return string.Join("|", q.Provider, name, q.ResetCreditsCount, q.PlanLabel, q.Status, signIn, ClassicQuota.Source(q), recordTime,
            fiveHourPlaceholder, expanded, meters.Length, string.Join(",", shown), status);
    }

    /// <summary>
    /// What the usage part draws that the time moves: the hour or day slots
    /// (a new hour, the 24 hours sliding, a new day) and the totals that start
    /// at midnight. Equal across a tick, the part stays; different, the panel is
    /// drawn again, about once an hour at most.
    /// </summary>
    public static string UsageShape(ClassicUsage usage) =>
        $"{usage.Hourly}|{usage.Total.TotalTokens}|{usage.Total.Cost}|{usage.ActiveSeconds}|{usage.Bars.Count}|" +
        $"{usage.Bars.FirstOrDefault()?.Start.UtcTicks}|{usage.Bars.LastOrDefault()?.Start.UtcTicks}";
}
