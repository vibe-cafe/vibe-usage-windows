using VibeUsage.Display;
using Xunit;

namespace VibeUsage.Display.Tests;

public class ClassicUsageTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 15, 42, 0, TimeSpan.Zero);

    [Fact]
    public void QuotaPercentDistinguishesNearExhaustionAndKeepsBreakdownsInUsage()
    {
        var readings = new[] { 0, 0.36, 60, 99.49, 99.5, 99.7, 99.97, 100 };
        Assert.Equal(["0%", "0.4%", "60%", "99%", ">99%", ">99%", ">99%", "100%"],
            readings.Select(u => ClassicQuota.PercentText(u, QuotaDisplayMode.Used)));
        Assert.Equal(["100%", "100%", "40%", "0.5%", "0.5%", "0.3%", "<0.1%", "0%"],
            readings.Select(u => ClassicQuota.PercentText(u, QuotaDisplayMode.Remaining)));
        Assert.Equal("0.4%", ClassicQuota.BreakdownText(0.36, QuotaDisplayMode.Used));
        Assert.Equal("已使用 0.4%", ClassicQuota.BreakdownText(0.36, QuotaDisplayMode.Remaining));
    }

    [Fact]
    public void ClassicRowsAreTheMacsWithOpusSonnetAndExtraAfterTheWeek()
    {
        var week = new QuotaWindow(31, Now.AddDays(3), 7 * 86400);
        var claude = new QuotaSnapshot(Provider.ClaudeCode)
        {
            FiveHour = new(36, Now.AddHours(2), 5 * 3600),
            SevenDay = week,
            SevenDayOpus = week with { Utilization = 61 },
            SevenDaySonnet = week with { Utilization = 9 },
            // Claude's extra usage as the backend sends it: the on-demand meter the new panel draws as 「额外」.
            Meters = [new("on-demand", "额外", new(18))],
            // Named model rows stay off the classic card (maintainer decision).
            ModelScopedMeters = [new("Fable", "Fable", week)],
        };
        var rows = ClassicQuota.Meters(claude).ToArray();
        Assert.Equal(["5h", "7d", "Opus", "Sonnet", "额外"], rows.Select(m => m.Label));
        Assert.Equal([36d, 31, 61, 9, 18], rows.Select(m => m.Window.Utilization));

        var plain = claude with { SevenDayOpus = null, SevenDaySonnet = null, Meters = [] };
        Assert.Equal(["5h", "7d"], ClassicQuota.Meters(plain).Select(m => m.Label));
        // The Mac's own spend fields read the same: a row only when switched on with a limit.
        var spend = ClassicQuota.Meters(plain with { ExtraUsage = new(true, 18, 100) }).Last();
        Assert.Equal(("额外", 18d), (spend.Label, spend.Window.Utilization));
        Assert.Equal(2, ClassicQuota.Meters(plain with { ExtraUsage = new(false, 18, 100) }).Count());
        Assert.Equal(2, ClassicQuota.Meters(plain with { ExtraUsage = new(true, 18, 0) }).Count());

        // A provider's own meters still replace the typed rows, spend last (Cursor).
        var cursor = new QuotaSnapshot(Provider.Cursor)
        {
            Meters = [new("on-demand", "额外", new(12)), new("plan", "Month", new(40, Now.AddDays(20), 30 * 86400))],
        };
        Assert.Equal(["Month", "额外"], ClassicQuota.Meters(cursor).Select(m => m.Label));
        var kimi = new QuotaSnapshot(Provider.KimiCode) { Meters = [new("on-demand", "On-demand", new(10))] };
        Assert.Equal(["On-demand"], ClassicQuota.Meters(kimi).Select(m => m.Label));
    }

    [Theory]
    [InlineData("Pro", false, "不限额")]
    [InlineData("ProLite", false, "不限额")]
    [InlineData("Plus", true, "不限额")]
    [InlineData("Plus", false, "近 5 小时无活动")]
    [InlineData("Business", true, "不限额")]
    [InlineData("Business ProLite", false, "近 5 小时无活动")]
    [InlineData("Free", true, null)]
    [InlineData(null, true, null)]
    public void CodexWithoutAFiveHourWindowSaysWhy(string? plan, bool unenforced, string? expected)
    {
        var week = new QuotaWindow(31, Now.AddDays(3), 7 * 86400);
        var codex = new QuotaSnapshot(Provider.Codex) { SevenDay = week, PlanLabel = plan };
        Assert.Equal(expected, ClassicQuota.FiveHourPlaceholder(codex, unenforced));
        Assert.Null(ClassicQuota.FiveHourPlaceholder(codex with { FiveHour = new(36, Now.AddHours(2), 5 * 3600) }, unenforced));
        Assert.Null(ClassicQuota.FiveHourPlaceholder(codex with { Meters = [new("credits", "Credits", new(10))] }, unenforced));
        Assert.Null(ClassicQuota.FiveHourPlaceholder(new(Provider.ClaudeCode) { PlanLabel = plan }, unenforced));
    }

    [Fact]
    public void ModelSelectionUsesDisplayNameAndLeavesMatchingSessionsInTheChart()
    {
        var names = new UsageNames { Models = new Dictionary<string, string> { ["id1"] = "M", ["id2"] = "M" } };
        var bucket = new UsageBucket(Now, "tool", "id1", "work", 10, 2, 4, 1, 3, 5, 1) { Project = "one" };
        var rows = new[] { bucket, bucket with { Model = "id2" }, bucket with { Model = "other" }, bucket with { Project = "two" } };
        var session = new ClassicSession(Now, "work", "tool", "one", 180);
        var filters = new ClassicFilters();
        filters[ClassicDimension.Project].Add("one");
        filters[ClassicDimension.Model].Add("M");
        var figures = new ClassicUsage(rows, new[] { session, session with { Project = "two" } }, names, filters,
            UsageRange.Today, Now, TimeZoneInfo.Utc);
        Assert.Equal(new UsageAmount(36, 6, 8, 2), figures.Total);
        Assert.Equal(180, figures.ActiveSeconds);
        Assert.Equal(figures.Total, figures.Bars.Last().Amount);
        Assert.Equal(180, figures.Bars.Last().Seconds);
        Assert.Equal("M", Assert.Single(figures.Slices(ClassicDimension.Model)).Label);
    }

    [Fact]
    public void LeadingPartialHourAndDailyCustomRangeMatchFrozenPanel()
    {
        var bucket = new UsageBucket(Now.AddHours(-24), "t", "m", "h", 1);
        var rows = new[] { bucket };
        var filters = new ClassicFilters();
        ClassicUsage For(UsageRange range) => new(rows, Array.Empty<ClassicSession>(), null, filters, range, Now, TimeZoneInfo.Utc);
        var rolling = For(new UsageRange(Period.RollingDay));
        Assert.Equal(25, rolling.Bars.Count);
        Assert.Equal(1, rolling.Bars[0].Amount.TotalTokens);
        Assert.Equal(0, For(UsageRange.Today).Total.TotalTokens);
        Assert.Equal(rolling.Total, ClassicUsage.UnfilteredTotal(rows, new(Period.RollingDay), Now, TimeZoneInfo.Utc));
        var day = DateOnly.FromDateTime(bucket.BucketStart.DateTime);
        var custom = For(new UsageRange(day, day));
        Assert.False(custom.Hourly);
        Assert.Single(custom.Bars);
    }

    [Fact]
    public void CostToggleKeepsSixLargestTokenSlicesAndCombinesRemainingProjects()
    {
        var rows = Enumerable.Range(1, 8).Select(i => new UsageBucket(Now, "", "", "", i, EstimatedCost: 9 - i)
            { Project = i == 8 ? "" : i.ToString() }).ToArray();
        var data = new ClassicUsage(rows, Array.Empty<ClassicSession>(), null, new(), UsageRange.Today, Now, TimeZoneInfo.Utc);
        var slices = data.Slices(ClassicDimension.Project);
        Assert.Equal(7, slices.Count);
        Assert.Equal("未知", slices[0].Label);
        Assert.Equal(new ClassicSlice("其他", new UsageAmount(3, 0, 0, 15)), slices[^1]);
    }

    [Fact]
    public void ClassicUnitsAndQuotaEmptyReasonsKeepTheLegacyCopy()
    {
        Assert.Equal("4,500", ClassicUsage.Tokens(4500));
        Assert.Equal("4.5千", ClassicUsage.Tokens(4500, true));
        Assert.Equal("1千万", ClassicUsage.Tokens(9_995_000, true));
        Assert.Equal("1m", ClassicUsage.Duration(12));
        var quota = new QuotaSnapshot(Provider.Codex, QuotaStatus.NoData) { EmptyReason = EmptyReason.LimitReached };
        Assert.Equal("额度已用满 · 等待重置", ClassicQuota.Status(quota, "Codex", false, true, ZCodeRegion.BigModel, null));
        Assert.Equal("正在读取订阅配额…", ClassicQuota.Status(quota, "Codex", true, true, ZCodeRegion.BigModel, null));
        quota = quota with { EmptyReason = EmptyReason.NoWindow, LiveFailure = Failure.ProxyNotDetected };
        Assert.Equal("没有生效的额度窗口", ClassicQuota.Status(quota, "Codex", false, true, ZCodeRegion.BigModel, null));
    }

    /// <summary>#210: the classic card names the system proxy, with and without numbers kept; a network failure keeps its own words.</summary>
    [Fact]
    public void TheClassicCardNamesAnUnreadableSystemProxy()
    {
        string Status(QuotaSnapshot q) => ClassicQuota.Status(q, "Codex", false, true, ZCodeRegion.BigModel, null);
        var paused = new QuotaSnapshot(Provider.Codex, QuotaStatus.NoData) { LiveFailure = Failure.ProxyUnresolved };
        Assert.Equal("系统代理没响应，已暂停读取", Status(paused));
        Assert.Null(ClassicQuota.Source(paused));
        Assert.Equal("来源：上次实时读取 · 系统代理没响应，已暂停读取",
            ClassicQuota.Source(paused with { Status = QuotaStatus.Ok, SevenDay = new(21), Source = QuotaSource.Live }));
        Assert.Equal("连接失败", Status(paused with { Status = QuotaStatus.RetryableError, LiveFailure = Failure.EndpointUnreachable }));
    }
}
