using System.Globalization;
using System.Text.RegularExpressions;

namespace VibeUsage.Display;

public enum NumberRole { Symbol, Integer, Fraction, Unit }
public sealed record NumberPart(string Text, NumberRole Role);

public static class RecentUsageNumber
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>The product's fixed display rate (Mac <c>Formatters.cnyPerUsd</c>).</summary>
    public const double CnyPerUsd = 7;

    /// <summary>
    /// Splits a formatted figure (「$44.5」「70.8M」「6551.2万」「&lt;0.1K」「3h 12m」「1,234」)
    /// into its pieces: the leading signs (「$」「&lt;$」「&lt;」), integers, decimals and
    /// units. With <paramref name="dropCents"/> (the details rings' centre) a cost of
    /// 100 or more loses its cents, rounded.
    /// </summary>
    public static IReadOnlyList<NumberPart> Parts(string formatted, bool dropCents = false)
    {
        if (!formatted.Any(char.IsAsciiDigit)) return [new(formatted, NumberRole.Integer)];
        var parts = new List<NumberPart>();
        foreach (Match match in Regex.Matches(formatted, @"[0-9][0-9,]*|\.[0-9]+|[^0-9. ]+"))
        {
            string value = match.Value;
            if (char.IsAsciiDigit(value[0])) parts.Add(new(value, NumberRole.Integer));
            else if (value[0] == '.') parts.Add(new(value[1..], NumberRole.Fraction));
            else parts.Add(new(value, parts.Count == 0 ? NumberRole.Symbol : NumberRole.Unit));
        }
        int i = parts.FindIndex(p => p.Role == NumberRole.Integer);
        if (dropCents && i >= 0 && i + 1 < parts.Count && parts[i + 1].Role == NumberRole.Fraction
            && long.TryParse(parts[i].Text, NumberStyles.None, Invariant, out var whole))
        {
            var fraction = parts[i + 1].Text;
            if (whole >= 100 || whole == 0 && fraction.All(c => c == '0'))
            {
                parts[i] = new((whole + (fraction[0] >= '5' ? 1 : 0)).ToString(Invariant), NumberRole.Integer);
                parts.RemoveAt(i + 1);
            }
        }
        return parts;
    }

    /// <summary>
    /// The curve's peak label and hover, and 详情's AI 工时: from an hour up in
    /// hours, at most one decimal and three significant digits (4.5h, 19.1h, 73h,
    /// 102h); under an hour still in minutes. Exact values: <see cref="ExactDuration"/>.
    /// </summary>
    public static string Duration(long seconds)
    {
        if (seconds < 3600) return ExactDuration(seconds);
        var hours = seconds / 3600.0;
        var text = hours >= 99.95 ? Math.Round(hours, MidpointRounding.AwayFromZero).ToString(Invariant) : hours.ToString("F1", Invariant);
        if (text.EndsWith(".0", StringComparison.Ordinal)) text = text[..^2];
        return text + "h";
    }

    /// <summary>Exact durations (the hover over 活跃): 「3h 12m」「19h 05m」「47h」「48m」, and 「0m」 for none.</summary>
    public static string ExactDuration(long seconds)
    {
        if (seconds <= 0) return "0m";
        if (seconds < 60) return $"{seconds}s";
        var minutes = seconds % 3600 / 60;
        var hours = seconds / 3600;
        if (hours == 0) return $"{minutes}m";
        return minutes == 0 ? $"{hours}h" : $"{hours}h {minutes:00}m";
    }

    public static string Cost(double usd, bool cny = false)
    {
        var amount = cny ? usd * CnyPerUsd : usd;
        return (cny ? "¥" : "$") + amount.ToString(amount is > 0 and < 0.01 ? "F4" : "F2", Invariant);
    }

    public static string Tokens(long count, bool chinese = false)
    {
        if (count < 0) return "—";
        if (count < (chinese ? 10000 : 1000)) return count.ToString(Invariant);
        // Round the count before choosing its unit so 999,950 reads 1M.
        var scale = (decimal)Math.Pow(10, Math.Floor(Math.Log10(count)) - 2);
        var rounded = Math.Round(count / scale, MidpointRounding.AwayFromZero) * scale;
        var (unit, suffix) = chinese
            ? rounded >= 100_000_000 ? (100_000_000, "亿") : (10_000, "万")
            : rounded switch { >= 1_000_000_000 => (1_000_000_000, "B"), >= 1_000_000 => (1_000_000, "M"), _ => (1000, "K") };
        return (rounded / unit).ToString("0.###", Invariant) + suffix;
    }

    // -- the four big numbers (Mac #257) -------------------------------------------------------
    // 近期消耗's four figures (费用, Token, 缓存, 活跃) always show one decimal,
    // rounded half up, whole numbers with .0. Only these four: the peak label,
    // the hovers, 详情's AI 工时 and the rings keep the formats above.

    /// <summary>
    /// 「$44.5」「$1027.0」「¥288.4」; nothing spent 「$0.0」, under 0.05 「&lt;$0.1」. Rounded in
    /// decimal (the double read to 15 significant digits, the yuan rate applied after), so binary
    /// noise from adding or converting (1.4499999999999997, 0.35 × 7) still rounds a midpoint up.
    /// The Mac nudges by one binary step instead, which misses sums a few steps short.
    /// </summary>
    public static string BigCost(double usd, bool cny = false)
    {
        var sign = cny ? "¥" : "$";
        if (!(usd > 0)) return sign + "0.0";
        var value = (decimal)usd * (cny ? (decimal)CnyPerUsd : 1);
        var tenths = (long)Math.Round(value * 10, MidpointRounding.AwayFromZero);
        return tenths == 0 ? "<" + sign + "0.1" : sign + TenthsText(tenths);
    }

    /// <summary>
    /// K, M, B (or 万, 亿) with one decimal: 「70.8M」「421.3M」「1.6B」「6551.2万」. Under a
    /// K (万) still in it (850 → 「0.9K」), under 0.05 of one 「&lt;0.1K」, 0 「0.0」. 1000.0 K
    /// moves up to M (999,950 → 「1.0M」), 9999.95 万 to 亿.
    /// </summary>
    public static string BigTokens(long tokens, bool chinese = false)
    {
        if (tokens <= 0) return "0.0";
        (long Factor, string Suffix)[] steps = chinese
            ? [(10_000, "万"), (100_000_000, "亿")]
            : [(1_000, "K"), (1_000_000, "M"), (1_000_000_000, "B")];
        long Tenths(int step) => (tokens * 10 + steps[step].Factor / 2) / steps[step].Factor;
        int step = Math.Max(0, Array.FindLastIndex(steps, s => tokens >= s.Factor));
        while (step + 1 < steps.Length && Tenths(step) >= 10 * steps[step + 1].Factor / steps[step].Factor) step++;
        var value = Tenths(step);
        return (value == 0 ? "<0.1" : TenthsText(value)) + steps[step].Suffix;
    }

    /// <summary>Always in hours: 「3.7h」「73.0h」, under an hour too (48 minutes 「0.8h」), under 3 minutes 「&lt;0.1h」, 0 「0.0h」.</summary>
    public static string BigDuration(long seconds)
    {
        if (seconds <= 0) return "0.0h";
        var tenths = (seconds * 10 + 1800) / 3600;
        return tenths == 0 ? "<0.1h" : TenthsText(tenths) + "h";
    }

    /// <summary>717113 → 「71711.3」. Whole tenths, so no binary rounding (0.85 stays 0.9).</summary>
    private static string TenthsText(long tenths) => $"{tenths / 10}.{tenths % 10}";
}

/// <summary>A number the card can animate: the four figures and 详情's AI 工时.</summary>
public enum RecentRow { Cost, Token, Cached, ActiveTime, WorkTime }

/// <summary>The figures of the card's four metrics and AI 工时, in the panel's current units.</summary>
/// <param name="Total">Null when the period's usage could not be read (「—」, never zero).</param>
/// <param name="Activity">Deduplicated active time and AI 工时 (the same read); null until the server has recorded any (「—」).</param>
public sealed record RecentUsageFigures(UsageAmount? Total, ActivityTime? Activity, UsagePanelState Units)
{
    /// <summary>The big number (one decimal, Mac #257).</summary>
    public string Text(Hero metric) => metric switch
    {
        Hero.Cost when Total is { } a => RecentUsageNumber.BigCost(a.Cost, Units.UsesCny),
        Hero.Token when Total is { } a => RecentUsageNumber.BigTokens(a.TotalTokens, Units.UsesChineseTokens),
        Hero.Cached when Total is { } a => RecentUsageNumber.BigTokens(a.Cached, Units.UsesChineseTokens),
        Hero.ActiveTime when Activity != null => RecentUsageNumber.BigDuration(Activity.ActiveSeconds),
        _ => "—"
    };

    /// <summary>AI 工时 follows 活跃's rule (「—」 without a recorded activity, 「0m」 for none).</summary>
    public string WorkTimeText => Activity != null ? RecentUsageNumber.Duration(Activity.WorkSeconds) : "—";

    /// <summary>The exact value shown when the pointer rests on the selected number (134p); 活跃 has its own.</summary>
    public string? ExactText(Hero metric) => metric switch
    {
        Hero.Cost when Total is { } a => (Units.UsesCny ? "¥" : "$") +
            (a.Cost * (Units.UsesCny ? RecentUsageNumber.CnyPerUsd : 1)).ToString("F4", CultureInfo.InvariantCulture),
        Hero.Token when Total is { } a => a.TotalTokens.ToString("N0", CultureInfo.InvariantCulture),
        Hero.Cached when Total is { } a => a.Cached.ToString("N0", CultureInfo.InvariantCulture),
        _ => null
    };

    /// <summary>The exact active time over 活跃 (「3h 12m」).</summary>
    public string? ExactActive => Activity != null ? RecentUsageNumber.ExactDuration(Activity.ActiveSeconds) : null;

    /// <summary>The other unit a click on the selected number switches to.</summary>
    public string? UnitHint(Hero metric) => metric switch
    {
        Hero.Cost => Units.UsesCny ? "点一下换成美元" : "点一下换成人民币",
        Hero.Token => Units.UsesChineseTokens ? "点一下换成 M、B" : "点一下换成万、亿",
        _ => null
    };

    /// <summary>The amount the number animates from and to.</summary>
    public double? Amount(Hero metric) => metric switch
    {
        Hero.Cost => Total?.Cost,
        Hero.Token => Total?.TotalTokens,
        Hero.Cached => Total?.Cached,
        _ => Activity?.ActiveSeconds,
    };

    public static RecentRow Row(Hero metric) => metric switch
    {
        Hero.Cost => RecentRow.Cost,
        Hero.Token => RecentRow.Token,
        Hero.Cached => RecentRow.Cached,
        _ => RecentRow.ActiveTime,
    };

    /// <summary>The name over each figure (Mac <c>RecentUsageMetric.rawValue</c>).</summary>
    public static string Label(Hero metric) => metric switch
    {
        Hero.Cost => "费用",
        Hero.Token => "Token",
        Hero.Cached => "缓存",
        _ => "活跃"
    };

    /// <summary>What Narrator reads (Mac <c>RecentUsageMetric.name</c>).</summary>
    public static string SpokenName(Hero metric) => metric switch
    {
        Hero.Cost => "预估费用",
        Hero.Token => "总 Token",
        Hero.Cached => "缓存 Token",
        _ => "活跃时长"
    };
}
