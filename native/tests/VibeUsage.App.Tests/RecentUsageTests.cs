using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VibeUsage.App.Shell;
using VibeUsage.App.State;
using VibeUsage.Backend;
using VibeUsage.Display;
using Xunit;

namespace VibeUsage.App.Tests;

public class UsageQueryTests
{
    private static readonly TimeZoneInfo Shanghai = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 15, 42, 0, TimeSpan.FromHours(8));

    [Fact]
    public void TodayStartsAtLocalMidnightInUtc() =>
        Assert.Equal(new UsageQuery.From("2026-11-28T16:00:00.000Z"), UsageQueries.For(UsageRange.Today, Now, Shanghai));

    [Theory]
    [InlineData(Period.RollingDay, 1u)]
    [InlineData(Period.SevenDays, 7u)]
    [InlineData(Period.ThirtyDays, 30u)]
    [InlineData(Period.NinetyDays, 90u)]
    public void QuickPeriodsAskForDays(Period period, uint days) =>
        Assert.Equal(new UsageQuery.Days(days), UsageQueries.For(new UsageRange(period), Now, Shanghai));

    [Fact]
    public void CustomCountsThroughTheLastDayInItsZone() =>
        Assert.Equal(new UsageQuery.Custom("2026-11-04T16:00:00.000Z", "2026-11-20T15:59:59.999Z", "Asia/Shanghai"),
            UsageQueries.For(new UsageRange(new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 5)), Now, Shanghai));
}

public class DemoUsageTests
{
    private static (FakeBackend Backend, DemoData Demo) Start(string scene)
    {
        var backend = DemoBackend.Create(new DemoScenario(scene), new SynchronizationContext());
        return (backend, DemoBackend.Find(backend)!);
    }

    [Fact]
    public void TheClockIsTodayAtFifteenFortyTwo()
    {
        var (backend, demo) = Start("win-usage-today");
        using var _ = backend;
        var local = TimeZoneInfo.ConvertTime(demo.Now, TimeZoneInfo.Local);
        Assert.Equal((15, 42), (local.Hour, local.Minute));
    }

    [Fact]
    public async Task TodayMatchesTheMacRender()
    {
        var (backend, demo) = Start("win-usage-today");
        using var _ = backend;
        var query = UsageQueries.For(UsageRange.Today, demo.Now, TimeZoneInfo.Local);
        var data = await backend.FetchUsageAsync(query);
        var snapshot = new UsageDisplaySnapshot(DisplayMapping.Buckets(data), UsageRange.Today, demo.Now, TimeZoneInfo.Local, names: DisplayMapping.Names(data.Names));
        Assert.Equal("$41.20", RecentUsageNumber.Cost(snapshot.Total.Cost));
        Assert.Equal("65.5M", RecentUsageNumber.Tokens(snapshot.Total.TotalTokens));
        var activity = demo.Activity(UsageRange.Today, new UsageFilters()).Report!;
        var figures = new RecentUsageFigures(snapshot.Total, activity.Summary, new UsagePanelState());
        Assert.Equal(("$41.2", "65.5M"), (figures.Text(Hero.Cost), figures.Text(Hero.Token)));
        Assert.Equal(("3.2h", "3h 12m", "4.5h"), (figures.Text(Hero.ActiveTime), figures.ExactActive, figures.WorkTimeText));
        var chart = new RecentUsageChart(snapshot, Hero.Cost, new UsagePanelState(), activity);
        Assert.Equal(("$9.4", "9:00", "现在"), (chart.PeakLabel, chart.StartLabel, chart.EndLabel));
        Assert.Equal(["Claude", "GPT", "Gemini"], DisplayMapping.Names(data.Names)!.FilterGroups(snapshot.Grid.Slots.Count > 0 ? DisplayMapping.Buckets(data) : []).Select(g => g.Label).ToArray());
    }

    [Fact]
    public async Task MacNumberedScenesKeepTheirFixtureOptions()
    {
        // 54: today's active time only at 10:00 (48m at 1.4×).
        var (onlyTen, onlyTenDemo) = Start("54");
        using var _a = onlyTen;
        var report = onlyTenDemo.Activity(UsageRange.Today, new UsageFilters()).Report!;
        Assert.Equal((2880L, 1.4), (report.Summary!.ActiveSeconds, report.Summary.Parallel));
        // 63: the 30-day read has Token but no cost; the other periods keep theirs.
        var (zero, zeroDemo) = Start("63");
        using var _b = zero;
        foreach (var (period, free) in new[] { (Period.ThirtyDays, true), (Period.SevenDays, false) })
        {
            var range = new UsageRange(period);
            var data = await zero.FetchUsageAsync(UsageQueries.For(range, zeroDemo.Now, TimeZoneInfo.Local));
            var snapshot = new UsageDisplaySnapshot(DisplayMapping.Buckets(data), range, zeroDemo.Now, TimeZoneInfo.Local);
            Assert.True(snapshot.Total.TotalTokens > 0);
            Assert.Equal(free, snapshot.Total.Cost == 0);
        }
        // Ids go on the command line (--test-demo=<id>): no spaces; the Mac numbers pair by their two digits.
        Assert.All(DemoScenes.UsageScenes, s => Assert.Matches(@"^(\d{2}|win-usage-[a-z0-9-]+)$", s.Id));
        Assert.Equal(Period.RollingDay, new DemoScene("x", "y").Period);
    }

    [Fact]
    public async Task FooterScenesReportTheirSyncStateAndDetailsKeepOneSwitch()
    {
        var (syncing, _) = Start("30");
        using var a = syncing;
        Assert.Equal("syncing", (await syncing.GetSyncStateAsync()).Status);
        var (failed, _) = Start("31");
        using var b = failed;
        var state = await failed.GetSyncStateAsync();
        Assert.Equal(("error", "同步失败: 连不上服务器"), (state.Status, state.Message));
        var (unlinked, _) = Start("55");
        using var c = unlinked;
        Assert.False((await unlinked.GetAppStatusAsync()).Configured);
        Assert.Equal(Metric.Cost, DemoScenes.DetailScenes.Single(s => s.Id == "12").DistributionMetric);
        Assert.All(DemoScenes.DetailScenes, s => Assert.Matches(@"^(\d{2}|win-details-[a-z0-9-]+)$", s.Id));
    }

    [Fact]
    public async Task NinetyDaysAreDrawnByTheWeek()
    {
        var (backend, demo) = Start("52");
        using var _ = backend;
        var range = new UsageRange(Period.NinetyDays);
        var data = await backend.FetchUsageAsync(UsageQueries.For(range, demo.Now, TimeZoneInfo.Local));
        var snapshot = new UsageDisplaySnapshot(DisplayMapping.Buckets(data), range, demo.Now, TimeZoneInfo.Local);
        Assert.InRange(snapshot.Grid.Slots.Count, 13, 14);
    }

    [Fact]
    public async Task HeldAndFailedReads()
    {
        var (held, heldDemo) = Start("22");
        using var _h = held;
        var read = held.FetchUsageAsync(UsageQueries.For(UsageRange.Today, heldDemo.Now, TimeZoneInfo.Local));
        await Task.Delay(100);
        Assert.False(read.IsCompleted);
        var (failed, failedDemo) = Start("24");
        using var _f = failed;
        await Assert.ThrowsAsync<BackendException>(() => failed.FetchUsageAsync(UsageQueries.For(UsageRange.Today, failedDemo.Now, TimeZoneInfo.Local)));
    }

    [Fact]
    public async Task EveryUsageSceneAnswersThroughTheContract()
    {
        foreach (var scene in DemoScenes.UsageScenes.Concat(DemoScenes.DetailScenes))
        {
            if (scene.UsageHangs || scene.UsageFails || scene.Linked == false) continue;
            var (backend, demo) = Start(scene.Id);
            using var _ = backend;
            var range = scene.Period == Period.Custom ? demo.Usage.CustomRange(scene.SingleCustomDay) : new UsageRange(scene.Period);
            var data = await backend.FetchUsageAsync(UsageQueries.For(range, demo.Now, TimeZoneInfo.Local));
            var snapshot = new UsageDisplaySnapshot(DisplayMapping.Buckets(data), range, demo.Now, TimeZoneInfo.Local,
                new UsageFilters(scene.FilterSources, scene.FilterModels, scene.FilterHosts), DisplayMapping.Names(data.Names));
            Assert.Equal(scene.EmptyUsage || scene.Usage == DemoUsageSet.None, snapshot.Total.TotalTokens == 0 && scene.FilterHosts.Length == 0);
        }
    }

    [Theory]
    [InlineData("win-details-billion")]
    [InlineData("win-details-billion-small")]
    [InlineData("win-details-thousand")]
    public async Task TheLargeAndSmallCardsReadEachRowAtItsOwnSize(string id)
    {
        // win-details-billion (Mac 298-billion): vibe-usage-app#298's card; win-details-billion-small (Mac 307-billion):
        // #307's; win-details-thousand (Mac 307-thousand): a card in thousands.
        var (backend, demo) = Start(id);
        using var _ = backend;
        var range = new UsageRange(DemoScenes.DetailScenes.Single(s => s.Id == id).Period);
        var data = await backend.FetchUsageAsync(UsageQueries.For(range, demo.Now, TimeZoneInfo.Local));
        var snapshot = new UsageDisplaySnapshot(DisplayMapping.Buckets(data), range, demo.Now, TimeZoneInfo.Local,
            new UsageFilters([], [], []), DisplayMapping.Names(data.Names));
        string Card(Dimension dimension)
        {
            var r = snapshot.Ranking(dimension, Metric.Tokens);
            var rows = r.Listed.Select(row => $"{row.Name} {DetailsFormat.Value(row.Value, Metric.Tokens)} {DetailsFormat.Share(row.Share)}");
            if (r.RemainderLabel is { } label)
                rows = rows.Append($"{label} {DetailsFormat.Value(r.RemainderValue, Metric.Tokens)} {DetailsFormat.Share(r.RemainderValue / r.Total)}")
                    .Concat(r.Collapsed.Select(row => $"↳ {row.Name} {DetailsFormat.Value(row.Value, Metric.Tokens)} {DetailsFormat.Share(row.Share)}"));
            return DetailsFormat.Center(r.Total, Metric.Tokens) + " | " + string.Join(" | ", rows);
        }
        (string Model, string Tool) expected = id switch
        {
            "win-details-billion" => (
                "1.05B | GPT-6.2 Sol 924M 88% | GPT-6.2 Astra 63.0M 6% | DeepSeek V4 31.5M 3% | 其余 4 个 31.5M 3%"
                    + " | ↳ Kimi K3 12.0M 1% | ↳ MiniMax M3 9.50M 1% | ↳ Qwen4 Coder 6.00M 1% | ↳ GLM-5.1 4.00M <1%",
                "1.05B | Codex 987M 94% | OpenCode 47.0M 4% | Kimi Code 12.0M 1% | ZCode 4.00M <1%"),
            "win-details-billion-small" => (
                "1.22B | GPT-6.3 Astra 1.20B 98% | GPT-6 Luna 12.2M 1% | DeepSeek V4.1 Flash 5.50M <1% | 其余 2 个 5.90M <1%"
                    + " | ↳ Kimi K3.1 Pro 4.90M <1% | ↳ GPT-6.1 Terra 1.00M <1%",
                "1.22B | Codex 1.21B 99% | OpenCode 5.50M <1% | Kimi Code 4.90M <1% | Cursor 40.0K <1%"),
            _ => (
                "52.4K | Claude Opus 5.5 48.0K 92% | GPT-6.2 Sol 3.20K 6% | Claude Haiku 5.5 901 2% | Gemini 3.5 Pro 300 1%",
                "52.4K | Claude Code 48.0K 92% | Codex 3.20K 6% | Cursor 1.20K 2%"),
        };
        Assert.Equal(expected.Model, Card(Dimension.Model));
        Assert.Equal(expected.Tool, Card(Dimension.Tool));
    }
}

/// <summary>The model's usage reads against a scripted backend (no WinUI): across midnight, another account, quick round trips.</summary>
public class AppModelUsageTests
{
    [Theory]
    [InlineData(Hero.Cost, RecentUsageMetric.Cost)]
    [InlineData(Hero.Token, RecentUsageMetric.Token)]
    [InlineData(Hero.Cached, RecentUsageMetric.Cached)]
    [InlineData(Hero.ActiveTime, RecentUsageMetric.ActiveTime)]
    public async Task RecentMetricSurvivesReopeningAndRestart(Hero hero, RecentUsageMetric metric)
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        using var backend = DemoBackend.Create(new DemoScenario("win-usage-today"), new Inline());
        using var model = new AppModel(backend);
        await model.StartAsync();
        Assert.Equal(Hero.Cost, model.Panel.Hero);
        if (hero == Hero.Cost) await model.SetHeroAsync(Hero.Token);
        await model.SetHeroAsync(hero);
        model.ToggleDetails();
        model.PanelOpening();
        Assert.Equal(hero, model.Panel.Hero);
        Assert.False(model.Panel.DetailsExpanded);
        var saved = await backend.GetSettingsAsync();
        Assert.Equal(metric, saved.RecentUsageMetric);

        using var restartedBackend = new FakeBackend(new Inline());
        restartedBackend.Publish(new BackendEvent.SettingsChanged(saved));
        using var restarted = new AppModel(restartedBackend);
        await restarted.StartAsync();
        restarted.PanelOpening();
        Assert.Equal(hero, restarted.Panel.Hero);
    }

    [Fact]
    public async Task RapidMetricSelectionsSaveTheLastClick()
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        using var backend = DemoBackend.Create(new DemoScenario("win-usage-today"), new Inline());
        using var model = new AppModel(backend);
        await model.StartAsync();
        var respond = backend.Respond!;
        var finishFirstSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.Respond = async (name, args) =>
        {
            if (name == "update_setting" && args.GetProperty("change").GetProperty("recentUsageMetric").GetString() == "token")
                await finishFirstSave.Task;
            return await respond(name, args);
        };
        var first = model.SetHeroAsync(Hero.Token);
        var last = model.SetHeroAsync(Hero.ActiveTime);
        try
        {
            Assert.Equal(Hero.ActiveTime, model.Panel.Hero);
            Assert.Equal(RecentUsageMetric.Cost, (await backend.GetSettingsAsync()).RecentUsageMetric);
        }
        finally
        {
            finishFirstSave.SetResult();
        }
        await Task.WhenAll(first, last).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(Hero.ActiveTime, model.Panel.Hero);
        Assert.Equal(RecentUsageMetric.ActiveTime, (await backend.GetSettingsAsync()).RecentUsageMetric);
    }

    [Fact]
    public async Task OpeningClassicKeepsItsOwnControlsAndPreservesTheModernMetric()
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        using var backend = new FakeBackend(new Inline());
        await backend.UpdateSettingAsync(SettingChange.RecentUsageMetric(RecentUsageMetric.ActiveTime));
        await backend.UpdateSettingAsync(SettingChange.QuotaSelectedTabId(VibeUsage.Backend.Provider.Cursor));
        using var model = new AppModel(backend, style: new StylePreference(classic: true));
        await model.StartAsync();

        model.ClassicFilters[ClassicDimension.Project].Add("project");
        model.PanelOpening();
        Assert.Equal(Period.RollingDay, model.Panel.Range.Period);
        Assert.Equal("project", Assert.Single(model.ClassicFilters[ClassicDimension.Project]));
        Assert.Equal(VibeUsage.Backend.Provider.Cursor, model.Settings!.QuotaSelectedTabId);
        await model.SetHeroAsync(Hero.Token);
        Assert.Equal(RecentUsageMetric.ActiveTime, (await backend.GetSettingsAsync()).RecentUsageMetric);

        model.ChangeStyle(style => style.Select(InterfaceStyle.Modern));
        model.PanelOpening();
        Assert.Equal(Hero.ActiveTime, model.Panel.Hero);
    }

    [Theory]
    [InlineData("same")]
    [InlineData("account")]
    [InlineData("server")]
    [InlineData("midnight")]
    public void AQueuedPeriodsResultCanOnlyWarmTheSessionAndDayThatReadIt(string change)
    {
        var now = Local(28, 23, 50);
        var script = new Script { DeferOpenResult = true, Usage = _ => Usage(now, 1) };
        var (model, backend) = Start(script, () => now);
        using var close = model;
        var range = new UsageRange(Period.RollingDay);
        model.Panel.Range = range;
        model.PanelOpening();
        Assert.Equal(FiguresState.Loading, model.Figures(now).State);
        Assert.Null(model.Activity().Report);
        script.DeferOpenResult = false;
        var queued = Typed(J($$"""{"context":{{script.Context}},"query":{"kind":"days","days":1},"data":{{UsageJson(now, 7)}}}"""),
            b => b.CachedUsageAsync())!;
        model.SelectPeriod(UsageRange.Today);
        if (change == "account") script.Key = "vu-****bbbb";
        if (change == "server") script.Status = Task.FromResult(Status(script.Key, "https://other.invalid"));
        if (change == "midnight") now = now.AddDays(1);
        model.PanelOpening();
        // The UI processes this event after the click away, possibly after a new open.
        if (change == "same") backend.Publish(new BackendEvent.UsageChanged(queued));
        Assert.Equal(1, model.Figures(now).Snapshot!.Total.Cost);
        now = now.AddMinutes(2);
        var held = new TaskCompletionSource<System.Text.Json.JsonElement>();
        script.Usage = _ => held.Task;
        model.SelectPeriod(range);
        if (change != "same") backend.Publish(new BackendEvent.UsageChanged(queued));
        var first = model.Figures(now);
        Assert.Equal(change == "same" ? FiguresState.Current : FiguresState.Faded, first.State);
        Assert.Equal(change == "same" ? 7 : 1, first.Snapshot!.Total.Cost);
        held.SetResult(UsageJson(now, 8));
        WaitFor(() => model.Figures(now).Snapshot?.Total.Cost == 8);
        Assert.Equal(8, model.Figures(now).Snapshot!.Total.Cost);
    }

    [Fact]
    public void RevisitedPeriodKeepsItsOwnFiguresUntilTheRefreshAnswers()
    {
        var now = Local(29, 15, 42);
        var script = new Script { Usage = _ => Usage(now, 1) };
        var (model, backend) = Start(script, () => now);
        using var close = model;
        model.PanelOpening();
        var week = new UsageRange(Period.SevenDays);
        script.Usage = _ => Usage(now, 7);
        model.SelectPeriod(week);
        var query = model.SelectionQuery;
        void Report(ActivityData? data) =>
            backend.Publish(new BackendEvent.ActivityChanged(new(query, new([], []), data)));
        Report(new(420, 840, [], 2, now.AddDays(-10)));
        // A subsequent activity refresh failed after we had shown seven minutes.
        Report(null);
        model.SelectPeriod(UsageRange.Today);
        now = now.AddMinutes(6);
        var held = new TaskCompletionSource<System.Text.Json.JsonElement>();
        script.Usage = _ => held.Task;
        var frames = new List<(FiguresState State, double? Cost, long? Active, bool Loading)>();
        model.Changed += () =>
        {
            var figures = model.Figures(now);
            var activity = model.Activity();
            frames.Add((figures.State, figures.Snapshot?.Total.Cost, activity.Report?.Summary?.ActiveSeconds, activity.Loading));
        };
        model.SelectPeriod(week);
        Assert.Equal((FiguresState.Current, 7d, 420L, false), Assert.Single(frames));
        Report(new(480, 960, [], 2, now.AddDays(-10)));
        using var finished = new ManualResetEventSlim();
        ((Inline)SynchronizationContext.Current!).Completed = finished.Set;
        held.SetResult(UsageJson(now, 8));
        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));
        ((Inline)SynchronizationContext.Current!).Completed = null;
        Assert.Equal((FiguresState.Current, 8d, 480L, false), frames[^1]);
        Assert.All(frames, frame => Assert.True(frame.State == FiguresState.Current && !frame.Loading));
    }

    [Fact]
    public void PrefetchedThirtyDaysShowsAllThreeFiguresInTheSelectionNotification()
    {
        var now = Local(29, 15, 42);
        var script = new Script();
        var (model, backend) = Start(script, () => now);
        using var close = model;
        model.PanelOpening();
        var range = new UsageRange(Period.ThirtyDays);
        var query = new UsageQuery.Days(30);
        const int count = 14400;
        var buckets = Enumerable.Range(0, count).Select(i =>
        {
            var hour = Local(29, 15, 0).AddHours(-(i / 22));
            long tokens = 38_000_000_000L / count + (i < 38_000_000_000L % count ? 1 : 0);
            int cents = 1_561_900 / count + (i < 1_561_900 % count ? 1 : 0);
            return $$"""{"source":"codex","model":"m{{i % 5}}","project":"p","hostname":"h{{i % 22}}","bucketStart":"{{hour:O}}","inputTokens":{{tokens}},"outputTokens":0,"cachedInputTokens":0,"reasoningOutputTokens":0,"totalTokens":{{tokens}},"estimatedCost":{{(cents / 100m).ToString(System.Globalization.CultureInfo.InvariantCulture)}}}""";
        });
        var data = J("{\"desktopReadId\":17,\"hasAnyData\":true,\"buckets\":[" + string.Join(",", buckets) + "]}");
        var usage = Typed(data, b => b.FetchUsageAsync(query));
        var samples = Enumerable.Range(0, 30).Select(i => new ActivitySample(now.AddDays(-i), 240, 480)).ToArray();
        var activity = new ActivitySnapshot(query, new([], []), new(7200, 14400, samples, 2, now.AddDays(-31)), DesktopReadId: 18);

        int changes = 0;
        model.Changed += () => changes++;
        using var prepared = new ManualResetEventSlim();
        var context = (Inline)SynchronizationContext.Current!;
        context.Completed = prepared.Set;
        backend.Publish(new BackendEvent.ShortcutReady(new(script.Context, Usage: new(query, usage))));
        Assert.True(prepared.Wait(TimeSpan.FromSeconds(5)));
        context.Completed = null;
        backend.Publish(new BackendEvent.ShortcutReady(new(script.Context, Activity: activity)));
        Assert.Equal(0, changes);

        var watch = new System.Diagnostics.Stopwatch();
        bool selected = false, sentKnownId = false;
        string[]? firstDraw = null;
        bool allDrawnBeforeCommand = true;
        double numberMs = 0, activityMs = 0, replyMs = 0;
        model.Changed += () =>
        {
            if (!watch.IsRunning || firstDraw != null || model.Panel.Range != range) return;
            var figures = model.Figures(now);
            var shown = new RecentUsageFigures(figures.Snapshot?.Total, model.Activity().Report?.Summary, model.Panel);
            if (figures.State != FiguresState.Current || shown.Text(Hero.Cost) != "$15619.0" || shown.Text(Hero.ActiveTime) != "2.0h") return;
            allDrawnBeforeCommand &= !selected;
            firstDraw = [shown.Text(Hero.Cost), shown.Text(Hero.Token), shown.Text(Hero.ActiveTime)];
            numberMs = watch.Elapsed.TotalMilliseconds;
        };
        backend.Respond = (name, args) =>
        {
            if (name == "get_app_status") return Task.FromResult(Status(script.Key));
            Assert.Equal("select_period", name);
            if (args.GetProperty("query").GetProperty("kind").GetString() != "days") return Usage(now, 1);
            selected = true;
            sentKnownId = args.TryGetProperty("knownReadId", out var id) && id.GetUInt64() == 17;
            var start = watch.Elapsed;
            backend.Publish(new BackendEvent.ActivityChanged(activity));
            activityMs = (watch.Elapsed - start).TotalMilliseconds;
            replyMs = watch.Elapsed.TotalMilliseconds;
            return Task.FromResult(sentKnownId ? J("null") : data);
        };
        for (int i = 0; i < 6; i++)
        {
            firstDraw = null;
            selected = false;
            now = now.AddSeconds(7);
            watch.Restart();
            model.SelectPeriod(range);
            watch.Stop();
            Assert.NotNull(firstDraw);
            Assert.Equal(["$15619.0", "38.0B", "2.0h"], firstDraw);
            Assert.True(selected);
            Console.WriteLine($"30D sample {i}: click-to-figures={numberMs:F3}ms reply-ready={replyMs:F3}ms activity-event={activityMs:F3}ms handler={watch.Elapsed.TotalMilliseconds:F3}ms");
            model.SelectPeriod(UsageRange.Today);
        }
        Assert.True(allDrawnBeforeCommand && sentKnownId);

        var held = new TaskCompletionSource<System.Text.Json.JsonElement>();
        backend.Respond = (name, _) => name == "get_app_status" ? Task.FromResult(Status(script.Key)) : held.Task;
        // The card has drawn today; a never-prefetched period keeps it faded while it waits.
        model.Figures(now);
        model.SelectPeriod(new UsageRange(Period.NinetyDays));
        Assert.Equal(FiguresState.Faded, model.Figures(now).State);
        Assert.True(model.Activity().Loading);
        prepared.Reset();
        context.Completed = prepared.Set;
        held.SetResult(UsageJson(now, 9));
        Assert.True(prepared.Wait(TimeSpan.FromSeconds(5)));
        context.Completed = null;
        Assert.Equal(FiguresState.Current, model.Figures(now).State);
        Assert.Equal(9, model.Figures(now).Snapshot!.Total.Cost);
    }

    private sealed class Inline : SynchronizationContext
    {
        public Action? Completed;
        public override void OperationCompleted() => Completed?.Invoke();
        public override void Post(SendOrPostCallback d, object? state) => d(state);
        public override void Send(SendOrPostCallback d, object? state) => d(state);
    }

    [Fact]
    public void LateShortcutFromThePreviousAccountCannotWarmTheNewAccountsPeriod()
    {
        var now = Local(29, 15, 42);
        var script = new Script();
        var (model, backend) = Start(script, () => now);
        using var close = model;
        model.PanelOpening();
        var oldContext = script.Context;
        script.Key = "vu-****bbbb";
        model.PanelOpening();
        Assert.NotEqual(oldContext, script.Context);
        var query = new UsageQuery.Days(7);
        backend.Publish(new BackendEvent.ShortcutReady(new(oldContext, Usage: new(query,
            Typed(UsageJson(now, 123), b => b.FetchUsageAsync(query))))));
        backend.Publish(new BackendEvent.ShortcutReady(new(oldContext, Activity: new(query, new([], []),
            new(72, 144, [], 2, now.AddDays(-10))))));
        script.Usage = _ => Task.FromException<System.Text.Json.JsonElement>(new BackendException(new("backend", "读取失败")));
        model.SelectPeriod(new UsageRange(Period.SevenDays));
        Assert.Equal(FiguresState.Unavailable, model.Figures(now).State);
        Assert.Null(model.Activity().Report);
    }

    /// <summary>
    /// Scripted bucket reads for the shell: opening reports an event,
    /// selecting a period returns its result, and identical pending reads share it.
    /// </summary>
    private sealed class Script
    {
        public string Key = "vu-****aaaa";
        public long Context;
        public bool DeferOpenResult;
        public Func<string, Task<System.Text.Json.JsonElement>>? Usage;
        public Task<System.Text.Json.JsonElement>? Status;
        /// <summary>Requests to the service, by query.</summary>
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Reads = new();
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Commands = new();
        /// <summary>The filters each command sent, as JSON.</summary>
        public readonly List<string> SentFilters = [];
        public readonly Dictionary<string, Task<System.Text.Json.JsonElement>> Pending = new();
        public (string Account, string Query, System.Text.Json.JsonElement Data, DateTimeOffset At)? Recent;
        public int TotalReads => Reads.Values.Sum();
    }

    private static System.Text.Json.JsonElement J(string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static string Bucket(DateTimeOffset start, double cost) =>
        $$"""{"source":"codex","model":"gpt","project":"p","hostname":"h","bucketStart":"{{start.ToUniversalTime():yyyy-MM-dd'T'HH:mm:ss'Z'}}","inputTokens":10,"outputTokens":5,"cachedInputTokens":5,"reasoningOutputTokens":0,"totalTokens":20,"estimatedCost":{{cost}}}""";

    private static System.Text.Json.JsonElement UsageJson(DateTimeOffset start, double cost) =>
        J($$"""{"buckets":[{{Bucket(start, cost)}}],"hasAnyData":true}""");

    private static Task<System.Text.Json.JsonElement> Usage(DateTimeOffset start, double cost) => Task.FromResult(UsageJson(start, cost));

    private static System.Text.Json.JsonElement Snapshot(string query, System.Text.Json.JsonElement data) =>
        J($$"""{"query":{{query}},"data":{{data.GetRawText()}}}""");

    /// <summary>A typed snapshot or error read through a throwaway fake (the wire format is the backend's own).</summary>
    private static T Typed<T>(System.Text.Json.JsonElement element, Func<FakeBackend, Task<T>> read)
    {
        using var parser = new FakeBackend(new SynchronizationContext());
        parser.Respond = (_, _) => Task.FromResult(element);
        return read(parser).GetAwaiter().GetResult();
    }

    private static (AppModel Model, FakeBackend Backend) Start(Script script, Func<DateTimeOffset> clock, bool autostart = false, bool classic = false)
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        SynchronizationContext.SetSynchronizationContext(new Inline());
        var backend = new FakeBackend(SynchronizationContext.Current);
        backend.Respond = (name, args) =>
        {
            script.Commands.AddOrUpdate(name, 1, (_, n) => n + 1);
            if (args.TryGetProperty("context", out var context)) script.Context = context.GetInt64();
            if (args.TryGetProperty("filters", out var filters)) script.SentFilters.Add(filters.GetRawText());
            return name switch
            {
                "get_app_status" => script.Status ?? Task.FromResult(Status(script.Key)),
                "get_settings" => Task.FromResult(J("""{"showCostInTray":true,"showTokensInTray":false,"codexRateLimitEnabled":true,"claudeRateLimitEnabled":false,"selectedQuotaProductIds":["codex"],"quotaProductOrder":["codex"],"quotaSelectedTabId":null,"quotaSelectionInitialized":true,"zCodeQuotaRegion":"bigModel","egressMode":"auto"}""")),
                "get_cached_rate_limits" => Task.FromResult(J("""{"snapshots":[],"refreshing":false,"providers":[]}""")),
                "get_sync_state" => Task.FromResult(J("""{"status":"idle"}""")),
                "get_quota_products" => Task.FromResult(J("[]")),
                "cached_usage" => Task.FromResult(script.Recent is { } r && r.Account == script.Key ? Snapshot(r.Query, r.Data) : J("null")),
                "panel_opened" when script.DeferOpenResult => Task.FromResult(J("null")),
                "panel_opened" => Opened(script, backend, args.GetProperty("query").GetRawText(), clock),
                "select_period" => Selected(args.GetProperty("query").GetRawText()),
                _ => Task.FromResult(J("null")),
            };
        };
        var model = new AppModel(backend, autostart, new StylePreference(classic)) { Clock = clock };
        model.StartAsync().GetAwaiter().GetResult();
        return (model, backend);

        Task<System.Text.Json.JsonElement> Selected(string query)
        {
            if (script.Pending.TryGetValue(query, out var pending) && !pending.IsCompleted) return pending;
            return script.Pending[query] = Read(script, backend, query, clock);
        }
    }

    private static System.Text.Json.JsonElement Status(string key, string server = "https://example.invalid", bool configured = true) =>
        J($$"""{"configured":{{(configured ? "true" : "false")}},"hostname":"h","apiUrl":"{{server}}","version":"0.8.0","isDev":false,"runtimeAvailable":true,"testDiagnosticsAvailable":false,"updatesAvailable":false,"apiKeyDisplay":"{{key}}"}""");

    private static Task<System.Text.Json.JsonElement> Opened(Script script, FakeBackend backend, string query, Func<DateTimeOffset> clock)
    {
        _ = Refresh();
        return Task.FromResult(J("null"));

        async Task Refresh()
        {
            try
            {
                await Read(script, backend, query, clock);
            }
            catch (BackendException)
            {
                var typed = Typed(Snapshot(query, J("""{"buckets":[],"hasAnyData":false}""")), b => b.CachedUsageAsync())!;
                backend.Publish(new BackendEvent.UsageFailed(new UsageError(typed.Query, "读取失败")));
            }
        }
    }

    private static async Task<System.Text.Json.JsonElement> Read(Script script, FakeBackend backend, string query, Func<DateTimeOffset> clock)
    {
        if (script.Recent is { } r && r.Account == script.Key && r.Query == query && clock() - r.At < TimeSpan.FromSeconds(60))
            return r.Data;
        script.Reads.AddOrUpdate(query, 1, (_, n) => n + 1);
        var data = await (script.Usage?.Invoke(query) ?? Task.FromResult(J("""{"buckets":[],"hasAnyData":false}""")));
        script.Recent = (script.Key, query, data, clock());
        backend.Publish(new BackendEvent.UsageChanged(Typed(Snapshot(query, data), b => b.CachedUsageAsync())!));
        return data;
    }

    private static DateTimeOffset Local(int day, int hour, int minute) =>
        new(new DateTime(2026, 11, day, hour, minute, 0), TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 11, day, hour, minute, 0)));

    private static void WaitFor(Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++) Thread.Sleep(10);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task LinkingReadsTheCurrentSelectionWhileSyncIsStillRunning(bool relink, bool classic)
    {
        var now = Local(29, 15, 42);
        var script = new Script { Status = Task.FromResult(Status("old", configured: relink)), DeferOpenResult = true };
        var (model, backend) = Start(script, () => now, classic: classic);
        using var close = model;
        model.Panel.Range = new UsageRange(Period.SevenDays);
        model.SetFilters(new UsageFilters(new[] { "codex" }, new[] { "gpt" }, new[] { "h" }));
        model.PanelOpening();
        var reads = new List<System.Text.Json.JsonElement>();
        backend.Respond = (name, args) =>
        {
            if (name == "start_device_link") return Task.FromResult(J("""{"userCode":"SAMPLE"}"""));
            if (name == "get_app_status") return Task.FromResult(Status(relink ? "old" : "new"));
            if (name != "select_period") throw new InvalidOperationException(name);
            reads.Add(args);
            return Usage(now, 7);
        };
        await model.StartLinkAsync();
        backend.Publish(new BackendEvent.SyncChanged(new SyncState("syncing")));
        backend.Publish(new BackendEvent.DeviceLink(new DeviceLinkState("success")));
        backend.Publish(new BackendEvent.DeviceLink(new DeviceLinkState("success")));

        var request = Assert.Single(reads);
        Assert.Equal(7, request.GetProperty("query").GetProperty("days").GetInt32());
        Assert.Equal(classic, request.TryGetProperty("classic", out var style) && style.GetBoolean());
        var filters = request.GetProperty("filters");
        var sources = filters.GetProperty("sources").EnumerateArray();
        var hosts = filters.GetProperty("hostnames").EnumerateArray();
        // The same account again keeps the filters; a new one starts without any.
        if (relink && !classic)
        {
            Assert.Equal("codex", Assert.Single(sources).GetString());
            Assert.Equal("h", Assert.Single(hosts).GetString());
        }
        else
        {
            Assert.Empty(sources);
            Assert.Empty(hosts);
        }
        Assert.Equal("syncing", model.Sync.Status);
        if (classic) Assert.Equal(7, model.ClassicFigures().Total.Cost);
        else
        {
            Assert.Equal(FiguresState.Current, model.Figures(now).State);
            Assert.Equal(7, model.Figures(now).Snapshot!.Total.Cost);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TrayUsesStartupBucketsFromCacheOrEventAndFollowsTheSettings(bool alreadyCached)
    {
        var now = Local(29, 15, 42);
        var script = new Script();
        const string query = """{"kind":"days","days":1}""";
        var data = J($$"""{"buckets":[{{Bucket(Local(28, 23, 0), 99)}},{{Bucket(Local(29, 9, 0), 7.5)}}],"hasAnyData":true}""");
        if (alreadyCached) script.Recent = (script.Key, query, data, now);
        var (model, backend) = Start(script, () => now, autostart: true);
        using var close = model;
        if (!alreadyCached)
        {
            // Rust can announce syncing before its worker passes the proxy wait.
            backend.Publish(new BackendEvent.SyncChanged(new SyncState("syncing")));
            Assert.Equal(AppIdentity.Product, model.TrayTooltip());
            backend.Publish(new BackendEvent.UsageChanged(Typed(Snapshot(query, data), b => b.CachedUsageAsync())!));
            Assert.EndsWith("同步中…", model.TrayTooltip());
            backend.Publish(new BackendEvent.SyncChanged(new SyncState("idle")));
        }
        // The panel starts on 24H, which the cached read answers: both buckets.
        Assert.Equal(AppIdentity.Product + " · $106.50", model.TrayTooltip());
        var settings = model.Settings!;
        backend.Publish(new BackendEvent.SettingsChanged(settings with { ShowCostInTray = false, ShowTokensInTray = true }));
        Assert.Equal(AppIdentity.Product + " · 40 tokens", model.TrayTooltip());
        backend.Publish(new BackendEvent.SettingsChanged(settings with { ShowTokensInTray = true }));
        Assert.Equal(AppIdentity.Product + " · $106.50 · 40 tokens", model.TrayTooltip());
        backend.Publish(new BackendEvent.SettingsChanged(settings with { ShowCostInTray = false }));
        backend.Publish(new BackendEvent.SyncChanged(new SyncState("syncing")));
        Assert.Equal(AppIdentity.Product + " · 同步中…", model.TrayTooltip());
        backend.Publish(new BackendEvent.SyncChanged(new SyncState("error", "同步失败：网络超时")));
        Assert.EndsWith("同步失败：网络超时", model.TrayTooltip());
        backend.Publish(new BackendEvent.SyncChanged(new SyncState("error", "系统代理没响应，已暂停同步", Paused: true)));
        Assert.EndsWith("系统代理没响应，已暂停同步", model.TrayTooltip());
        backend.Publish(new BackendEvent.SyncChanged(new SyncState("success", null, (ulong)now.AddMinutes(-3).ToUnixTimeMilliseconds())));
        Assert.EndsWith("上次同步 3 分钟前", model.TrayTooltip());
        Assert.False(script.Commands.ContainsKey("panel_opened"));
        Assert.False(script.Commands.ContainsKey("fetch_usage"));
        Assert.Equal(0, script.TotalReads);

        backend.Publish(new BackendEvent.SettingsChanged(settings));
        model.SetFilters(new UsageFilters(sources: ["cursor"]));
        script.Usage = _ => Usage(Local(28, 12, 0), 19);
        model.SelectPeriod(new UsageRange(Period.SevenDays));
        Assert.Equal(0, model.Figures(now).Snapshot!.Total.Cost);
        Assert.Contains("$19.00", model.TrayTooltip());
        backend.Publish(new BackendEvent.UsageChanged(Typed(Snapshot("""{"kind":"days","days":7}""",
            UsageJson(Local(28, 12, 0), 23)), b => b.CachedUsageAsync())!));
        Assert.Contains("$23.00", model.TrayTooltip());
    }

    [Fact]
    public void TrayCountsTheNewDayFromTheExistingSyncReadWhileThePanelStaysHidden()
    {
        var now = Local(28, 23, 50);
        var script = new Script { Usage = _ => Usage(Local(28, 22, 0), 30) };
        var (model, backend) = Start(script, () => now);
        using var close = model;
        model.Panel.Range = UsageRange.Today;
        model.PanelOpening();
        Assert.Contains("$30.00", model.TrayTooltip());
        var lastQuery = script.Recent!.Value.Query;
        now = Local(29, 1, 20);
        Assert.DoesNotContain("$30.00", model.TrayTooltip());
        var data = J($$"""{"buckets":[{{Bucket(Local(28, 22, 0), 30)}},{{Bucket(Local(29, 1, 0), 4)}}],"hasAnyData":true}""");
        backend.Publish(new BackendEvent.UsageChanged(Typed(Snapshot(lastQuery, data), b => b.CachedUsageAsync())!));
        Assert.Equal(AppIdentity.Product + " · $4.00", model.TrayTooltip());
        Assert.Equal(1, script.TotalReads);
    }

    [Theory]
    [InlineData(Period.Today)]
    [InlineData(Period.RollingDay)]
    public void PastMidnightTheOpenPanelReadsTheNewDay(Period period)
    {
        var now = Local(28, 23, 50);
        var script = new Script();
        script.Usage = _ => now.Day == 28 ? Usage(Local(28, 23, 0), 7.5) : Usage(Local(29, 0, 0), 2.5);
        var (model, backend) = Start(script, () => now);
        using var _ = backend;
        model.Panel.Range = new UsageRange(period);
        model.PanelOpening();
        var before = model.Figures(now);
        Assert.Equal(FiguresState.Current, before.State);
        Assert.Equal(7.5, before.Snapshot!.Total.Cost);

        // Past midnight, before the panel's clock ticks: not today's figures, and no 「$0 暂无数据」.
        now = Local(29, 0, 5);
        var after = model.Figures(now);
        Assert.Equal(FiguresState.Loading, after.State);
        Assert.Null(after.Snapshot);

        // The tick reads the period again, once, and the new day's figures show.
        model.PanelClockTick();
        model.PanelClockTick();
        var newDay = model.Figures(now);
        Assert.Equal(FiguresState.Current, newDay.State);
        Assert.Equal(2.5, newDay.Snapshot!.Total.Cost);
        Assert.Equal(2, script.TotalReads);
    }

    /// <summary>
    /// The tick that finds a new day tells the cards at once (#161): the panel's
    /// clock no longer redraws them, so 今天 shows the wait, not yesterday's figures
    /// until the reply comes.
    /// </summary>
    [Fact]
    public void PastMidnightTheTickRedrawsTheCardsBeforeTheReply()
    {
        var now = Local(28, 23, 50);
        var script = new Script();
        script.Usage = _ => now.Day == 28 ? Usage(Local(28, 23, 0), 7.5) : Usage(Local(29, 0, 0), 2.5);
        var (model, backend) = Start(script, () => now);
        using var _ = backend;
        model.Panel.Range = new UsageRange(Period.Today);
        model.PanelOpening();
        now = Local(29, 0, 5);
        var drawn = new List<(bool UsageOnly, FiguresState State, double? Cost)>();
        model.PanelChanged += area =>
        {
            var figures = model.Figures(now);
            drawn.Add((area == PanelArea.Usage, figures.State, figures.Snapshot?.Total.Cost));
        };
        model.PanelClockTick();
        Assert.NotEmpty(drawn);
        Assert.Equal((true, FiguresState.Loading, (double?)null), drawn[0]);
        Assert.DoesNotContain(drawn, d => d.Cost == 7.5);
    }

    [Fact]
    public void AnotherAccountNeverShowsThePreviousFigures()
    {
        var now = Local(29, 15, 42);
        var script = new Script();
        script.Usage = _ => Usage(Local(29, 14, 0), 9);
        var (model, backend) = Start(script, () => now);
        using var _ = backend;
        model.PanelOpening();
        Assert.Equal(FiguresState.Current, model.Figures(now).State);
        model.SetFilters(new UsageFilters(["codex"], ["gpt"], ["h"]));

        // The CLI links another account through the shared config; its first read fails.
        script.Key = "vu-****bbbb";
        script.Usage = _ => Task.FromException<System.Text.Json.JsonElement>(new BackendException(new("backend", "读取失败")));
        model.PanelOpening();
        var figures = model.Figures(now);
        Assert.Equal(FiguresState.Unavailable, figures.State);
        Assert.Null(figures.Snapshot);
        // Nothing picked on the previous account narrows this one's figures, or reaches its server.
        AssertNoFilters(model);
        Assert.Equal(NoFilters, script.SentFilters[^1]);
    }

    private const string NoFilters = """{"sources":[],"hostnames":[]}""";

    private static void AssertNoFilters(AppModel model)
    {
        Assert.Empty(model.Panel.Filters.Sources);
        Assert.Empty(model.Panel.Filters.Models);
        Assert.Empty(model.Panel.Filters.Hostnames);
        Assert.Null(model.Panel.SelectedSubscription);
        Assert.False(model.ClassicFilters.Active);
    }

    /// <summary>A panel left open on 24H with 7D read as well and filters picked, for an account the CLI is about to replace.</summary>
    private static (AppModel Model, FakeBackend Backend) OpenWithTwoPeriodsRead(Script script, DateTimeOffset now, bool classic = false)
    {
        script.Usage = query => Usage(now.AddHours(-1), query.Contains("\"days\":7") ? 70 : 9);
        var (model, backend) = Start(script, () => now, classic: classic);
        model.PanelOpening();
        model.SelectPeriod(new UsageRange(Period.SevenDays));
        model.SelectPeriod(new UsageRange(Period.RollingDay));
        if (classic) model.ClassicFilters[ClassicDimension.Terminal].Add("h");
        else model.SetFilters(new UsageFilters(["codex"], ["gpt"], ["h"]));
        script.SentFilters.Clear();
        script.Commands.Clear();
        return (model, backend);
    }

    /// <summary>
    /// #134: the CLI links another account, or the same one on another server, while the panel stays
    /// open. A period read before the change must not show the previous account's figures.
    /// </summary>
    [Theory]
    [InlineData("account", false)]
    [InlineData("server", false)]
    [InlineData("account", true)]
    public void APeriodPickedAfterTheAccountChangedNeverDrawsThePreviousAccounts(string change, bool classic)
    {
        var now = Local(29, 15, 42);
        var script = new Script();
        var (model, backend) = OpenWithTwoPeriodsRead(script, now, classic);
        using var _ = backend;
        var next = change == "account" ? Status("vu-****bbbb") : Status(script.Key, "https://other.invalid");
        var status = new TaskCompletionSource<System.Text.Json.JsonElement>();
        script.Status = status.Task;
        script.Key = change == "account" ? "vu-****bbbb" : script.Key;
        script.Recent = null;
        var held = new TaskCompletionSource<System.Text.Json.JsonElement>();
        script.Usage = _ => held.Task;
        var frames = new System.Collections.Concurrent.ConcurrentQueue<(FiguresState State, double? Cost, double Classic)>();
        model.Changed += () =>
        {
            var figures = model.Figures(now);
            frames.Enqueue((figures.State, figures.Snapshot?.Total.Cost, model.ClassicFigures().Total.Cost));
        };

        var week = new UsageRange(Period.SevenDays);
        model.SelectPeriod(week);
        // Until the account is known the panel stays as it was: neither the kept figures nor loading blocks.
        Assert.Empty(frames);
        Assert.Equal(Period.RollingDay, model.Panel.Range.Period);
        Assert.Empty(script.SentFilters);

        status.SetResult(next);
        WaitFor(() => !frames.IsEmpty && script.SentFilters.Count > 0);
        Assert.Equal(week, model.Panel.Range);
        Assert.All(frames, f => Assert.Equal((FiguresState.Loading, (double?)null, 0d), f));
        AssertNoFilters(model);
        Assert.Equal([NoFilters], script.SentFilters);

        held.SetResult(UsageJson(now.AddHours(-1), 4));
        WaitFor(() => model.Figures(now).State == FiguresState.Current);
        Assert.Equal(4, model.Figures(now).Snapshot!.Total.Cost);
        Assert.DoesNotContain(frames, f => f.Cost is 70 or 9 || f.Classic is 70 or 9);
    }

    [Fact]
    public void TheLastPeriodClickedWinsWhateverOrderTheAccountChecksAnswer()
    {
        var now = Local(29, 15, 42);
        var script = new Script();
        var (model, backend) = OpenWithTwoPeriodsRead(script, now);
        using var _ = backend;
        var first = new TaskCompletionSource<System.Text.Json.JsonElement>();
        var second = new TaskCompletionSource<System.Text.Json.JsonElement>();
        script.Status = first.Task;
        model.SelectPeriod(new UsageRange(Period.SevenDays));
        script.Status = second.Task;
        model.SelectPeriod(new UsageRange(Period.ThirtyDays));
        second.SetResult(Status(script.Key));
        WaitFor(() => model.Panel.Range.Period == Period.ThirtyDays);
        first.SetResult(Status(script.Key));
        Thread.Sleep(50);
        Assert.Equal(Period.ThirtyDays, model.Panel.Range.Period);
        Assert.Equal(1, script.Commands["select_period"]);
    }

    /// <summary>
    /// A period is clicked and, before its account check answers, the last click goes back to the
    /// period shown: that one stays, and the dropped one is not read. The classic panel comes back
    /// through its period strip (「自定义」 opens the dates applied before) or through 「应用」.
    /// </summary>
    [Theory]
    [InlineData("new")]
    [InlineData("classic")]
    [InlineData("classic-custom")]
    [InlineData("classic-apply")]
    public void GoingBackToThePeriodShownDropsTheOneStillBeingChecked(string panel)
    {
        var now = Local(29, 15, 42);
        var script = new Script();
        var (model, backend) = OpenWithTwoPeriodsRead(script, now, classic: panel != "new");
        using var _ = backend;
        if (panel is "classic-custom" or "classic-apply")
            model.ApplyClassicRange(new UsageRange(new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 25)));
        var shown = model.Panel.Range;
        script.Commands.Clear();
        var status = new TaskCompletionSource<System.Text.Json.JsonElement>();
        script.Status = status.Task;

        var other = new UsageRange(Period.NinetyDays);
        if (panel == "new") model.SelectPeriod(other);
        else Assert.True(model.ClickClassicPeriod(other));
        if (panel == "new") model.SelectPeriod(shown);
        else if (panel == "classic-apply") model.ApplyClassicRange(shown);
        else Assert.False(model.ClickClassicPeriod(shown));
        Assert.Equal(1, script.Commands["get_app_status"]);

        status.SetResult(Status(script.Key));
        Thread.Sleep(50);
        Assert.Equal(shown, model.Panel.Range);
        Assert.DoesNotContain(script.Reads.Keys, query => query.Contains("\"days\":90"));
        // 「应用」 on the same dates reads them again, as before.
        Assert.Equal(panel == "classic-apply" ? 1 : 0, script.Commands.GetValueOrDefault("select_period"));

        // The dropped period can be picked again.
        model.SelectPeriod(other);
        WaitFor(() => model.Panel.Range == other);
    }

    /// <summary>The change is first noticed by a click on a filter: the pick belongs to the previous account too.</summary>
    [Fact]
    public void AFilterPickedAfterTheAccountChangedIsDroppedAndNotSent()
    {
        var now = Local(29, 15, 42);
        var script = new Script();
        var (model, backend) = OpenWithTwoPeriodsRead(script, now);
        using var _ = backend;
        script.Key = "vu-****bbbb";
        script.Usage = _ => Usage(now.AddHours(-1), 4);
        model.SetFilters(new UsageFilters(["codex"], ["gpt"], ["h", "another"]));
        AssertNoFilters(model);
        Assert.False(script.Commands.ContainsKey("change_filters"));
        Assert.Equal([NoFilters], script.SentFilters);
        Assert.Equal(FiguresState.Current, model.Figures(now).State);
        Assert.Equal(4, model.Figures(now).Snapshot!.Total.Cost);
    }

    /// <summary>
    /// A finished sync brings the usage of the account the CLI synced. The panel takes that account
    /// up then, filters back at their defaults; for the same account it asks for nothing.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFinishedSyncTakesUpTheAccountTheCliLinked(bool changed)
    {
        var now = Local(29, 15, 42);
        var script = new Script();
        var (model, backend) = OpenWithTwoPeriodsRead(script, now);
        using var _ = backend;
        model.Panel.SelectedSubscription = VibeUsage.Display.Provider.Codex;
        if (changed) script.Key = "vu-****bbbb";
        script.Usage = _ => Usage(now.AddHours(-1), 4);
        backend.Publish(new BackendEvent.SyncChanged(new SyncState("syncing")));
        Assert.Empty(script.Commands);
        backend.Publish(new BackendEvent.SyncChanged(new SyncState("success")));
        Assert.Equal(1, script.Commands["get_app_status"]);
        if (changed)
        {
            AssertNoFilters(model);
            Assert.Equal([NoFilters], script.SentFilters);
            Assert.Equal(4, model.Figures(now).Snapshot!.Total.Cost);
        }
        else
        {
            Assert.Empty(script.SentFilters);
            Assert.Equal(["h"], model.Panel.Filters.Hostnames);
            Assert.Equal(VibeUsage.Display.Provider.Codex, model.Panel.SelectedSubscription);
            Assert.Equal(9, model.Figures(now).Snapshot!.Total.Cost);
        }
    }

    [Fact]
    public void ActivityUsesOnlyTheSelectedPeriodAndEffectiveToolsAndTerminals()
    {
        var now = Local(29, 15, 42);
        var script = new Script();
        var (model, backend) = Start(script, () => now);
        using var _ = backend;
        model.PanelOpening();
        var query = model.SelectionQuery;
        var data = new ActivityData(37, 74, [new(now, 37, 74)], 2, now.AddDays(-1));
        void Report(ActivityFilters filters, ActivityData? result) =>
            backend.Publish(new BackendEvent.ActivityChanged(new(query, filters, result)));

        Report(new([], []), data);
        Assert.Equal(37, model.Activity().Report?.Summary?.ActiveSeconds);
        model.SetFilters(new(models: ["gpt"]));
        Assert.False(script.Commands.ContainsKey("change_filters"));
        Assert.Equal(74, model.Activity().Report?.Summary?.WorkSeconds);
        model.SetFilters(new(["codex"], ["gpt"], ["machine"]));
        Assert.Equal(1, script.Commands["change_filters"]);
        Assert.True(model.Activity().Loading);
        Report(new([], []), data);
        Assert.Null(model.Activity().Report);
        Report(new(["codex"], ["machine"]), null);
        Assert.False(model.Activity().Loading);
        Assert.Null(model.Activity().Report);
        Assert.Equal(FiguresState.Current, model.Figures(now).State);
    }

    [Fact]
    public void TheAccountIsCheckedBeforeAnyFiguresShow()
    {
        var now = Local(29, 15, 42);
        var script = new Script();
        script.Usage = _ => Usage(Local(29, 14, 0), 9);
        var (model, backend) = Start(script, () => now);
        using var _ = backend;
        model.PanelOpening();
        Assert.Equal(FiguresState.Current, model.Figures(now).State);

        // The next open draws while get_app_status is still on its way: loading blocks, not the figures of before.
        var status = new TaskCompletionSource<System.Text.Json.JsonElement>();
        script.Status = status.Task;
        script.Key = "vu-****bbbb";
        script.Usage = _ => Usage(Local(29, 14, 0), 4);
        model.PanelOpening();
        Assert.Equal(FiguresState.Loading, model.Figures(now).State);
        int changes = 0;
        model.Changed += () => Interlocked.Increment(ref changes);
        status.SetResult(Status(script.Key));
        // The check's answer redraws, then the new account's figures arrive.
        WaitFor(() => Volatile.Read(ref changes) >= 2);
        var figures = model.Figures(now);
        Assert.Equal(FiguresState.Current, figures.State);
        Assert.Equal(4, figures.Snapshot!.Total.Cost);
    }

    [Fact]
    public void AnOpenAsksTheServiceOnceEvenWhenItFails()
    {
        var now = Local(29, 15, 42);
        var script = new Script();
        script.Usage = _ => Task.FromException<System.Text.Json.JsonElement>(new BackendException(new("backend", "读取失败")));
        var (model, backend) = Start(script, () => now);
        using var _ = backend;
        model.PanelOpening();
        Assert.Equal(FiguresState.Unavailable, model.Figures(now).State);
        Assert.Equal(1, script.TotalReads);
        Assert.False(script.Commands.ContainsKey("fetch_usage"));
    }

    [Fact]
    public void AResultTheBackendReusesWithoutAnEventStillShows()
    {
        var now = Local(29, 15, 42);
        var script = new Script();
        script.Usage = _ => Usage(Local(29, 14, 0), 9);
        var (model, backend) = Start(script, () => now);
        using var _ = backend;
        model.PanelOpening();
        Assert.Equal(FiguresState.Current, model.Figures(now).State);

        // Another account, which the backend read a moment ago (the panel never saw it): the open reuses it.
        script.Key = "vu-****bbbb";
        script.Recent = (script.Key, script.Recent!.Value.Query, UsageJson(Local(29, 14, 0), 6), now);
        int reads = script.TotalReads;
        model.PanelOpening();
        var figures = model.Figures(now);
        Assert.Equal(FiguresState.Current, figures.State);
        Assert.Equal(6, figures.Snapshot!.Total.Cost);
        Assert.Equal(reads, script.TotalReads);
    }

    [Fact]
    public void APeriodStillBeingReadIsNotAskedAgain()
    {
        var now = Local(29, 15, 42);
        var script = new Script();
        var held = new TaskCompletionSource<System.Text.Json.JsonElement>();
        script.Usage = query => query.Contains("\"days\":7") ? held.Task : Task.FromResult(J("""{"buckets":[],"hasAnyData":false}"""));
        var (model, backend) = Start(script, () => now);
        using var _ = backend;
        model.SelectPeriod(new UsageRange(Period.SevenDays));
        model.SelectPeriod(new UsageRange(Period.ThirtyDays));
        model.SelectPeriod(new UsageRange(Period.SevenDays));
        Assert.Equal(1, script.Reads.Where(r => r.Key.Contains("\"days\":7")).Sum(r => r.Value));
        Assert.True(model.UsageReadPending);
        held.SetResult(J($$"""{"buckets":[{{Bucket(Local(28, 0, 0), 3)}}],"hasAnyData":true}"""));
        WaitFor(() => model.Figures(now).State == FiguresState.Current);
        Assert.Equal(FiguresState.Current, model.Figures(now).State);
        Assert.Equal(1, script.Reads.Where(r => r.Key.Contains("\"days\":7")).Sum(r => r.Value));
    }

    [Fact]
    public void APeriodAnsweredLateNeverReplacesTheSelectedOne()
    {
        var now = Local(29, 15, 42);
        var script = new Script();
        var seven = new TaskCompletionSource<System.Text.Json.JsonElement>();
        var thirty = new TaskCompletionSource<System.Text.Json.JsonElement>();
        script.Usage = query => query.Contains("\"days\":7") ? seven.Task : query.Contains("\"days\":30") ? thirty.Task
            : Task.FromResult(J("""{"buckets":[],"hasAnyData":false}"""));
        var (model, backend) = Start(script, () => now);
        using var _ = backend;
        int changes = 0;
        model.Changed += () => Interlocked.Increment(ref changes);
        model.SelectPeriod(new UsageRange(Period.SevenDays));
        model.SelectPeriod(new UsageRange(Period.ThirtyDays));
        model.SelectPeriod(new UsageRange(Period.SevenDays));

        // 7D answers first, 30D after; each read's event and its command's answer both arrive.
        int before = Volatile.Read(ref changes);
        seven.SetResult(J($$"""{"buckets":[{{Bucket(Local(28, 0, 0), 3)}}],"hasAnyData":true}"""));
        WaitFor(() => Volatile.Read(ref changes) >= before + 2);
        Assert.Equal(3, model.Figures(now).Snapshot!.Total.Cost);
        before = Volatile.Read(ref changes);
        thirty.SetResult(J($$"""{"buckets":[{{Bucket(Local(10, 0, 0), 30)}}],"hasAnyData":true}"""));
        WaitFor(() => Volatile.Read(ref changes) >= before + 2);
        var figures = model.Figures(now);
        Assert.Equal(FiguresState.Current, figures.State);
        Assert.Equal(3, figures.Snapshot!.Total.Cost);

        // 30D's own result is kept for it.
        model.SelectPeriod(new UsageRange(Period.ThirtyDays));
        Assert.Equal(30, model.Figures(now).Snapshot!.Total.Cost);
    }
}
