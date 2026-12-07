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
    public void SettingsAreasFollowWhatChanged()
    {
        var before = (true, (VibeUsage.Display.Provider?)null, "codex,claudeCode", "a", VibeUsage.Display.Hero.Cost);
        Assert.Equal(PanelArea.All, AppModel.SettingsAreas(true, before, before));
        Assert.Equal(PanelArea.None, AppModel.SettingsAreas(false, before, before));
        Assert.Equal(PanelArea.Usage, AppModel.SettingsAreas(false, before, before with { Item5 = VibeUsage.Display.Hero.Token }));
        Assert.Equal(PanelArea.All, AppModel.SettingsAreas(false, before, before with { Item2 = VibeUsage.Display.Provider.Codex }));
    }
}
