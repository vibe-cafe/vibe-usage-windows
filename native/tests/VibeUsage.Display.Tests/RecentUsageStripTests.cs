using System.Drawing;
using static VibeUsage.Display.Tests.UsageDisplayRulesTests;

namespace VibeUsage.Display.Tests;

/// <summary>The four figures and the full-width curve (Mac RecentUsageDisplayTests, #257, #268, #270).</summary>
public class RecentUsageStripTests
{
    [Fact]
    public void bigNumbersAlwaysShowOneDecimal()
    {
        (double, string)[] costs =
        [
            (44.5, "$44.5"), (44.96, "$45.0"), (41.2037, "$41.2"), (1027, "$1027.0"), (71711.27, "$71711.3"),
            (0, "$0.0"), (0.03, "<$0.1"), (0.049, "<$0.1"), (0.05, "$0.1"), (0.37, "$0.4"), (99.96, "$100.0"),
        ];
        foreach (var (usd, text) in costs) Assert.Equal(text, RecentUsageNumber.BigCost(usd));
        (long, string)[] tokens =
        [
            (70812345, "70.8M"), (1634000000, "1.6B"), (1560000000, "1.6B"), (421300000, "421.3M"),
            (421000000, "421.0M"), (1234, "1.2K"), (850, "0.9K"), (50, "0.1K"), (49, "<0.1K"), (1, "<0.1K"),
            (0, "0.0"), (999949, "999.9K"), (999950, "1.0M"), (999960, "1.0M"), (999949999, "999.9M"),
            (999950000, "1.0B"), (12345678901, "12.3B"),
        ];
        foreach (var (count, text) in tokens) Assert.Equal(text, RecentUsageNumber.BigTokens(count));
        (long, string)[] durations =
        [
            (0, "0.0h"), (90, "<0.1h"), (179, "<0.1h"), (180, "0.1h"), (540, "0.2h"), (2880, "0.8h"),
            (3598, "1.0h"), (11520, "3.2h"), (68700, "19.1h"), (262860, "73.0h"), (1010000, "280.6h"),
        ];
        foreach (var (seconds, text) in durations) Assert.Equal(text, RecentUsageNumber.BigDuration(seconds));

        // The other units: the yuan sign as drawn, 万 and 亿.
        Assert.Equal("¥288.4", RecentUsageNumber.BigCost(41.2037, cny: true));
        Assert.Equal("¥501978.9", RecentUsageNumber.BigCost(71711.27, cny: true));
        Assert.Equal("<¥0.1", RecentUsageNumber.BigCost(0.005, cny: true));
        (long, string)[] chinese =
        [
            (65512345, "6551.2万"), (8500, "0.9万"), (499, "<0.1万"), (0, "0.0"),
            (99994999, "9999.5万"), (99999500, "1.0亿"), (1634000000, "16.3亿"),
        ];
        foreach (var (count, text) in chinese) Assert.Equal(text, RecentUsageNumber.BigTokens(count, chinese: true));

        // The cache figure follows Token; a failed read is 「—」.
        var units = new UsagePanelState();
        Assert.Equal(RecentUsageNumber.BigTokens(1000), new RecentUsageFigures(new(0, 0, 1000, 1), null, units).Text(Hero.Cached));
        Assert.Equal("—", new RecentUsageFigures(null, null, units).Text(Hero.Cached));
    }

    [Theory]
    [InlineData(new[] { 0.35 }, true, "¥2.5", "¥2.4500")]
    [InlineData(new[] { 1.15 }, true, "¥8.1", "¥8.0500")]
    [InlineData(new[] { 0.35, 0.35, 0.35 }, false, "$1.1", "$1.0500")]
    [InlineData(new[] { 0.005, 0.045 }, false, "$0.1", "$0.0500")]
    public void bigCostRoundsHalfUpAfterAddingBucketsAndConvertingCurrency(double[] costs, bool cny, string big, string hover)
    {
        var units = new UsagePanelState();
        if (cny) units.ToggleHeroUnit();
        var snapshot = Snap(costs.Select(c => B("2026-11-27T02:00Z", cost: c)), new(Period.SevenDays));
        var figures = new RecentUsageFigures(snapshot.Total, null, units);
        Assert.Equal(big, figures.Text(Hero.Cost));
        Assert.Equal(hover, figures.ExactText(Hero.Cost));
    }

    [Fact]
    public void wholeTenthsJustUnderTheHalfStayDown()
    {
        Assert.Equal("<$0.1", RecentUsageNumber.BigCost(0.04999));
        Assert.Equal("$1.0", RecentUsageNumber.BigCost(1.04999));
        Assert.Equal("¥2.4", RecentUsageNumber.BigCost(2.44999 / RecentUsageNumber.CnyPerUsd, cny: true));
    }

    /// <summary>
    /// $1.45 in four buckets: added in binary, one order gives 1.4499999999999997 and another
    /// 1.45. The card must read $1.5 either way (the total adds up in decimal, the rounding is decimal).
    /// </summary>
    [Fact]
    public void aMidpointTotalRoundsUpInEveryOrder()
    {
        double[] costs = [0.50, 0.42, 0.41, 0.12];
        Assert.NotEqual(costs.Sum(), costs.Reverse().Sum());
        foreach (var order in new[] { costs, costs.Reverse().ToArray(), [0.42, 0.12, 0.50, 0.41] })
        {
            var snapshot = Snap(order.Select((c, i) => B($"2026-11-27T0{i}:00Z", cost: c)), new(Period.RollingDay));
            var figures = new RecentUsageFigures(snapshot.Total, null, new());
            Assert.Equal("$1.5", figures.Text(Hero.Cost));
            Assert.Equal("$1.4500", figures.ExactText(Hero.Cost));
        }
        Assert.Equal("$1.5", RecentUsageNumber.BigCost(0.50 + 0.42 + 0.41 + 0.12));
        Assert.Equal("$1.5", RecentUsageNumber.BigCost(0.12 + 0.41 + 0.42 + 0.50));
    }

    [Fact]
    public void eachFigureDimsForItsOwnEmptinessWhateverTheCurve()
    {
        var used = Snap([B("2026-11-27T02:00Z", input: 5000, cost: 3)], new(Period.SevenDays));
        var start = used.ActivityGrid.Slots[0].Start;
        var idle = new ActivityReport(new(0, 0, null), [], D("2026-01-01T00:00Z"), start, false, Zone);
        var busy = new ActivityReport(new(5400, 7560, 1.4), [new(D("2026-11-26T16:00Z"), 5400, 7560)], D("2026-01-01T00:00Z"), start, false, Zone);
        bool[] Dimmed(UsageDisplaySnapshot? snapshot, ActivityReport? report) =>
            Enum.GetValues<Hero>().Select(m => RecentUsageStrip.Muted(m, RecentUsageStrip.UsageEmpty(snapshot), RecentUsageStrip.ActiveEmpty(report))).ToArray();

        // Usage but no active time: only 0.0h dims, also with 活跃 as the curve (whose plot says 暂无数据).
        Assert.True(new RecentUsageChart(used, Hero.ActiveTime, new(), idle).IsEmpty);
        Assert.Equal([false, false, false, true], Dimmed(used, idle));
        // A period without usage or active time: all four dim.
        var none = Snap([], new(Period.SevenDays));
        Assert.Equal([true, true, true, true], Dimmed(none, idle));
        // A model filter leaves no usage but active time (not narrowed by model): the same three dim on every curve.
        var filtered = new UsageDisplaySnapshot([B("2026-11-27T02:00Z", cost: 3)], new(Period.SevenDays), Now, Zone, new(models: ["Other"]));
        Assert.True(new RecentUsageChart(filtered, Hero.Cost, new(), busy).IsEmpty);
        Assert.False(new RecentUsageChart(filtered, Hero.ActiveTime, new(), busy).IsEmpty);
        Assert.Equal([true, true, true, false], Dimmed(filtered, busy));
        // A read that brought nothing; active time still loading is not empty.
        Assert.Equal([true, true, true, false], Dimmed(null, null));
    }

    [Fact]
    public void bigNumberPartsKeepTheDecimalAndTheLessThanSign()
    {
        Assert.Equal([new("$", NumberRole.Symbol), new("1027", NumberRole.Integer), new("0", NumberRole.Fraction)], RecentUsageNumber.Parts("$1027.0"));
        Assert.Equal([new("<$", NumberRole.Symbol), new("0", NumberRole.Integer), new("1", NumberRole.Fraction)], RecentUsageNumber.Parts("<$0.1"));
        Assert.Equal([new("<", NumberRole.Symbol), new("0", NumberRole.Integer), new("1", NumberRole.Fraction), new("K", NumberRole.Unit)],
            RecentUsageNumber.Parts("<0.1K"));
        Assert.Equal([new("6551", NumberRole.Integer), new("2", NumberRole.Fraction), new("万", NumberRole.Unit)], RecentUsageNumber.Parts("6551.2万"));
        Assert.Equal([new("0", NumberRole.Integer), new("0", NumberRole.Fraction)], RecentUsageNumber.Parts("0.0"));
        Assert.Equal([new("3", NumberRole.Integer), new("2", NumberRole.Fraction), new("h", NumberRole.Unit)], RecentUsageNumber.Parts("3.2h"));
    }

    /// <summary>The four share one size: 30 while the longest fits its column, otherwise all four step down together (never below 20).</summary>
    [Fact]
    public void theStripShrinksAllFourWhenTheLongestDoesNotFit()
    {
        Assert.Equal(30, RecentUsageStrip.Size(["$44.5", "70.8M", "67.5M", "3.7h"]));
        Assert.Equal(30, RecentUsageStrip.Size(["<$0.1", "<0.1K", "999.9K", "<0.1h"]));
        Assert.Equal(27, RecentUsageStrip.Size(["$1027.0", "1.6B", "1.6B", "73.0h"]));
        Assert.Equal(23, RecentUsageStrip.Size(["$71711.3", "65.5M", "62.2M", "—"]));
        Assert.Equal(20, RecentUsageStrip.Size(["¥501978.9", "16.3亿", "15.6亿", "73.0h"]));
        // A number still loading leaves the others' size alone.
        Assert.Equal(30, RecentUsageStrip.Size(["$44.5", "70.8M", "67.5M", null]));
        foreach (var text in new[] { "$1027.0", "$71711.3", "¥501978.9", "6551.2万" })
        {
            var size = RecentUsageStrip.Size([text, "1.0K", "1.0K", "1.0h"]);
            Assert.True(RecentUsageStrip.NumberWidth(RecentUsageNumber.Parts(text), size) <= RecentUsageStrip.ColumnWidth, text);
        }
    }

    [Fact]
    public void theStripSplitsTheTextWidthIntoQuarters()
    {
        Assert.Equal((464d, 116d, 100d), (RecentUsageStrip.Width, RecentUsageStrip.ColumnStep, RecentUsageStrip.ColumnWidth));
        Assert.Equal([0d, 116, 232, 348], Enum.GetValues<Hero>().Select(RecentUsageStrip.ColumnX));
        Assert.Equal(RecentUsageStrip.Width, Enum.GetValues<Hero>().Sum(RecentUsageStrip.CellWidth) + 3 * RecentUsageStrip.Gap);
        Assert.Equal(209.5, RecentUsageStrip.BodyHeight);
        Assert.Equal((18d, 11d, 12d), (RecentUsageStrip.UnitSize(30), RecentUsageStrip.UnitSize(18), RecentUsageStrip.UnitSize(20)));
    }

    [Theory]
    [InlineData(Hero.Cost)]
    [InlineData(Hero.Token)]
    [InlineData(Hero.Cached)]
    [InlineData(Hero.ActiveTime)]
    public void figureHoverCoversOrClearsTheMovingPeakLabel(Hero metric)
    {
        const float width = (float)RecentUsageStrip.Width;
        RectangleF Hover(float pillWidth, RectangleF label = default) => RecentUsageStrip.FigureHover(metric, new(pillWidth, 27), label);
        if (metric == Hero.ActiveTime)
        {
            Assert.Equal(3 * 116 - 44, Hover(100).Left);
            Assert.Equal(width, Hover(150).Right);
        }
        else Assert.Equal(Math.Max(0, (int)metric * 116 - 2), Hover(80).Left);
        Assert.Equal(-6, Hover(80).Top);

        for (double x = 0; x <= 1; x += 0.025)
        {
            foreach (float labelWidth in new float[] { 20, 48, 90 })
            {
                var label = PanelLayout.PeakLabel(x, width, labelWidth);
                var padded = PanelLayout.PaddedPeakLabel(label);
                var inside = RectangleF.Intersect(padded, new(0, padded.Top, width, padded.Height));
                foreach (float pillWidth in new float[] { 75, 100, 136, 175, 300 })
                {
                    var frame = Hover(pillWidth, label);
                    Assert.True(frame.Left >= 0 && frame.Right <= width);
                    Assert.True(!frame.IntersectsWith(padded) || frame.Contains(inside), $"{metric} x={x} label={labelWidth} pill={pillWidth}");
                }
            }
        }
    }

    [Fact]
    public void peakLabelCentersOnThePeakAndSnapsToTheTextEdges()
    {
        const float width = 464;
        foreach (float labelWidth in new float[] { 22, 48 })
        {
            RectangleF Label(float x) => PanelLayout.PeakLabel(x / width, width, labelWidth);
            foreach (float x in new[] { 80, width / 2, 345 })
            {
                Assert.Equal(x, Label(x).Left + Label(x).Width / 2, 3);
                Assert.True(Label(x).Bottom < PanelLayout.PeakY);
            }
            foreach (float inset in new[] { 0, labelWidth / 2 + 15 })
            {
                Assert.Equal(0, Label(inset).Left);
                Assert.Equal(width, Label(width - inset).Right, 3);
            }
        }
    }

    [Theory]
    [InlineData(Hero.Cost)]
    [InlineData(Hero.Cached)]
    public void zeroFeeAndCacheHaveNoPeakLabelAndKeepTheirTimeTicks(Hero metric)
    {
        var snapshot = Snap([B("2026-11-27T07:00Z", input: 120)], new(Period.SevenDays));
        var chart = new RecentUsageChart(snapshot, metric, new());
        Assert.False(chart.IsEmpty);
        Assert.True(chart.Curve.Count > 0 && chart.Curve.All(p => p.Value == 0));
        Assert.Null(chart.PeakX);
        Assert.NotEmpty(chart.Ticks);
    }

    [Fact]
    public void curveHoversClearThePeakAtItsCurrentPosition()
    {
        const float width = 464;
        var line = new SizeF(104, 22);
        var table = new SizeF(112, 86);
        foreach (var peakX in new[] { 0.25, 0.5, 0.72 })
        {
            var label = PanelLayout.PeakLabel(peakX, width, 42);
            float mid = label.Left + label.Width / 2, pointY = 35;
            Assert.Equal(pointY + 10, PanelLayout.LineTooltip(new(mid, pointY), line, width, label).Y);
            // At the peak, either side table would clip a 42 DIP label at its usual 14 DIP gap.
            var origin = PanelLayout.TableTooltip(mid, table, width, label);
            Assert.False(new RectangleF(origin, table).IntersectsWith(label));
            float far = peakX < 0.5 ? width : 0;
            Assert.Equal(-4, PanelLayout.TableTooltip(far, table, width, label).Y);
        }
        // A 24 DIP label stops 2 DIP short of the table on either side of its point.
        foreach (var x in new[] { 0.25, 0.75 })
        {
            var label = PanelLayout.PeakLabel(x, width, 24);
            Assert.Equal(label.Bottom + 4, PanelLayout.TableTooltip(label.Left + label.Width / 2, table, width, label).Y);
        }
        // With no label drawn, only the top edge counts.
        Assert.Equal(-4, PanelLayout.TableTooltip(100, table, width, RectangleF.Empty).Y);
        float y = PanelLayout.CurveY(60, 67, 128);
        Assert.Equal(y - 32, PanelLayout.LineTooltip(new(25, y), line, 304, RectangleF.Empty).Y);
    }

    [Fact]
    public void aPeakAtTheLeftEdgeNamesItsPosition()
    {
        var s = Snap([B("2026-11-26T16:00Z", cost: 134), B("2026-11-27T07:00Z", cost: 39)]);
        var chart = new RecentUsageChart(s, Hero.Cost, new());
        Assert.Equal(chart.HoverPoints[0].X, chart.PeakX);
        // Two equal highs: the first one carries the label.
        var twin = new RecentUsageChart(Snap([B("2026-11-27T02:00Z", cost: 5), B("2026-11-27T05:00Z", cost: 5)]), Hero.Cost, new());
        Assert.Equal(twin.HoverPoints[0].X, twin.PeakX);
    }

    [Fact]
    public void cacheCurveCountsOnlyMatchingCacheReadsOnTheTokenGrid()
    {
        UsageBucket Row(string hour, long cached, string source = "codex", string model = "m", string host = "mac") =>
            new(D($"2026-11-27T{hour}:00Z"), source, model, host, 400, 100, cached, 5, 25, 50);
        UsageBucket[] buckets = [Row("05", 10000), Row("05", 2100), Row("06", 0), Row("07", 300),
            Row("07", 900, source: "other"), Row("07", 800, model: "other"), Row("07", 700, host: "other")];
        var filters = new UsageFilters(["codex"], ["m"], ["mac"]);
        Assert.False(new RecentUsageChart(Snap([Row("06", 0)]), Hero.Cached, new()).IsEmpty);
        foreach (var period in new[] { Period.Today, Period.RollingDay, Period.SevenDays, Period.ThirtyDays, Period.NinetyDays })
        {
            var snapshot = new UsageDisplaySnapshot(buckets, new(period), Now, Zone, filters);
            var cache = new RecentUsageChart(snapshot, Hero.Cached, new());
            var values = cache.HoverPoints.Select(p => p.Value).ToArray();
            Assert.Equal(new RecentUsageChart(snapshot, Hero.Token, new()).HoverPoints.Select(p => p.X), cache.HoverPoints.Select(p => p.X));
            Assert.Equal(12400, values.Sum());
            Assert.Equal(12400, snapshot.Total.Cached);
            if (period is Period.Today or Period.RollingDay)
            {
                Assert.Equal([12100d, 0, 300], values[^3..]);
                Assert.Equal("12K", cache.PeakLabel);
                Assert.Equal(cache.HoverPoints[^3].X, cache.PeakX);
                Assert.Equal(("13:00–14:00", "12.1K"), (cache.Tooltips[^3].Period, cache.Tooltips[^3].Value));
                Assert.Empty(cache.Tooltips[^3].Rows);
            }
            else
            {
                Assert.Equal(12400, values[^1]);
                Assert.Equal(12400, cache.Peak);
                Assert.Equal(1, cache.PeakX);
            }
        }
    }

    [Fact]
    public void theActiveHoverSaysHowManyAIsRanInParallel()
    {
        var start = D("2026-11-26T16:00Z");
        var report = new ActivityReport(new(11520, 16080, 1.4), [], D("2026-01-01T00:00Z"), start, true, Zone);
        Assert.Equal("平均并行 1.4 个 AI", report.PanelHelp);
        Assert.Equal(("平均并行 2 个 AI", "2 个"), (new ActivityTime(60, 120, 2).ParallelText, new ActivityTime(60, 120, 2).ParallelValue));
    }

    [Fact]
    public void theNewPanelStartsOnTheRolling24Hours()
    {
        Assert.Equal(Period.RollingDay, new UsagePanelState().Range.Period);
        var s = new UsagePanelState { Hero = Hero.Cached };
        s.ToggleHeroUnit();
        Assert.False(s.UsesCny || s.UsesChineseTokens);
    }
}
