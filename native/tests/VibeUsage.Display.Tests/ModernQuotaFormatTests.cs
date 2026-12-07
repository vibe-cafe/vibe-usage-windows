using static VibeUsage.Display.Tests.QuotaPanelDisplayTests;

namespace VibeUsage.Display.Tests;

public class ModernQuotaFormatTests
{
    private static QuotaPanelMeter Meter(QuotaWindow w, string label = "7d", params MeterPart[] split) =>
        Card(new(Provider.Cursor) { Meters = [new("plan", label, w, split)] }).Rows[0];

    [Fact]
    public void aSliverLeftIsNeverWrittenAsZero()
    {
        Assert.Equal(["0", "<1", "<1", "1", "12", "100"], new[] { 0, 0.4, 0.99, 1, 12.4, 99.6 }
            .Select(v => QuotaFormat.Percent(v, QuotaDisplayMode.Remaining)));
        Assert.Equal(["99", ">99", ">99", "100"], new[] { 99.49, 99.5, 99.99, 100 }
            .Select(v => QuotaFormat.Percent(v, QuotaDisplayMode.Used)));
    }

    [Fact]
    public void onlyTheRowShortensAntigravityAndOpenCodeGo()
    {
        Assert.Equal("Antigravity", Provider.Antigravity.RowName());
        Assert.Equal("Antigravity / AGY", Provider.Antigravity.DisplayName());
        Assert.Equal("OpenCode", Provider.OpenCodeGo.RowName());
        Assert.Equal("OpenCode Go", Provider.OpenCodeGo.DisplayName());
        foreach (var p in Enum.GetValues<Provider>().Where(p => p is not (Provider.Antigravity or Provider.OpenCodeGo)))
            Assert.Equal(p.DisplayName(), p.RowName());
    }

    [Fact]
    public void forecastsReadAsTheDesignWritesThem()
    {
        foreach (var (sec, text) in new[] { (1800d, "30 分钟"), (20, "1 分钟"), (10800, "3 小时"), (23.7 * 3600, "1 天"), (46 * 3600, "2 天") })
            Assert.Equal(text, QuotaFormat.Roughly(sec));
    }

    [Fact]
    public void resetIsAClockTimeWithinADayAndDaysAfterThat()
    {
        Assert.Equal(Now.AddHours(2).UtcDateTime.ToString("HH:mm") + " 重置", QuotaFormat.ResetText(Meter(new(50, Now.AddHours(2))), false, TimeZoneInfo.Utc));
        Assert.Equal(Now.AddHours(2).UtcDateTime.ToString("HH:mm") + " 恢复", QuotaFormat.ResetText(Meter(new(100, Now.AddHours(2))), true, TimeZoneInfo.Utc));
        Assert.Equal("4 天后重置", QuotaFormat.ResetText(Meter(new(50, Now.AddHours(89))), false, TimeZoneInfo.Utc));
        Assert.Equal("1 天后重置", QuotaFormat.ResetText(Meter(new(50, Now.AddHours(25))), false, TimeZoneInfo.Utc));
        Assert.Null(QuotaFormat.ResetText(Meter(new(50)), false, TimeZoneInfo.Utc));
    }

    [Fact]
    public void aSplitReadsAsUsedAndOnlyWhileTheAllowanceRuns()
    {
        MeterPart[] split = [new("自家模型", 40), new("第三方模型", 0.4)];
        Assert.Equal(["自家模型 已用 40%", "第三方模型 已用 0.4%"], QuotaFormat.BreakdownLines(Meter(new(60, Now.AddDays(9)), "Month", split)));
        var expired = Meter(new(48, Now), "Month", split);
        Assert.Empty(QuotaFormat.BreakdownLines(expired));
        Assert.Equal("已重置，等下次读取", expired.Message);
    }

    [Fact]
    public void narratorReadsNamePlanBarsResetsAndWhyItNeedsALook()
    {
        var codex = Card(new(Provider.Codex)
        {
            PlanLabel = "Plus",
            FiveHour = Window(12, 5, 29),
            SevenDay = Window(79, 168, 53),
        });
        string hhmm = codex.RowWindows[0].ResetsAt!.Value.UtcDateTime.ToString("HH:mm");
        Assert.Equal($"Codex，Plus，5h 已用 88%，{hhmm} 重置，7d 已用 21%，4 天后重置，需要留意", codex.AccessibilityLabel(TimeZoneInfo.Utc));
        var cursor = Card(new(Provider.Cursor)
        {
            Meters = [new("plan", "Month", Window(40, 720, 42), new MeterPart("自家模型", 40)), new("on-demand", "On-demand", new(12), new MeterPart("x", 5))],
        });
        Assert.Equal("Cursor，mo 已用 60%，13 天后重置，其中 自家模型 已用 40%，额外，其中 x 已用 5%", cursor.AccessibilityLabel(TimeZoneInfo.Utc));
        var failed = Card(new(Provider.Cursor, QuotaStatus.RetryableError) { LiveFailure = Failure.EndpointTimedOut, PlanLabel = "Pro" });
        Assert.Equal("Cursor，Pro，暂时读不到额度，读取超时", failed.AccessibilityLabel(TimeZoneInfo.Utc));
        var paused = Card(new(Provider.Codex) { SevenDay = Window(79, 168, 53), Source = QuotaSource.Cache, LiveFailure = Failure.EgressRegionUnsupported, EgressRegion = "CN" });
        Assert.Equal("Codex，7d 已用 21%，4 天后重置，网络出口在中国大陆，已暂停读取，来源：缓存", paused.AccessibilityLabel(TimeZoneInfo.Utc));
    }
}
