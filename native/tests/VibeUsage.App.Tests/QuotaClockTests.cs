using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VibeUsage.App.Panel;
using VibeUsage.App.Shell;
using VibeUsage.App.State;
using VibeUsage.Display;
using Xunit;

namespace VibeUsage.App.Tests;

/// <summary>
/// The panel's 30 s clock on 订阅配额 (#161, Mac <c>ModernQuotaCardBody</c>): a
/// tick keeps the card's shape, so its controls stay, while the bars' triangles
/// move; a window passing its reset changes the shape, and only then is the
/// card drawn again.
/// </summary>
public class QuotaClockTests
{
    private sealed class Inline : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => callback(state);
    }

    private static async Task<AppModel> Scene(string id)
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var model = new AppModel(DemoBackend.Create(new DemoScenario(id), new Inline()));
        await model.StartAsync();
        return model;
    }

    [Theory]
    [InlineData("01", false)]
    [InlineData("04", false)]
    [InlineData("07", true)]
    public async Task ATickKeepsTheShapeAndMovesTheTriangles(string scene, bool foldOpen)
    {
        using var model = await Scene(scene);
        var now = DemoUsage.FixedNow(TimeZoneInfo.Local);
        var before = model.QuotaDisplay(now);
        var after = model.QuotaDisplay(now.AddSeconds(30));
        Assert.Equal(QuotaClock.Shape(before, model.QuotasBusy, foldOpen), QuotaClock.Shape(after, model.QuotasBusy, foldOpen));
        var moved = before.Subscriptions.Zip(after.Subscriptions)
            .SelectMany(p => QuotaClock.Paces(p.First).Zip(QuotaClock.Paces(p.Second)))
            .Where(p => p.First is double a && p.Second is double b && b > a)
            .ToArray();
        Assert.NotEmpty(moved);
    }

    /// <summary>The quota smoke's Q12f runs scene 07 at four times real time across one tick: its shape holds that long.</summary>
    [Fact]
    public async Task TheClockSmokeSceneKeepsItsShapeAcrossTheTick()
    {
        using var model = await Scene("07");
        var now = DemoUsage.FixedNow(TimeZoneInfo.Local);
        string shape = QuotaClock.Shape(model.QuotaDisplay(now), model.QuotasBusy, foldOpen: true);
        for (int seconds = 10; seconds <= 180; seconds += 10)
            Assert.Equal(shape, QuotaClock.Shape(model.QuotaDisplay(now.AddSeconds(seconds)), model.QuotasBusy, foldOpen: true));
    }

    [Fact]
    public async Task AWindowPassingItsResetChangesTheShape()
    {
        using var model = await Scene("01");
        var now = DemoUsage.FixedNow(TimeZoneInfo.Local);
        var before = model.QuotaDisplay(now);
        var reset = before.Overview.Rows.SelectMany(r => r.RowWindows).Select(m => m.ResetsAt).OfType<DateTimeOffset>().Where(t => t > now).Min();
        var after = model.QuotaDisplay(reset.AddSeconds(1));
        Assert.NotEqual(QuotaClock.Shape(before, model.QuotasBusy, false), QuotaClock.Shape(after, model.QuotasBusy, false));
    }

    /// <summary>Folded, the box's rows are not drawn: only which subscriptions it holds and its badge count.</summary>
    [Fact]
    public async Task FoldedRowsCountOnlyThroughTheFold()
    {
        using var model = await Scene("04");
        var display = model.QuotaDisplay(DemoUsage.FixedNow(TimeZoneInfo.Local));
        var hidden = display.Overview.Remainder!.HiddenRows.Select(r => r.Provider + " ").ToArray();
        string folded = QuotaClock.Shape(display, model.QuotasBusy, foldOpen: false), open = QuotaClock.Shape(display, model.QuotasBusy, foldOpen: true);
        Assert.DoesNotContain(hidden, h => folded.Contains("|" + h));
        Assert.All(hidden, h => Assert.Contains("|" + h, open));
    }

    [Fact]
    public async Task ATriangleIsWhereTheDisplaySaysTimeIs()
    {
        using var model = await Scene("01");
        var row = model.QuotaDisplay(DemoUsage.FixedNow(TimeZoneInfo.Local)).Subscriptions.First(r => r.RowWindows.Count > 0);
        var paces = QuotaClock.Paces(row);
        Assert.Equal(row.RowWindows.Count, paces.Length);
        for (int i = 0; i < paces.Length; i++)
            Assert.Equal(row.RowWindows[i].ExpectedPercent(row.Mode) / 100, paces[i]);
    }
}

/// <summary>The panel's clock on the classic panel (#161): the words and widths a tick sets in place, and when the usage part needs drawing again.</summary>
public class ClassicClockTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 10, 30, 0, TimeSpan.FromHours(8));

    [Fact]
    public void TheFooterSaysTheSameAsBefore()
    {
        Assert.Equal("上次同步: 26 分钟前", ClassicClock.SyncText(true, "success", null, Now.AddMinutes(-26), Now));
        Assert.Equal("上次同步: 28 分钟前", ClassicClock.SyncText(true, "idle", null, Now.AddMinutes(-26), Now.AddMinutes(2)));
        Assert.Equal("同步中...", ClassicClock.SyncText(true, "syncing", null, Now.AddMinutes(-26), Now));
        Assert.Equal("同步失败", ClassicClock.SyncText(true, "error", null, null, Now));
        Assert.Equal("就绪", ClassicClock.SyncText(true, "idle", null, null, Now));
        Assert.Equal("本地配额可直接使用", ClassicClock.SyncText(false, "idle", null, null, Now));
    }

    [Fact]
    public void TheFrontCardFollowsTheScrollAndIsTheLastAtTheRightEdge()
    {
        // Four 240 DIP cards with 8 DIP gaps in a 488 DIP strip: it scrolls 496, two cards in view.
        const double step = 248, scrollable = 4 * 240 + 3 * 8 - 488;
        Assert.Equal(0, ClassicClock.FrontCard(0, scrollable, 4, step));
        Assert.Equal(0, ClassicClock.FrontCard(120, scrollable, 4, step));
        Assert.Equal(1, ClassicClock.FrontCard(130, scrollable, 4, step));
        Assert.Equal(1, ClassicClock.FrontCard(248, scrollable, 4, step));
        // At the right edge the last card is in front, though the third is at the leading edge (Mac).
        Assert.Equal(3, ClassicClock.FrontCard(496, scrollable, 4, step));
        Assert.Equal(3, ClassicClock.FrontCard(495.6, scrollable, 4, step));
        Assert.Equal(2, ClassicClock.FrontCard(440, scrollable, 4, step));
        // Nothing to scroll, or nothing in it.
        Assert.Equal(0, ClassicClock.FrontCard(0, 0, 2, step));
        Assert.Equal(-1, ClassicClock.FrontCard(0, 0, 0, step));
    }

    [Fact]
    public void ADragJudgesTheFrontCardWhereItWasLetGo()
    {
        const double step = 248, scrollable = 496;
        // Dragged against the right end (the strip stays at 496): nothing changes.
        Assert.Null(ClassicClock.FrontAfterDrag(496, 496, scrollable, 4, step));
        Assert.Null(ClassicClock.FrontAfterDrag(0, 0.2, scrollable, 4, step));
        // Let go at 480: Cursor (the third) is nearest; the snap to 496 is the code's own scroll.
        Assert.Equal(2, ClassicClock.FrontAfterDrag(496, 480, scrollable, 4, step));
        Assert.Equal(2, ClassicClock.SnapCard(480, 4, step));
        // Let go at the right end: the last card.
        Assert.Equal(3, ClassicClock.FrontAfterDrag(248, 496, scrollable, 4, step));
        Assert.Equal(1, ClassicClock.FrontAfterDrag(0, 300, scrollable, 4, step));
        Assert.Equal(1, ClassicClock.SnapCard(300, 4, step));
        Assert.Equal(0, ClassicClock.SnapCard(-5, 4, step));
        Assert.Equal(-1, ClassicClock.SnapCard(0, 0, step));
    }

    [Fact]
    public void AReadingWithNewFiguresKeepsTheCardShape()
    {
        var before = new QuotaSnapshot(Provider.Codex) { PlanLabel = "Plus", FiveHour = new(88, Now.AddHours(2), 5 * 3600), SevenDay = new(21, Now.AddDays(3), 7 * 86400) };
        var after = before with { FiveHour = new(93, Now.AddHours(1), 5 * 3600), SevenDay = new(22, Now.AddDays(2), 7 * 86400), FetchedAt = Now };
        string Shape(QuotaSnapshot q, bool expanded = false, string? status = null, DateTimeOffset? at = null) =>
            ClassicClock.CardShape(q, "Codex", false, expanded, null, status, at ?? Now);

        // New figures, reset times and the time passing: the card takes them on its own controls.
        Assert.Equal(Shape(before), Shape(after));
        Assert.Equal(Shape(before), Shape(after, at: Now.AddHours(3)));
        // Another meter, a meter losing its elapsed bar, another plan, other words: drawn again.
        Assert.NotEqual(Shape(before), Shape(before with { SevenDay = null }));
        Assert.NotEqual(Shape(before), Shape(before with { FiveHour = new(88, Now.AddHours(2)) }));
        Assert.NotEqual(Shape(before), Shape(before with { PlanLabel = "Pro" }));
        var failed = new QuotaSnapshot(Provider.Codex, QuotaStatus.RetryableError);
        Assert.NotEqual(Shape(failed, status: "暂时读不到额度"), Shape(failed, status: "正在读取订阅配额…"));
        // 「另有 N 项」 opened or closed: drawn again.
        Assert.NotEqual(Shape(before), Shape(before, expanded: true));

        // Whose numbers they are is a hover line, changed in place; Claude Desktop's record has its notes and time under the rows.
        Assert.Equal(Shape(before with { Source = QuotaSource.Live }), Shape(before with { Source = QuotaSource.Live, SourceLabel = "Claude Code 登录的账号" }));
        var record = before with { Source = QuotaSource.DesktopRecord, SourceLabel = "Claude 桌面额度记录 · 非本机独占用量", DataAsOf = Now };
        Assert.Equal(Shape(record), Shape(record with { DataAsOf = Now.AddMinutes(5) }));
        Assert.NotEqual(Shape(record), Shape(record with { LiveFailure = Failure.ClaudeTimedOut }));
        Assert.NotEqual(Shape(record), Shape(record with { DataAsOf = null }));
    }

    [Fact]
    public void TheElapsedBarFollowsTheWindow()
    {
        var window = new QuotaWindow(42, Now.AddHours(1), 5 * 3600);
        Assert.Equal(80, ClassicClock.Elapsed(window, Now)!.Value, 9);
        Assert.Equal(90, ClassicClock.Elapsed(window, Now.AddMinutes(30))!.Value, 9);
        Assert.Equal(100, ClassicClock.Elapsed(window, Now.AddHours(2))!.Value, 9);
        Assert.Null(ClassicClock.Elapsed(new QuotaWindow(42), Now));
        Assert.Null(ClassicClock.Elapsed(new QuotaWindow(42, Now.AddHours(1)), Now));
    }

    [Fact]
    public void TheHoverLinesAreTheMetersAsBefore()
    {
        var meter = new QuotaMeter("five", "5h", new QuotaWindow(42, Now.AddHours(2), 5 * 3600), new MeterPart("Opus", 10));
        Assert.Equal(string.Join("\n", "5 小时窗口", "Token 用量  已使用 " + ClassicQuota.PercentText(42, QuotaDisplayMode.Used),
                "时间  已过去 60% · 剩余 2h", "Opus  " + ClassicQuota.BreakdownText(10, QuotaDisplayMode.Used)),
            ClassicClock.Tip(meter, QuotaDisplayMode.Used, Now));
        var reset = new QuotaMeter("week", "7d", new QuotaWindow(42, Now.AddHours(-1)));
        Assert.Equal(string.Join("\n", "7 天窗口", "Token 用量  剩余 " + ClassicQuota.PercentText(42, QuotaDisplayMode.Remaining), "重置  剩余 已重置"),
            ClassicClock.Tip(reset, QuotaDisplayMode.Remaining, Now));
        Assert.Equal(ClassicClock.Tip(meter, QuotaDisplayMode.Used, Now) + "\n来源：Claude Code 登录的账号",
            ClassicClock.Tip(meter, QuotaDisplayMode.Used, Now, "来源：Claude Code 登录的账号"));
    }

    /// <summary>A fraction of a percent keeps its point where the decimal separator is a comma, as the frozen panel's toFixed.</summary>
    [Fact]
    public void ASmallElapsedShareAlwaysUsesAPoint()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            var meter = new QuotaMeter("five", "5h", new QuotaWindow(42, Now.AddSeconds(995), 1000));
            Assert.Contains("时间  已过去 0.5% · 剩余", ClassicClock.Tip(meter, QuotaDisplayMode.Used, Now));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void TheUsagePartMovesOnOnlyWithANewHour()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
        string Shape(DateTimeOffset at) => ClassicClock.UsageShape(new ClassicUsage([], [], null, new ClassicFilters(),
            new UsageRange(Period.RollingDay), at, zone));
        Assert.Equal(Shape(Now), Shape(Now.AddSeconds(30)));
        Assert.Equal(Shape(Now.AddMinutes(29)), Shape(Now.AddMinutes(29).AddSeconds(30)));
        Assert.NotEqual(Shape(Now.AddMinutes(29).AddSeconds(50)), Shape(Now.AddMinutes(30).AddSeconds(20)));
    }
}
