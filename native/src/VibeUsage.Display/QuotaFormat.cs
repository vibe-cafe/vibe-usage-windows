using System.Globalization;

namespace VibeUsage.Display;

public sealed record DisplayLine(string Label, string Value);

public enum QuotaDisplayMode { Used, Remaining }

public static class QuotaDisplayModes
{
    public static string Title(this QuotaDisplayMode mode) => mode == QuotaDisplayMode.Remaining ? "剩余" : "已用";

    public static double Percent(this QuotaDisplayMode mode, double used) =>
        mode == QuotaDisplayMode.Remaining ? Math.Clamp(100 - used, 0, 100) : used;
}

public static class QuotaFormat
{
    /// <summary>「刚刚」, 「26 分钟前」, 「3 小时前」, 「2 天前」 (Mac <c>Formatters.formatRelativeTime</c>).</summary>
    public static string Ago(DateTimeOffset date, DateTimeOffset now)
    {
        var seconds = (now - date).TotalSeconds;
        if (seconds < 60) return "刚刚";
        if (seconds < 3600) return $"{(int)(seconds / 60)} 分钟前";
        if (seconds < 86400) return $"{(int)(seconds / 3600)} 小时前";
        return $"{(int)(seconds / 86400)} 天前";
    }

    internal static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);

    /// <summary>
    /// A quota percent without its sign (Mac <c>ModernQuotaFormat.percent</c>):
    /// 「<1」 and 「>99」 keep a nearly used-up allowance apart from one that is.
    /// </summary>
    public static string Percent(double value, QuotaDisplayMode mode)
    {
        if (value is > 0 and < 1) return "<1";
        if (mode == QuotaDisplayMode.Used && value is >= 99.5 and < 100) return ">99";
        return Round(value).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>「30 分钟」, 「3 小时」, 「2 天」.</summary>
    public static string Roughly(double seconds)
    {
        if (seconds < 3600) return $"{Math.Max(1, Round(seconds / 60))} 分钟";
        var hours = Round(seconds / 3600);
        return hours < 24 ? $"{hours} 小时" : $"{Math.Max(1, Round(seconds / 86400))} 天";
    }

    /// <summary>「21:21 重置」 within a day, 「4 天后重置」 after; a used-up allowance 「恢复」s (Mac <c>ModernQuotaRow.resetText</c>).</summary>
    public static string? ResetText(QuotaPanelMeter m, bool usedUp, TimeZoneInfo zone)
    {
        if (m.SecondsLeft is not double left || m.ResetsAt is not { } at) return null;
        string verb = usedUp ? "恢复" : "重置";
        if (left < 86400) return TimeZoneInfo.ConvertTime(at, zone).ToString("HH:mm", CultureInfo.InvariantCulture) + " " + verb;
        return $"{Math.Max(1, Round(left / 86400))} 天后{verb}";
    }

    /// <summary>An allowance's own split, always as used (「自家模型 已用 40%」), only while it is running.</summary>
    public static IReadOnlyList<string> BreakdownLines(QuotaPanelMeter m) => m.UsedPercent == null ? []
        : m.Breakdown.Select(p => $"{p.Label} 已用 {ClassicQuota.PercentText(p.Utilization, QuotaDisplayMode.Used)}").ToArray();
}
