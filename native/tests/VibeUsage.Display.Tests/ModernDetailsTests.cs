using System.Globalization;
using static VibeUsage.Display.Tests.UsageDisplayRulesTests;

namespace VibeUsage.Display.Tests;

public class ModernDetailsTests
{
    private static UsageRanking Ranking(params double[] values) =>
        UsageRanking.Ordered(values.Select((v, i) => (((char)('A' + i)).ToString(), v)));

    [Fact]
    public void ringRunsMatchTheDrawingOf135a()
    {
        var owners = Ranking(30.9, 16.2, 11.4, 7).RingTicks;
        Assert.Equal(72, owners.Count);
        Assert.Equal([33, 17, 11, 7], Enumerable.Range(0, 4).Select(i => owners.Count(x => x == i)));
        Assert.Equal([33, 51, 63, 71], Enumerable.Range(0, 72).Where(i => owners[i] == null));
        var composition = Ranking(62.2, 2.6, 0.7).RingTicks;
        Assert.Equal([67, 2, 1], Enumerable.Range(0, 3).Select(i => composition.Count(x => x == i)));
        Assert.All(Ranking(104).RingTicks, x => Assert.Equal(0, x));
    }

    [Fact]
    public void everyShareKeepsATickAndTheRingStaysWhole()
    {
        var owners = Ranking(1000, 1, 1, 0).RingTicks;
        Assert.Equal(72, owners.Count);
        Assert.Single(owners, x => x == 1);
        Assert.Single(owners, x => x == 2);
        Assert.DoesNotContain(3, owners);
        Assert.All(Ranking(0, 0, 0).RingTicks, Assert.Null);
        Assert.All(Ranking().RingTicks, Assert.Null);
    }

    [Fact]
    public void aLoneFourthRowIsListedAndTwoOrMoreCollapse()
    {
        var four = Ranking(4, 3, 2, 1);
        Assert.Equal(["A", "B", "C", "D"], four.Listed.Select(r => r.Name));
        Assert.Equal(RankColor.Gray, four.Listed[^1].Color);
        Assert.Empty(four.Collapsed);
        var five = Ranking(5, 4, 3, 2, 1);
        Assert.Equal(["A", "B", "C"], five.Listed.Select(r => r.Name));
        Assert.Equal(["D", "E"], five.Collapsed.Select(r => r.Name));
        Assert.Equal("其余 2 个", five.RemainderLabel);
        Assert.Equal(3, five.RemainderValue);
        Assert.Empty(Ranking(3, 2, 1).Collapsed);
    }

    [Fact]
    public void tokenCompositionKeepsCacheInputOutputWhicheverIsLargest()
    {
        var s = Snap([B("2026-11-27T02:00Z", 300) with { CachedInputTokens = 10, OutputTokens = 50 }]);
        var c = s.TokenComposition;
        Assert.Equal(["缓存", "输入", "输出"], c.Listed.Select(r => r.Name));
        Assert.Equal([RankColor.Blue, RankColor.Teal, RankColor.Magenta], c.Listed.Select(r => r.Color));
        Assert.Equal(360, c.Total);
    }

    [Fact]
    public void sharesReadAsWholePercentsAndATinyShareStaysVisible()
    {
        Assert.Equal(["47%", "100%", "<1%", "0%"], new[] { 30.9 / 65.5, 1, 0.004, 0 }.Select(DetailsFormat.Share));
    }

    [Fact]
    public void tokenFiguresTakeTheirOwnUnit()
    {
        // 135a and 135b keep their large figures; the small ones read at their own size (135a wrote 0.7M,
        // 7.0M, 1.0M); a sliver of a large card reads what it is, not 「<0.1M」; under a thousand is a plain
        // count, and a figure that would read 1000 of a unit takes the next.
        (double value, string text)[] cases = [(65_500_000,"65.5M"),(62_200_000,"62.2M"),(104_000_000,"104M"),(98_800_000,"98.8M"),
            (700_000,"700K"),(7_000_000,"7.00M"),(1_000_000,"1.00M"),(20_000,"20.0K"),
            (850,"850"),(999.4,"999"),(999.5,"1.00K"),(999_499,"999K"),(999_600,"1.00M"),(1,"1"),(0,"0")];
        foreach (var (value, text) in cases) Assert.Equal(text, DetailsFormat.Value(value, Metric.Tokens));
        Assert.Equal("$41.20", DetailsFormat.Value(41.2, Metric.Cost));
    }

    [Fact]
    public void theRingsCenterKeepsItsFormat()
    {
        // #298's card and the edges of every unit: two decimals under 10 of the unit, one under 100, none from there.
        Assert.Equal(["1.05B", "1.22B", "999M", "1.00B", "9.99B", "10.0B", "120B", "2.50M", "9.99M", "9.99M", "10.0M", "10.0M", "65.5M",
                "999", "1.00K", "9.99K", "10.0K", "0"],
            new[] { 1_050_000_000, 1_220_000_000, 999_499_999, 999_500_000, 9_994_000_000, 9_995_000_000, 120_000_000_000, 2_500_000,
                9_994_000, 9_994_999, 9_995_000, 9_996_000, 65_500_000, 999, 999.5, 9_994, 9_995, 0 }
                .Select(t => DetailsFormat.Center(t, Metric.Tokens)));
    }

    [Fact]
    public void aBillionCardsSmallRowsReadAtTheirOwnSize()
    {
        // vibe-usage-app#307 (0.10.2, models of a 1.22B card). Before: 1.20B 98% · 0.01B 1% · 0.01B <1% ·
        // 其余 2 个 <0.01B <1% (Kimi K3.1 Pro and GPT-6.1 Terra <0.01B <1% each).
        const double astra = 1_196_300_000, luna = 12_200_000, deepSeek = 5_500_000, kimi = 4_900_000, terra = 1_000_000;
        const double total = astra + luna + deepSeek + kimi + terra;
        Assert.Equal("1.22B", DetailsFormat.Center(total, Metric.Tokens));
        (double value, string text, string share)[] rows = [(astra, "1.20B", "98%"), (luna, "12.2M", "1%"), (deepSeek, "5.50M", "<1%"),
            (kimi + terra, "5.90M", "<1%"), (kimi, "4.90M", "<1%"), (terra, "1.00M", "<1%")];
        foreach (var (value, text, share) in rows)
        {
            Assert.Equal(text, DetailsFormat.Value(value, Metric.Tokens));
            Assert.Equal(share, DetailsFormat.Share(value / total));
        }
        // The issue's other figures: 4.9M, 1M and 40K no longer read alike; #298's card (1.05B) and its tool card's ZCode.
        Assert.Equal(["4.90M", "1.00M", "40.0K", "924M", "63.0M", "31.5M", "4.00M", "12.2M"],
            new[] { 4_900_000, 1_000_000, 40_000, 924_000_000, 63_000_000, 31_500_000, 4_000_000, 12_234_567.0 }
                .Select(v => DetailsFormat.Value(v, Metric.Tokens)));
    }

    [Fact]
    public void everyFigureAgreesWithItsShareAndItsOwnValue()
    {
        static double Number(string text)
        {
            double scale = text[^1] switch { 'B' => 1e9, 'M' => 1e6, 'K' => 1e3, _ => 1 };
            return double.Parse(new string(text.Where(c => char.IsDigit(c) || c == '.').ToArray()), CultureInfo.InvariantCulture) * scale;
        }
        double[] totals = [1_000, 5_000, 9_994, 10_000, 120_000, 999_500, 2_500_000, 9_994_000, 9_996_000, 65_500_000,
            104_000_000, 999_400_000, 999_500_000, 1_050_000_000, 1_219_900_000, 9_994_000_000, 9_996_000_000, 12_000_000_000, 120_000_000_000];
        foreach (var total in totals)
        {
            var center = Number(DetailsFormat.Center(total, Metric.Tokens));
            // From a hundred-thousandth of the card to the whole of it.
            for (var share = 0.00001; share <= 1; share *= 1.07)
            {
                var value = Math.Round(total * share, MidpointRounding.AwayFromZero);
                if (value < 1) continue;
                var text = DetailsFormat.Value(value, Metric.Tokens);
                Assert.False(text.StartsWith('<'), $"{text} of {total}");
                // Three significant figures: within half a percent of the row's own value (a plain count is exact)...
                Assert.True(Math.Abs(Number(text) - value) <= value * 0.005 + 0.5, $"{text} of {total}");
                // ...and over the center within a point of its share.
                Assert.True(Math.Abs(Number(text) / center - value / total) <= 0.01, $"{text} of {total}");
            }
        }
    }

    [Fact]
    public void theRemainderRowAndItsListReadAlike()
    {
        // 「其余 N 个」 is the sum of the rows its list opens to, each written the same way.
        double[] collapsed = [4_900_000, 1_000_000, 40_000];
        Assert.Equal("5.94M", DetailsFormat.Value(collapsed.Sum(), Metric.Tokens));
        Assert.Equal(["4.90M", "1.00M", "40.0K"], collapsed.Select(v => DetailsFormat.Value(v, Metric.Tokens)));
        Assert.Equal("<1%", DetailsFormat.Share(collapsed.Sum() / 1_219_940_000));
    }

    [Fact]
    public void theRingsCenterDropsCentsFromAHundredLikeTheBigNumber()
    {
        Assert.Equal(["$41.20", "$99.99", "$0.0042", "$100", "$269", "$999", "$1000", "$1000", "$71711", "$123457", "$1234568", "$0"],
            new[] { 41.2, 99.99, 0.0042, 100, 268.6, 999.49, 999.99, 1000, 71711.27, 123456.78, 1234567.89, 0 }.Select(c => DetailsFormat.Center(c, Metric.Cost)));
        Assert.Equal("$71711.27", DetailsFormat.Value(71711.27, Metric.Cost));
        Assert.Equal("65.5M", DetailsFormat.Center(65500000, Metric.Tokens));
    }

    [Fact]
    public void oneDistributionSwitchOutlivesAnOpenButNotTheApp()
    {
        var state = new UsagePanelState { DetailsExpanded = true };
        Assert.Equal(Metric.Tokens, state.DistributionMetric);
        state.DistributionMetric = Metric.Cost;
        state.PanelDidOpen();
        Assert.Equal((Metric.Cost, false), (state.DistributionMetric, state.DetailsExpanded));
        Assert.Equal(Metric.Tokens, new UsagePanelState().DistributionMetric);
    }

    [Fact]
    public void cardsCountWhatTheSelectedSubscriptionCounts()
    {
        var state = new UsagePanelState();
        Provider[] enabled = [Provider.Codex, Provider.Cursor];
        UsageBucket[] data = [B("2026-11-27T02:00Z", 100), B("2026-11-27T02:00Z", 200, source: "cursor")];
        string[] Tools() => new UsageDisplaySnapshot(data, state.Range, Now, Zone, state.EffectiveFilters(enabled))
            .Ranking(Dimension.Tool, Metric.Tokens).Top.Select(r => r.Name).ToArray();
        Assert.Equal(["cursor", "codex"], Tools());
        state.SelectedSubscription = Provider.Codex;
        state.Filters = new(["cursor"]);
        Assert.Equal(["codex"], Tools());
        state.SelectedSubscription = null;
        Assert.Equal(["cursor"], Tools());
    }

    [Fact]
    public void figuresRuleCoversEveryReadState()
    {
        var keeper = new UsageFiguresKeeper();
        var key = UsageReadKey.For(1, UsageRange.Today, Now, Zone);
        var other = UsageReadKey.For(1, new(Period.SevenDays), Now, Zone);
        var empty = new LoadedUsage(key, Snap([]));
        Assert.Equal(FiguresState.Loading, keeper.Resolve(key, null, false, false, Now, Zone).State);
        Assert.Equal(FiguresState.Loading, keeper.Resolve(key, null, true, true, Now, Zone).State);
        Assert.Equal(FiguresState.Current, keeper.Resolve(key, empty, true, true, Now, Zone).State);
        Assert.Equal(FiguresState.Faded, keeper.Resolve(other, null, true, true, Now, Zone).State);
        Assert.Equal(FiguresState.Unavailable, keeper.Resolve(other, null, false, true, Now, Zone).State);
        Assert.Equal(FiguresState.Loading, keeper.Resolve(other, null, true, true, Now, Zone).State);
    }

    [Fact]
    public void onlyASuccessfulReadOfThePeriodDrawsFiguresOrZero()
    {
        var keeper = new UsageFiguresKeeper();
        var key = UsageReadKey.For(1, UsageRange.Today, Now, Zone);
        var current = new LoadedUsage(key, Snap([B("2026-11-27T02:00Z", 30)]));
        Assert.Null(keeper.Resolve(key, null, false, true, Now, Zone).Snapshot);
        Assert.Equal(30, keeper.Resolve(key, current, false, true, Now, Zone).Snapshot!.Total.TotalTokens);
        var empty = current with { Snapshot = Snap([]) };
        Assert.Equal(0, keeper.Resolve(key, empty, false, true, Now, Zone).Snapshot!.Total.TotalTokens);
    }

    [Fact]
    public void relinkingDropsThePreviousAccountsFiguresBeforeTheNewOnesArrive()
    {
        var keeper = new UsageFiguresKeeper();
        var key = UsageReadKey.For(1, UsageRange.Today, Now, Zone);
        var old = new LoadedUsage(key, Snap([B("2026-11-27T02:00Z", 1, 16)]));
        Assert.Equal(16, keeper.Resolve(key, old, false, true, Now, Zone).Snapshot!.Total.Cost);
        var relinked = key with { AccountGeneration = 2 };
        Assert.Null(keeper.Resolve(relinked, old, true, false, Now, Zone).Snapshot);
        Assert.Null(keeper.Resolve(relinked, old, false, true, Now, Zone).Snapshot);
    }
}
