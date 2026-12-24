namespace VibeUsage.Display;

public static class ClassicQuota
{
    public static string PercentText(double used, QuotaDisplayMode mode)
    {
        double value = mode.Percent(used);
        if (value <= 0) return "0%";
        if (value < 0.05) return mode == QuotaDisplayMode.Remaining ? "<0.1%" : "0%";
        if (value < 1) return value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "%";
        if (mode == QuotaDisplayMode.Used && value is >= 99.5 and < 100) return ">99%";
        return $"{QuotaFormat.Round(value)}%";
    }

    public static string BreakdownText(double used, QuotaDisplayMode mode) =>
        (mode == QuotaDisplayMode.Remaining ? "已使用 " : "") + PercentText(used, QuotaDisplayMode.Used);

    /// <summary>
    /// The Mac classic card's rows (<c>RateLimitCardView.allRows</c>): a provider's own meters, or
    /// 5h, 7d, Opus, Sonnet and 「额外」. Pay-as-you-go spend (Claude's extra usage, which reaches
    /// Windows as an on-demand meter) is no plan window, so on its own it keeps the typed rows.
    /// </summary>
    public static IEnumerable<QuotaMeter> Meters(QuotaSnapshot s)
    {
        if (s.Meters.Any(m => m.Id != "on-demand"))
        {
            foreach (var (meter, duration) in s.Meters.Select(QuotaPanelMeter.Canonical).OrderBy(p => p.Duration ?? double.PositiveInfinity))
                yield return meter.Label != "Month" && meter.Window.WindowSeconds == null
                    ? meter with { Window = meter.Window with { WindowSeconds = duration } } : meter;
            yield break;
        }
        if (s.FiveHour != null) yield return new("5h", "5h", s.FiveHour);
        if (s.SevenDay != null) yield return new("7d", "7d", s.SevenDay);
        if (s.SevenDayOpus != null) yield return new("opus", "Opus", s.SevenDayOpus);
        if (s.SevenDaySonnet != null) yield return new("sonnet", "Sonnet", s.SevenDaySonnet);
        foreach (var spend in s.Meters) yield return spend;
        if (s.ExtraUsage is { IsEnabled: true, Limit: > 0 } extra)
            yield return new("extra", "额外", new(extra.Spend / extra.Limit * 100));
    }

    public static string? FiveHourPlaceholder(QuotaSnapshot s, bool unenforced)
    {
        if (s.Provider != Provider.Codex || s.FiveHour != null || s.Meters.Count > 0) return null;
        return s.PlanLabel?.ToLowerInvariant() switch {
            "pro" or "prolite" => "不限额",
            "business" or "business prolite" or "plus" => unenforced ? "不限额" : "近 5 小时无活动",
            _ => null };
    }

    public static string Status(QuotaSnapshot s, string name, bool refreshing, bool detected, ZCodeRegion region, string? rawError)
    {
        if (s.Status == QuotaStatus.Error) return rawError ?? "";
        if (s.Status == QuotaStatus.Disabled) return "订阅配额未启用";
        if (s.Status == QuotaStatus.Unauthorized) return QuotaReading.AuthorizationText(s, region);
        if (s.Status == QuotaStatus.RetryableError) return QuotaReading.FailureText(s) ?? "暂时读不到额度";
        if (refreshing) return "正在读取订阅配额…";
        if (s.SignIn is { } login) return login == CursorSignIn.Required ? "需要登录 Cursor" : "Cursor 登录已失效";
        if (s.EmptyReason == EmptyReason.LimitReached) return "额度已用满 · 等待重置";
        if (s.EmptyReason == EmptyReason.NotEntitled) return "未订阅 " + name;
        if (s.EmptyReason != null) return QuotaReading.Resolve(s with { LiveFailure = null }, false, detected, region).Title!;
        if (QuotaReading.FailureText(s) is { } failure) return failure;
        if (s.Source == QuotaSource.DesktopRecord) return "桌面额度记录缺失、过期或账号不明确";
        return QuotaReading.Resolve(s, false, detected, region).Title ?? "尚未读取";
    }

    /// <summary>
    /// The line under the rows. Claude Desktop's record describes itself, unless it stands in for a live
    /// read that failed: then why, as for any kept numbers.
    /// </summary>
    public static string? Source(QuotaSnapshot s) => s switch {
        { Source: QuotaSource.DesktopRecord, SourceLabel: { } label } when s.Status != QuotaStatus.Ok || s.LiveFailure == null => label,
        { Status: QuotaStatus.RetryableError } => "来源：" + (s.Source switch {
            QuotaSource.DesktopRecord => "Claude 桌面端记录", QuotaSource.LocalLog => "本地日志", QuotaSource.Cache => "缓存", _ => "实时读取" }),
        { Status: QuotaStatus.Ok } => QuotaReading.SourceNote(s), _ => null };

    /// <summary>The hover line naming whose numbers a card shows, only when that could be mistaken (<see cref="QuotaReading.Account"/>).</summary>
    public static string? AccountNote(QuotaSnapshot s) => QuotaReading.Account(s) is { } account ? "来源：" + account : null;
}
