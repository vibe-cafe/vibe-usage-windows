using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VibeUsage.App.Shell;
using VibeUsage.App.State;
using VibeUsage.Backend;
using Xunit;

namespace VibeUsage.App.Tests;

/// <summary>
/// Which part of the panel each backend event reaches (#163; Mac: only the
/// views that read what changed). The panel redraws only those parts.
/// </summary>
public class PanelAreaTests
{
    private sealed class Inline : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => callback(state);
    }

    private static async Task<(AppModel Model, FakeBackend Backend, List<PanelArea> Areas, Func<int> Changed)> Start()
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var backend = DemoBackend.Create(DemoScenario.Subscriptions, new Inline());
        var model = new AppModel(backend);
        await model.StartAsync();
        var areas = new List<PanelArea>();
        int changed = 0;
        model.PanelChanged += areas.Add;
        model.Changed += () => changed++;
        return (model, backend, areas, () => changed);
    }

    [Fact]
    public async Task ASyncStateReachesTheFooterAlone()
    {
        var (model, backend, areas, _) = await Start();
        using var _m = model;
        using var _b = backend;
        backend.Publish(new BackendEvent.SyncChanged(new SyncState("syncing")));
        Assert.Equal([PanelArea.Footer], areas);
    }

    [Fact]
    public async Task AReadingReachesTheQuotaCardAlone()
    {
        var (model, backend, areas, _) = await Start();
        using var _m = model;
        using var _b = backend;
        Quota[] rows = [new(Provider.Codex, new("ok"), FiveHour: new(40, WindowDuration: 18000))];
        backend.Publish(new BackendEvent.QuotasChanged(new(rows, false, [])));
        Assert.Equal([PanelArea.Quotas], areas);
    }

    [Fact]
    public async Task AnUpdateOfferReachesTheHeaderAlone()
    {
        var (model, backend, areas, _) = await Start();
        using var _m = model;
        using var _b = backend;
        backend.Publish(new BackendEvent.UpdateAvailable(new UpdateInfo("99.0.0", "https://example.invalid/setup.exe")));
        Assert.Equal([PanelArea.Header], areas);
    }

    [Fact]
    public async Task ASettingReachesOnlyWhatDrawsFromIt()
    {
        var (model, backend, areas, changed) = await Start();
        using var _m = model;
        using var _b = backend;
        var settings = model.Settings!;

        backend.Publish(new BackendEvent.SettingsChanged(settings = settings with { QuotaDisplayMode = QuotaDisplayMode.Remaining }));
        Assert.Equal(PanelArea.Quotas, areas.Last());

        backend.Publish(new BackendEvent.SettingsChanged(settings = settings with { SelectedQuotaProductIds = settings.SelectedQuotaProductIds.Skip(1).ToArray() }));
        Assert.Equal(PanelArea.Quotas | PanelArea.Usage, areas.Last());

        // A setting the panel does not draw from: Settings and the tray tip hear it, the panel does not.
        int count = areas.Count, heard = changed();
        backend.Publish(new BackendEvent.SettingsChanged(settings = settings with { AutoCheckUpdates = !settings.AutoCheckUpdates }));
        Assert.Equal(count, areas.Count);
        Assert.Equal(heard + 1, changed());

        backend.Publish(new BackendEvent.SettingsChanged(settings with { ShowQuotaSection = !settings.ShowQuotaSection }));
        Assert.Equal(PanelArea.All, areas.Last());
    }

    [Fact]
    public async Task ARefreshThatMovesOneReadingChangesThatRowInPlace()
    {
        // Scene 07 (CI's Q12h): 「刷新额度」 answers with Codex's 5h at 93% instead of 88%. Only the quota
        // card hears it, its frame stays (no redraw), and only Codex's row changes inside.
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var backend = DemoBackend.Create(new DemoScenario("07"), new Inline());
        using var model = new AppModel(backend);
        await model.StartAsync();
        var areas = new List<PanelArea>();
        model.PanelChanged += areas.Add;
        var done = new TaskCompletionSource();
        backend.Subscribe(e =>
        {
            if (e is BackendEvent.QuotasChanged { Value.Refreshing: false }) done.TrySetResult();
        });
        var now = DemoUsage.FixedNow(TimeZoneInfo.Local);
        var before = model.QuotaDisplay(now);
        model.RefreshQuotas(null);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var after = model.QuotaDisplay(now);

        Assert.All(areas, a => Assert.Equal(PanelArea.Quotas, a));
        Assert.Equal(Panel.QuotaClock.Structure(before, foldOpen: true), Panel.QuotaClock.Structure(after, foldOpen: true));
        var changed = Panel.QuotaClock.DrawnRows(after, foldOpen: true)
            .Zip(Panel.QuotaClock.DrawnRows(before, foldOpen: true))
            .Where(p => Panel.QuotaClock.RowContent(p.First, busy: false) != Panel.QuotaClock.RowContent(p.Second, busy: false))
            .Select(p => p.First.Provider).ToArray();
        Assert.Equal([VibeUsage.Display.Provider.Codex], changed);
        var codex = after.Subscriptions.Single(r => r.Provider == VibeUsage.Display.Provider.Codex);
        Assert.Contains("5h 已用 93%", codex.AccessibilityLabel(TimeZoneInfo.Local));
        Assert.Contains("5h 已用 88%", before.Subscriptions.Single(r => r.Provider == VibeUsage.Display.Provider.Codex).AccessibilityLabel(TimeZoneInfo.Local));
    }

    [Fact]
    public async Task AUsageReadingReachesTheFiguresAlone()
    {
        // Mac ModernRecentUsageBody works its figures out again; the card's controls stay (#163).
        var (model, backend, areas, _) = await Start();
        using var _m = model;
        using var _b = backend;
        var query = model.SelectionQuery;
        backend.Publish(new BackendEvent.UsageChanged(new UsageSnapshot(query, new UsageData([], false))));
        Assert.Equal([PanelArea.UsageData], areas);
        areas.Clear();
        backend.Publish(new BackendEvent.UsageFailed(new UsageError(query, "读取失败")));
        Assert.Equal([PanelArea.UsageData], areas);
    }

    [Fact]
    public async Task ASyncReadsTheUsageAgainAndOnlyTheFiguresMove()
    {
        // win-details-many (CI's U19): the backend reads the panel's usage again after a sync,
        // and the scene's answer spends 10 % more. Only the figures hear it.
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var backend = DemoBackend.Create(new DemoScenario("win-details-many"), new Inline());
        using var model = new AppModel(backend);
        await model.StartAsync();
        model.PanelOpening();
        var now = model.Now;
        var before = model.Figures(now).Snapshot?.Total.Cost;
        var areas = new List<PanelArea>();
        model.PanelChanged += areas.Add;
        var reread = new TaskCompletionSource();
        backend.Subscribe(e =>
        {
            if (e is BackendEvent.UsageChanged) reread.TrySetResult();
        });
        model.TriggerSync();
        await reread.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var after = model.Figures(now).Snapshot?.Total.Cost;
        Assert.NotNull(before);
        Assert.Equal(before!.Value * 1.1, after!.Value, 4);
        Assert.Contains(PanelArea.UsageData, areas);
        Assert.DoesNotContain(areas, a => a.HasFlag(PanelArea.Usage));
    }

    [Fact]
    public async Task ChoosingWhatTheCardShowsStillDrawsItAgain()
    {
        var (model, backend, areas, _) = await Start();
        using var _m = model;
        using var _b = backend;
        model.SelectPeriod(new VibeUsage.Display.UsageRange(VibeUsage.Display.Period.SevenDays));
        Assert.Equal(PanelArea.Usage, areas.First());
        areas.Clear();
        model.ToggleHeroUnit();
        Assert.Equal([PanelArea.Usage], areas);
        areas.Clear();
        model.SetDistributionMetric(VibeUsage.Display.Metric.Cost);
        Assert.Equal([PanelArea.Usage], areas);
    }

    [Fact]
    public void SettingsAreasFollowWhatChanged()
    {
        var before = (true, (VibeUsage.Display.Provider?)null, "codex,claudeCode", "a", VibeUsage.Display.Hero.Cost);
        Assert.Equal(PanelArea.All, AppModel.SettingsAreas(true, before, before));
        Assert.Equal(PanelArea.None, AppModel.SettingsAreas(false, before, before));
        Assert.Equal(PanelArea.Usage, AppModel.SettingsAreas(false, before, before with { Item5 = VibeUsage.Display.Hero.Token }));
        Assert.Equal(PanelArea.All, AppModel.SettingsAreas(false, before, before with { Item2 = VibeUsage.Display.Provider.Codex }));
    }
}
