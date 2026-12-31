using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VibeUsage.App.Panel;
using VibeUsage.App.Shell;
using VibeUsage.App.State;
using VibeUsage.Backend;
using VibeUsage.Display;
using Xunit;
using B = VibeUsage.Backend;
using D = VibeUsage.Display;

namespace VibeUsage.App.Tests;

public class DisplayMappingTests
{
    private static D.QuotaSnapshot Map(string json) => DisplayMapping.Quota(Read(json));

    private static B.Quota Read(string json)
    {
        using var parser = new FakeBackend(new SynchronizationContext());
        using var doc = System.Text.Json.JsonDocument.Parse("[" + json + "]");
        var element = doc.RootElement.Clone();
        parser.Respond = (_, _) => Task.FromResult(element);
        return parser.GetRateLimitsAsync(false).GetAwaiter().GetResult()[0];
    }

    [Fact]
    public void CarriesWhatTheCardExplainsWith()
    {
        var s = Map("""
            {"provider":"codex","status":{"kind":"noData"},"source":"cache","emptyReason":"periodEnded",
             "liveFailure":{"code":"egressRegionUnsupported","region":"HK"},"signIn":"required"}
            """);
        Assert.Equal(D.QuotaSource.Cache, s.Source);
        Assert.Equal(D.EmptyReason.PeriodEnded, s.EmptyReason);
        Assert.Equal(D.Failure.EgressRegionUnsupported, s.LiveFailure);
        Assert.Equal("HK", s.EgressRegion);
        Assert.Equal(D.CursorSignIn.Required, s.SignIn);
        var http = Map("""{"provider":"codex","status":{"kind":"retryableError"},"liveFailure":{"code":"endpointHttpStatus","status":502}}""");
        Assert.Equal((D.Failure.EndpointHttpStatus, 502), (http.LiveFailure!.Value, http.HttpStatus!.Value));
    }

    [Fact]
    public void ClaudeOpusAndSonnetWindowsBecomeTheMacFields()
    {
        var s = Map("""
            {"provider":"claudeCode","status":{"kind":"ok"},"sevenDay":{"utilization":31},
             "meters":[{"id":"on-demand","label":"额外","utilization":18}],
             "modelScopedMeters":[{"id":"Fable","label":"Fable","utilization":12},
               {"id":"seven_day_opus","label":"Opus","utilization":61,"resetsAt":1800600000,"windowDuration":604800},
               {"id":"seven_day_sonnet","label":"Sonnet","utilization":9}]}
            """);
        Assert.Equal(["Fable"], s.ModelScopedMeters.Select(m => m.Label));
        Assert.Equal((61, 604_800d), (s.SevenDayOpus!.Utilization, s.SevenDayOpus.WindowSeconds!.Value));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_800_600_000), s.SevenDayOpus.ResetsAt);
        Assert.Equal(9, s.SevenDaySonnet!.Utilization);
        Assert.Equal(["on-demand"], s.Meters.Select(m => m.Id));
        Assert.Null(s.ExtraUsage);

        var plain = Map("""{"provider":"claudeCode","status":{"kind":"ok"},"sevenDay":{"utilization":31},"modelScopedMeters":[]}""");
        Assert.Null(plain.SevenDayOpus);
        Assert.Null(plain.SevenDaySonnet);
        Assert.Empty(plain.ModelScopedMeters);
        Assert.Empty(plain.Meters);
    }

    [Theory]
    [InlineData("claudeBinaryNotFound", D.Failure.ClaudeBinaryNotFound)]
    [InlineData("desktopMixedOrganizations", D.Failure.DesktopMixedOrganizations)]
    [InlineData("credentialStoreUnavailable", D.Failure.CredentialStoreUnavailable)]
    [InlineData("cliRuntimeMissing", D.Failure.CliRuntimeMissing)]
    [InlineData("proxyUnsupported", D.Failure.ProxyUnsupported)]
    [InlineData("proxyUnresolved", D.Failure.ProxyUnresolved)]
    public void FailureCodesShareTheLibrarysNames(string code, D.Failure expected) =>
        Assert.Equal(expected, DisplayMapping.Failure(code));

    [Theory]
    [InlineData("somethingNew")]
    [InlineData("ProxyUnsupported")]
    [InlineData("")]
    public void UnknownCodesAreNotGuessed(string code) => Assert.Null(DisplayMapping.Failure(code));

    [Fact]
    public void UnknownReasonsSourcesAndSignInsStayNull()
    {
        var s = Map("""{"provider":"cursor","status":{"kind":"noData"},"source":"elsewhere","emptyReason":"later","signIn":"maybe"}""");
        Assert.Null(s.Source);
        Assert.Null(s.EmptyReason);
        Assert.Null(s.SignIn);
    }
}

public class DemoSceneTests
{
    private static async Task<(FakeBackend Backend, QuotaPanelDisplay Display)> Load(string id)
    {
        var scene = DemoScenes.For(new DemoScenario(id));
        var backend = DemoBackend.Create(new DemoScenario(id), new SynchronizationContext());
        var settings = await backend.GetSettingsAsync();
        var cache = await backend.GetCachedRateLimitsAsync();
        var products = await backend.GetQuotaProductsAsync();
        var enabled = settings.SelectedQuotaProductIds.Select(DisplayMapping.Provider).ToArray();
        var refreshing = QuotaRefresh.Reading(cache, settings.SelectedQuotaProductIds)?.Select(DisplayMapping.Provider).ToHashSet();
        var detected = products.Where(p => p.IsDetected).Select(p => DisplayMapping.Provider(p.Provider)).ToHashSet();
        var display = new QuotaPanelDisplay(cache.Snapshots.Select(DisplayMapping.Quota).ToArray(), enabled, scene.Selected,
            DemoBackend.Find(backend)!.Now, refreshing, detected);
        return (backend, display);
    }

    [Fact]
    public void EverySceneHasItsOwnId() =>
        Assert.Equal(DemoScenes.All.Length, DemoScenes.All.Select(s => s.Id).Distinct().Count());

    [Fact]
    public async Task EverySceneReadsThroughTheContract()
    {
        foreach (var scene in DemoScenes.All)
        {
            var (backend, display) = await Load(scene.Id);
            using var _ = backend;
            Assert.Equal(scene.Subscriptions.Length, display.Overview.Total);
            if (scene.Selected is { } selected && scene.Subscriptions.Length > 1) Assert.Equal(selected, display.Selected);
            // A hovered row or popover belongs to an enabled subscription.
            foreach (var p in new[] { scene.HoveredRow, scene.HoveredBadge }.OfType<D.Provider>())
                Assert.Contains(p, display.Subscriptions.Select(s => s.Provider));
            if (scene.FoldOpen) Assert.NotNull(display.Overview.Remainder);
        }
    }

    [Theory]
    [InlineData("win-zcode-needs-key", "请在设置中配置 BigModel API Key", "需 Key")]
    [InlineData("win-pause-hk", "网络出口在香港，已暂停读取", "已暂停读取")]
    [InlineData("win-pause-proxy-unsupported", "代理无法照着走，已暂停读取", "已暂停读取")]
    [InlineData("win-pause-proxy-unresolved", "系统代理没响应，已暂停读取", "已暂停读取")]
    [InlineData("win-not-installed", "未检测到安装", "未检测到安装")]
    [InlineData("win-unknown", "没读到额度，原因未知", "无数据")]
    [InlineData("win-never-read", "尚未读取", "尚未读取")]
    [InlineData("win-agy-not-installed", "请安装 agy 或 Antigravity", "读取失败")]
    [InlineData("win-desktop-orgs", "Claude 桌面端记录涉及多个组织，账号不明确", "读取失败")]
    [InlineData("win-period-grok", "账期已结束 · 用一次 Grok 后更新", "周期已结束")]
    [InlineData("win-cursor-signin", "需要登录 Cursor", "需登录")]
    [InlineData("46", "正在读取…", null)]
    public async Task WindowsStatesSayWhatTheDocsSay(string id, string title, string? comment)
    {
        var (backend, display) = await Load(id);
        using var _ = backend;
        var scene = DemoScenes.For(new DemoScenario(id));
        // The Windows state scenes put up the provider's popover; 46 reads Cursor.
        var row = display.Subscriptions.Single(s => s.Provider == (scene.HoveredBadge ?? D.Provider.Cursor));
        Assert.Equal(title, row.DetailTitle);
        Assert.Equal(comment, row.Comment);
    }

    /// <summary>#210, both panels: the card and the footer name the unreadable system proxy, and numbers read before stay.</summary>
    [Theory]
    [InlineData("win-pause-proxy-unresolved", false)]
    [InlineData("win-pause-proxy-unresolved-kept", true)]
    [InlineData("classic-pause-proxy-unresolved", false)]
    [InlineData("classic-pause-proxy-unresolved-kept", true)]
    public async Task AnUnreadableSystemProxyIsNamedOnTheCardAndInTheFooter(string id, bool kept)
    {
        const string reason = "系统代理没响应，已暂停读取";
        var (backend, display) = await Load(id);
        using var _ = backend;
        var row = display.Subscriptions.Single(s => s.Provider == D.Provider.Codex);
        Assert.Equal(kept ? QuotaAttention.Paused : (QuotaAttention?)null, row.TileAttention);
        Assert.Equal((ReadState.Paused, (QuotaAction?)null, (string?)null), (row.ReadState, row.Action, row.RecoveryLabel));
        Assert.Equal(kept, row.TightestRemaining != null);
        var raw = DisplayMapping.Quota((await backend.GetCachedRateLimitsAsync()).Snapshots.Single(q => q.Provider == B.Provider.Codex));
        if (kept)
        {
            Assert.Equal(new QuotaPopoverItem(reason, "检查代理软件有没有打开、代理地址有没有写对"), row.PopoverAlerts(TimeZoneInfo.Utc)[0]);
            Assert.Equal("来源：上次实时读取", row.SourceNote);
            Assert.Equal("来源：上次实时读取 · " + reason, ClassicQuota.Source(raw));
        }
        else
        {
            Assert.Equal(reason, row.EmptyRowMessage);
            Assert.Equal(reason, ClassicQuota.Status(raw, "Codex", false, true, D.ZCodeRegion.BigModel, null));
        }

        var sync = await backend.GetSyncStateAsync();
        Assert.Equal(("error", "系统代理没响应，已暂停同步", true), (sync.Status, sync.Message, sync.Paused));
        Assert.Equal(new SyncLabel.Paused(sync.Message!), SyncLabel.Make(sync.Status, sync.Message, null, DateTimeOffset.UnixEpoch, sync.Paused));
        Assert.Equal(sync.Message, ClassicClock.SyncText(true, sync.Status, sync.Message, null, DateTimeOffset.UnixEpoch));
    }

    /// <summary>No Claude Code and no cache, or an encrypted Cursor sign-in from an older CLI: nothing to retry.</summary>
    [Theory]
    [InlineData("win-claude-not-found", "未找到 Claude Code")]
    [InlineData("win-cursor-encrypted", "登录信息已加密，暂时读不了")]
    public async Task StatesTheBackendDoesNotRetryOfferNoRetry(string id, string title)
    {
        var (backend, display) = await Load(id);
        using var _ = backend;
        var row = display.Subscriptions.Single(s => s.Provider == DemoScenes.For(new DemoScenario(id)).HoveredBadge);
        Assert.Equal((ReadState.ReadFailed, title, (QuotaAction?)null), (row.ReadState, row.DetailTitle, row.Action));
        Assert.Null(row.RecoveryLabel);
    }

    [Fact]
    public async Task TheAppearancePicturesReadMacAppearancePanelSample()
    {
        var (backend, display) = await Load("appearance-sample");
        using var _ = backend;
        Assert.Equal([D.Provider.ClaudeCode, D.Provider.Codex, D.Provider.Cursor, D.Provider.Grok], display.Overview.Rows.Select(r => r.Provider));
        double[] Used(int i) => display.Subscriptions[i].RowWindows.Select(m => Math.Round(m.UsedPercent!.Value)).ToArray();
        Assert.Equal([64.0, 69.0], Used(0));
        Assert.Equal(["5h", "7d"], display.Subscriptions[0].RowWindows.Select(m => m.Label));
        Assert.Equal("Max", display.Subscriptions[0].PlanLabel);
        Assert.Equal([88.0, 21.0], Used(1));
        Assert.Equal(("Plus", 2), (display.Subscriptions[1].PlanLabel, display.Subscriptions[1].ResetCreditsCount));
        Assert.Equal(["mo"], display.Subscriptions[2].RowWindows.Select(m => m.Label));
        Assert.Equal([59.0], Used(2));
        Assert.Null(display.Subscriptions[2].PlanLabel);
        Assert.Equal([12.0], Used(3));

        // 近期消耗: $44.50, 70.8M, 67.5M cached, 3.7 h active, in the seven hours up to now.
        var scene = DemoScenes.For(new DemoScenario("appearance-sample"));
        var zone = TimeZoneInfo.Utc;
        var now = DemoUsage.FixedNow(zone);
        var usage = new DemoUsage(scene, now, zone);
        var buckets = usage.Response(new UsageQuery.Days(1))["buckets"]!.AsArray();
        Assert.Equal(7, buckets.Count);
        Assert.Equal(44.5, buckets.Sum(b => (double)b!["estimatedCost"]!), 6);
        Assert.Equal(70_800_000, buckets.Sum(b => (long)b!["totalTokens"]!));
        Assert.Equal(67_500_000, buckets.Sum(b => (long)b!["cachedInputTokens"]!));
        // The classic panel's 活跃时长 comes from the sessions: 3 h 42 m too.
        var sessions = usage.Response(new UsageQuery.Days(1))["sessions"]!.AsArray();
        Assert.Equal(13_320, sessions.Sum(x => (int)x!["activeSeconds"]!));
        Assert.Equal("3h 42m", ClassicUsage.Duration(13_320));
        var activity = usage.Activity(new UsageRange(Period.RollingDay), new UsageFilters()).Report!;
        Assert.Equal(13_320, activity.Summary!.ActiveSeconds);
    }

    [Fact]
    public async Task TheMacSampleReadsTheSameOnWindows()
    {
        var (backend, display) = await Load("01");
        using var _ = backend;
        Assert.Equal([D.Provider.ClaudeCode, D.Provider.Codex, D.Provider.Cursor, D.Provider.Grok], display.Overview.Rows.Select(r => r.Provider));
        var codex = display.Subscriptions[1];
        Assert.Equal(("Plus", 2), (codex.PlanLabel, codex.ResetCreditsCount));
        Assert.Equal(["5h", "7d"], codex.RowWindows.Select(m => m.Label));
        Assert.Equal([88.0, 21.0], codex.RowWindows.Select(m => Math.Round(m.UsedPercent!.Value)));
        Assert.Equal(QuotaAttention.Alert, codex.TileAttention);
        Assert.Equal(["mo"], display.Subscriptions[2].RowWindows.Select(m => m.Label));
        Assert.Null(display.Subscriptions[2].TileAttention);
        var (b2, claude) = await Load("10");
        using var __ = b2;
        Assert.Equal(["5h", "7d", "Fable", "额外"], claude.Subscriptions[0].Rows.Select(m => m.Label));
        var claudeRaw = (await b2.GetCachedRateLimitsAsync()).Snapshots.Single(q => q.Provider == B.Provider.ClaudeCode);
        Assert.Equal(["5h", "7d", "额外"], ClassicQuota.Meters(DisplayMapping.Quota(claudeRaw)).Select(m => m.Label));
        var (b3, eight) = await Load("04");
        using var ___ = b3;
        Assert.Equal([D.Provider.ClaudeCode, D.Provider.Codex, D.Provider.Antigravity], eight.Overview.Rows.Select(r => r.Provider));
        Assert.Equal([D.Provider.KimiCode, D.Provider.Cursor, D.Provider.Grok, D.Provider.OpenCodeGo, D.Provider.ZCode], eight.Overview.Remainder!.Providers);
        Assert.Equal(QuotaAttention.Alert, eight.Overview.Remainder.BadgeAttention);
        var (b4, folded) = await Load("49");
        using var ____ = b4;
        Assert.Equal(1, folded.Overview.Remainder!.SlotCount);
        var (b5, cursor) = await Load("48");
        using var _____ = b5;
        var split = cursor.Subscriptions.Single(s => s.Provider == D.Provider.Cursor);
        Assert.Equal(["自家模型 已用 40%", "第三方模型 已用 20%"], QuotaFormat.BreakdownLines(split.Rows[0]));
        Assert.Equal("额外", split.Rows[^1].Label);
    }

    [Fact]
    public async Task ClaudeOpusSonnetAndExtraReadLikeTheMacOnBothCards()
    {
        var (backend, display) = await Load("win-claude-models");
        using var _ = backend;
        var card = display.Subscriptions.Single(s => s.Provider == D.Provider.ClaudeCode);
        Assert.Equal(["5h", "7d", "Fable", "Opus", "Sonnet", "额外"], card.Rows.Select(m => m.Label));
        Assert.Equal([53d, 12, 18], card.Rows.Skip(3).Select(m => Math.Round(m.UsedPercent!.Value)));
        var raw = (await backend.GetCachedRateLimitsAsync()).Snapshots.Single(q => q.Provider == B.Provider.ClaudeCode);
        Assert.Equal(["5h", "7d", "Opus", "Sonnet", "额外"], ClassicQuota.Meters(DisplayMapping.Quota(raw)).Select(m => m.Label));
    }

    [Fact]
    public async Task ACachedWindowPastItsResetReadsLikeALiveOne()
    {
        var (backend, display) = await Load("win-claude-cache-reset");
        using var _ = backend;
        var card = display.Subscriptions.Single(s => s.Provider == D.Provider.ClaudeCode);
        Assert.Equal(["5h", "7d"], card.Rows.Select(m => m.Label));
        Assert.Equal(("已重置，等下次读取", (double?)null), (card.Rows[0].Message, card.Rows[0].Remaining));
        Assert.Null(card.Rows[1].Message);
        Assert.Equal(["7d"], card.RowWindows.Select(m => m.Label));
        // The failed live read stays on the source line (a scene that lost liveFailure would read 「6 小时前读取」).
        Assert.Equal("6 小时前读取 · 读取超时", card.SourceNote);

        // Classic (Mac QuotaRow): the cached percentage stays, without the time bar; the hover says it reset.
        var now = DemoBackend.Find(backend)!.Now;
        var raw = (await backend.GetCachedRateLimitsAsync()).Snapshots.Single(q => q.Provider == B.Provider.ClaudeCode);
        var meters = ClassicQuota.Meters(DisplayMapping.Quota(raw)).ToArray();
        Assert.Equal(["5h", "7d"], meters.Select(m => m.Label));
        Assert.Equal(64, meters[0].Window.Utilization);
        Assert.Equal("来源：缓存 · 读取超时", ClassicQuota.Source(DisplayMapping.Quota(raw)));
        Assert.Null(VibeUsage.App.Panel.ClassicClock.Elapsed(meters[0].Window, now));
        Assert.NotNull(VibeUsage.App.Panel.ClassicClock.Elapsed(meters[1].Window, now));
        Assert.Contains("重置  剩余 已重置", VibeUsage.App.Panel.ClassicClock.Tip(meters[0], D.QuotaDisplayMode.Used, now));
    }

    [Fact]
    public async Task FoldedClaudeShowsWhoseNumbersTheyAreBetweenTheOtherSubscriptions()
    {
        const string id = "win-claude-account-fold";
        var (backend, display) = await Load(id);
        using var _ = backend;
        var scene = DemoScenes.For(new DemoScenario(id));
        var fold = Assert.IsType<QuotaRemainder>(display.Overview.Remainder);
        Assert.False(scene.FoldOpen);
        Assert.Equal(fold.Providers[0], scene.HoveredBadge);
        Assert.Equal([D.Provider.Grok, D.Provider.ClaudeCode, D.Provider.OpenCodeGo], fold.Providers);
        var claude = fold.HiddenRows[1];
        Assert.Equal(["5h", "7d"], claude.RowWindows.Select(m => m.Label));
        var sources = fold.HiddenRows.Select(row => row.FoldSource);
        Assert.Equal([null, "来源：Claude Code 登录的账号", null], sources);
    }

    /// <summary>The scenes of the old numbers (Mac 74, 75), through the mapping.</summary>
    [Fact]
    public async Task OldNumbersAfterAFailedReadCarryTheGreyBadgeAndTheirAge()
    {
        foreach (var id in new[] { "74", "75" })
        {
            var (backend, display) = await Load(id);
            using var _ = backend;
            var agy = display.Overview.Rows.Single(r => r.Provider == D.Provider.Antigravity);
            Assert.Equal((QuotaAttention.Stale, "2 小时前读取 · 没有返回额度"), (agy.TileAttention, agy.SourceNote));
        }
        var (folded, card) = await Load("win-old-numbers-fold");
        using var __ = folded;
        var fold = card.Overview.Remainder!;
        Assert.Equal(QuotaAttention.Stale, fold.BadgeAttention);
        Assert.Equal(new QuotaPopoverItem("Antigravity / AGY", "2 小时前读取 · 没有返回额度"), Assert.Single(fold.PopoverAlerts(TimeZoneInfo.Utc)));
    }

    /// <summary>The scenes of #224 carry what the backend sends, through the mapping.</summary>
    [Theory]
    [InlineData("42", "来源：Claude 桌面端记录 · 1 小时前", null, null)]
    [InlineData("win-desktop-timeout", "来源：Claude 桌面端记录 · 1 小时前 · 读取超时", "来源：Claude 桌面端记录 · 读取超时", null)]
    [InlineData("win-desktop-paused", "来源：Claude 桌面端记录 · 1 小时前", "来源：Claude 桌面端记录 · 网络出口在中国大陆，已暂停读取", null)]
    [InlineData("win-claude-account", "来源：Claude Code 登录的账号", null, "来源：Claude Code 登录的账号")]
    public async Task ClaudesNumbersNameWhereTheyAreFrom(string scene, string popover, string? classic, string? hover)
    {
        var (backend, display) = await Load(scene);
        using var _ = backend;
        var card = display.Subscriptions.Single(s => s.Provider == D.Provider.ClaudeCode);
        Assert.Equal(popover, card.SourceNote);
        Assert.Equal(["5h", "7d"], card.RowWindows.Select(m => m.Label));
        var raw = DisplayMapping.Quota((await backend.GetCachedRateLimitsAsync()).Snapshots.Single(q => q.Provider == B.Provider.ClaudeCode));
        Assert.Equal((classic, hover), (ClassicQuota.Source(raw), ClassicQuota.AccountNote(raw)));
    }

    [Fact]
    public async Task StartUpWaitReadsAsLoadingEverywhere()
    {
        var (backend, display) = await Load("win-starting");
        using var _ = backend;
        Assert.True((await backend.GetCachedRateLimitsAsync()) is { Refreshing: true, Providers.Length: 0 });
        Assert.True(display.IsRefreshing);
        Assert.All(display.Overview.Rows, r => Assert.True(r.ShowsSkeleton));
        Assert.All(display.Subscriptions, s => Assert.Equal("正在读取…", s.DetailTitle));
    }

    private sealed class Inline : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => callback(state);
    }

    [Fact]
    public async Task ClaudeShowsItsNewNumberWhileCodexIsStillReading()
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var backend = DemoBackend.Create(DemoScenario.Subscriptions, new Inline());
        using var model = new AppModel(backend);
        await model.StartAsync();
        B.Quota[] rows = [new(B.Provider.Codex, new("noData")),
            new(B.Provider.ClaudeCode, new("ok"), FiveHour: new(23, WindowDuration: 18000))];
        backend.Publish(new BackendEvent.QuotasChanged(new(rows, true, [B.Provider.Codex])));

        QuotaPanelDisplay Display() => model.QuotaDisplay(DemoUsage.FixedNow(TimeZoneInfo.Local));
        D.QuotaSubscriptionDisplay Row(D.Provider p) => Display().Subscriptions.Single(s => s.Provider == p);
        Assert.Equal(77d, Row(D.Provider.ClaudeCode).TightestRemaining);
        Assert.False(Row(D.Provider.ClaudeCode).ShowsSkeleton);
        Assert.True(Row(D.Provider.Codex).ShowsSkeleton);
        Assert.True(Display().IsRefreshing);
        Assert.True(model.QuotasBusy);
    }

    /// <summary>「刷新额度」 reads every enabled subscription whichever row is picked (Mac #258); a row's 「重试」 reads only it.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RefreshReadsEverySubscriptionAndRetryOnlyItsOwn(bool picked, bool retry)
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var backend = DemoBackend.Create(DemoScenario.Subscriptions, new Inline());
        using var model = new AppModel(backend);
        await model.StartAsync();
        var done = new TaskCompletionSource<QuotaCache>();
        backend.Subscribe(e =>
        {
            if (e is BackendEvent.QuotasChanged { Value.Refreshing: false } q) done.TrySetResult(q.Value);
        });
        if (picked) model.ToggleSubscription(D.Provider.Grok);
        QuotaPanelDisplay Display() => model.QuotaDisplay(DemoUsage.FixedNow(TimeZoneInfo.Local));
        Assert.Equal(picked ? D.Provider.Grok : null, Display().Selected);
        model.RefreshQuotas(retry ? D.Provider.Codex : null);
        Assert.True(model.QuotasBusy);
        Assert.True(Display().IsRefreshing);
        var active = await backend.GetCachedRateLimitsAsync();
        Assert.Equal(retry ? B.Provider.Codex : (B.Provider?)null, active.Scope);
        Assert.Equal(retry ? [B.Provider.Codex] : model.Settings!.SelectedQuotaProductIds, active.Providers);
        var finished = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(active.Scope, finished.Scope);
        Assert.Equal(active.Providers, finished.Providers);
        Assert.False(model.QuotasBusy);
        Assert.False(Display().IsRefreshing);
    }

    [Fact]
    public async Task ClickingARowPicksItAndAgainShowsEverything()
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var backend = DemoBackend.Create(DemoScenario.Subscriptions, new Inline());
        using var model = new AppModel(backend);
        await model.StartAsync();
        model.ToggleSubscription(D.Provider.Codex);
        Assert.Equal(D.Provider.Codex, model.Panel.SelectedSubscription);
        Assert.Equal("codex", Assert.Single(model.Panel.EffectiveFilters(model.Enabled).Sources));
        model.ToggleSubscription(D.Provider.Codex);
        Assert.Null(model.Panel.SelectedSubscription);
        model.ToggleSubscription(D.Provider.Codex);
        model.PanelOpening();
        Assert.Null(model.Panel.SelectedSubscription);
    }

    /// <summary>The first open after a start into the tray: loading from the first frame, until the backend's reading, or as before when the open could not be sent.</summary>
    [Theory]
    [InlineData(false, "Cursor 登录已失效")]
    [InlineData(true, "尚未读取")]
    public async Task ACardNeverReadLoadsAsThePanelOpens(bool fails, string after)
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var backend = DemoBackend.Create(new DemoScenario("win-never-read"), new Inline());
        var answer = backend.Respond!;
        var open = new TaskCompletionSource<System.Text.Json.JsonElement>();
        backend.Respond = (name, args) => name == "panel_opened" ? open.Task : answer(name, args);
        using var model = new AppModel(backend);
        await model.StartAsync();
        string? Cursor() => model.QuotaDisplay(DemoUsage.FixedNow(TimeZoneInfo.Local)).Subscriptions
            .Single(s => s.Provider == D.Provider.Cursor).DetailTitle;
        Assert.Equal("尚未读取", Cursor());
        model.PanelOpening();
        Assert.Equal("正在读取…", Cursor());
        Assert.True(model.QuotasBusy);
        if (fails) open.SetException(new BackendException(new("backend", "fixture")));
        else backend.Publish(new BackendEvent.QuotasChanged(new(
            [new(B.Provider.Cursor, new("noData"), SignIn: "expired")], false, [B.Provider.Cursor])));
        SettingsModelTests.WaitFor(() => Cursor() == after);
        Assert.False(model.QuotasBusy);
    }

    [Fact]
    public async Task CodexFailureOffersRetryAndOnlyTheClickRequestsOneCodexRead()
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var backend = DemoBackend.Create(new DemoScenario("win-http-502"), new Inline());
        var answer = backend.Respond!;
        var reads = new List<string>();
        backend.Respond = (name, args) =>
        {
            if (name == "get_rate_limits") reads.Add("all");
            if (name == "refresh_quota") reads.Add(args.GetProperty("provider").GetString()!);
            return answer(name, args);
        };
        using var model = new AppModel(backend);
        await model.StartAsync();
        var card = model.QuotaDisplay(DemoUsage.FixedNow(TimeZoneInfo.Local)).Subscriptions.Single(s => s.Provider == D.Provider.Codex);
        Assert.Equal("暂时读不到额度", card.DetailTitle);
        Assert.Equal("接口报错 502", card.DetailReason);
        Assert.Equal(QuotaAction.Retry, card.Action);
        Assert.Equal(("读取失败", "重试"), (card.EmptyRowMessage, card.RecoveryLabel));
        Assert.Empty(reads);
        model.RefreshQuotas(card.Provider);
        Assert.Equal(new[] { "codex" }, reads);
    }

    [Theory]
    [InlineData(D.Provider.Grok, "get_rate_limits", "grok")]
    [InlineData(D.Provider.ClaudeCode, "get_rate_limits", "claudeCode")]
    [InlineData(D.Provider.Codex, "refresh_quota", "codex")]
    public async Task ClassicRetryKeepsItsScopeAndNamesTheRowTheUserClicked(D.Provider provider, string command, string rowId)
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var backend = DemoBackend.Create(DemoScenario.Subscriptions, new Inline());
        var answer = backend.Respond!;
        var reads = new List<(string, string?)>();
        backend.Respond = (name, args) =>
        {
            if (name == "get_rate_limits" && args.GetProperty("force").GetBoolean())
                reads.Add((name, args.TryGetProperty("retryProvider", out var row) ? row.GetString() : null));
            if (name == "refresh_quota") reads.Add((name, args.GetProperty("provider").GetString()));
            return answer(name, args);
        };
        using var model = new AppModel(backend);
        await model.StartAsync();
        model.RefreshQuotas(provider, classicRetry: true);
        Assert.Equal((command, rowId), Assert.Single(reads));
    }

    /// <summary>「显示订阅配额」 off: no quota read follows an open, so nothing loads, and 「更新数据」 only syncs.</summary>
    [Fact]
    public async Task HiddenQuotasNeitherLoadNorRefresh()
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var backend = DemoBackend.Create(new DemoScenario("win-never-read"), new Inline());
        var answer = backend.Respond!;
        var calls = new List<string>();
        backend.Respond = (name, args) =>
        {
            if (name is "trigger_sync" or "get_rate_limits" or "refresh_quota" or "panel_opened") calls.Add(name);
            return name == "panel_opened" ? new TaskCompletionSource<System.Text.Json.JsonElement>().Task : answer(name, args);
        };
        using var model = new AppModel(backend);
        await model.StartAsync();
        backend.Publish(new BackendEvent.SettingsChanged(model.Settings! with { ShowQuotaSection = false }));
        model.PanelOpening();
        SettingsModelTests.WaitFor(() => calls.Contains("panel_opened"));
        Assert.False(model.QuotasBusy);
        model.UpdatePanelData();
        Assert.Equal(new[] { "panel_opened", "trigger_sync" }, calls);
    }

    /// <summary>The classic footer's 「更新数据」 is disabled only when it would neither sync nor read a quota.</summary>
    [Theory]
    [InlineData("classic", true, true)]
    [InlineData("classic-quotas-hidden", true, true)]
    [InlineData("136j", false, true)]
    [InlineData("classic-quotas-hidden-signed-out", false, false)]
    public async Task UpdateDataIsDisabledOnlyWithNothingToUpdate(string id, bool linked, bool enabled)
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        using var model = new AppModel(DemoBackend.Create(new DemoScenario(id), new Inline()), style: new(true));
        await model.StartAsync();
        Assert.Equal(linked, model.IsConfigured);
        Assert.Equal(enabled, model.HasDataToUpdate);
    }

    [Fact]
    public async Task UpdateDataSyncsAndRefreshesEveryQuotaOnce()
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var backend = DemoBackend.Create(new DemoScenario("win-usage-today"), new Inline());
        var answer = backend.Respond!;
        var calls = new List<string>();
        var forced = new List<bool>();
        backend.Respond = (name, args) =>
        {
            if (name is "trigger_sync" or "get_rate_limits" or "refresh_quota") calls.Add(name);
            if (name == "get_rate_limits") forced.Add(args.GetProperty("force").GetBoolean());
            return answer(name, args);
        };
        using var model = new AppModel(backend);
        await model.StartAsync();
        calls.Clear();
        forced.Clear();
        model.UpdatePanelData();
        Assert.Equal(new[] { "trigger_sync", "get_rate_limits" }, calls);
        Assert.Equal(new[] { true }, forced);

        // Pressed again while that read is still going (Mac ModernPanelTests
        // footerUpdateSyncsAndJoinsTheQuotaCardsFullRefresh): the sync starts again,
        // the quotas join the read in flight.
        Assert.True(model.QuotasBusy);
        model.UpdatePanelData();
        Assert.Equal(new[] { "trigger_sync", "get_rate_limits", "trigger_sync" }, calls);
    }

    [Fact]
    public async Task DraggedOrderIsKeptInMemory()
    {
        var backend = DemoBackend.Create(DemoScenario.Subscriptions, new SynchronizationContext());
        using var _ = backend;
        var changed = new TaskCompletionSource<AppSettings>();
        backend.Subscribe(e => { if (e is BackendEvent.SettingsChanged s) changed.TrySetResult(s.Value); });
        B.Provider[] order = [B.Provider.Codex, B.Provider.ClaudeCode, B.Provider.Cursor, B.Provider.Grok];
        await backend.UpdateSettingAsync(SettingChange.QuotaProductOrder(order));
        Assert.Equal(order, (await changed.Task.WaitAsync(TimeSpan.FromSeconds(10))).QuotaProductOrder);
        Assert.Equal(order, (await backend.GetSettingsAsync()).QuotaProductOrder);
    }
}

public class SubscriptionOrderTests
{
    private static readonly B.Provider[] Stored = [B.Provider.ClaudeCode, B.Provider.Codex, B.Provider.Cursor, B.Provider.Grok, B.Provider.KimiCode];
    private static readonly B.Provider[] Enabled = [B.Provider.ClaudeCode, B.Provider.Codex, B.Provider.Cursor, B.Provider.Grok];

    [Fact]
    public void DroppedOnAButtonGoesBeforeIt() =>
        Assert.Equal([B.Provider.ClaudeCode, B.Provider.Grok, B.Provider.Codex, B.Provider.Cursor, B.Provider.KimiCode],
            SubscriptionOrder.Move(Stored, Enabled, B.Provider.Grok, B.Provider.Codex));

    [Fact]
    public void PastTheLastButtonGoesAfterTheLastEnabled() =>
        Assert.Equal([B.Provider.Codex, B.Provider.Cursor, B.Provider.Grok, B.Provider.ClaudeCode, B.Provider.KimiCode],
            SubscriptionOrder.Move(Stored, Enabled, B.Provider.ClaudeCode, null));

    [Fact]
    public void NoChangeAndDisabledProductsDoNothing()
    {
        Assert.Null(SubscriptionOrder.Move(Stored, Enabled, B.Provider.Codex, B.Provider.Codex));
        Assert.Null(SubscriptionOrder.Move(Stored, Enabled, B.Provider.ClaudeCode, B.Provider.Codex));
        Assert.Null(SubscriptionOrder.Move(Stored, Enabled, B.Provider.KimiCode, B.Provider.Codex));
        Assert.Null(SubscriptionOrder.Move(Stored, Enabled, B.Provider.Grok, null));
    }

    [Fact]
    public void EnabledProductsMissingFromTheStoredOrderJoinIt() =>
        Assert.Equal([B.Provider.Codex, B.Provider.ClaudeCode],
            SubscriptionOrder.Move([], [B.Provider.ClaudeCode, B.Provider.Codex], B.Provider.Codex, B.Provider.ClaudeCode));
}

public class QuotaRefreshTests
{
    private static readonly B.Provider[] Enabled = [B.Provider.Codex, B.Provider.Grok];

    [Fact]
    public void AnyReadInFlightHoldsTheRefresh()
    {
        Assert.False(QuotaRefresh.Busy(null));
        Assert.False(QuotaRefresh.Busy(new QuotaCache([], false, [])));
        Assert.True(QuotaRefresh.Busy(new QuotaCache([], true, [B.Provider.Codex])));
        Assert.True(QuotaRefresh.Busy(new QuotaCache([], true, [])));
    }

    [Fact]
    public void TheStartUpWaitReadsEveryEnabledSubscription()
    {
        Assert.Null(QuotaRefresh.Reading(new QuotaCache([], false, [B.Provider.Codex]), Enabled));
        Assert.Equal([B.Provider.Codex], QuotaRefresh.Reading(new QuotaCache([], true, [B.Provider.Codex]), Enabled)!.ToArray());
        Assert.Equal(Enabled.ToHashSet(), QuotaRefresh.Reading(new QuotaCache([], true, []), Enabled));
    }

    /// <summary>The app started into the tray and read nothing: opening the panel loads the cards never read, the others keep what they show.</summary>
    [Fact]
    public void OpeningLoadsOnlyTheCardsNeverRead()
    {
        Quota unread = new(B.Provider.Grok, new("noData")), read = new(B.Provider.Codex, new("ok"), FetchedAt: 1),
            failed = new(B.Provider.Cursor, new("noData"), SignIn: "required");
        var opening = QuotaRefresh.Opening(new([read, unread, failed], false, []))!;
        Assert.True(QuotaRefresh.Busy(opening));
        Assert.Equal([B.Provider.Grok], QuotaRefresh.Reading(opening, Enabled)!.ToArray());
        // The scope of the last read (one product turned on in Settings) is not the open's.
        var scoped = QuotaRefresh.Opening(new([read, unread], false, [B.Provider.Codex], B.Provider.Codex))!;
        Assert.Equal([B.Provider.Grok], QuotaRefresh.Reading(scoped, Enabled)!.ToArray());
        // Nothing to load, or the backend already said what it reads: as it stands.
        foreach (var cache in new QuotaCache?[] { null, new([read, failed], false, []), new([unread], true, []), new([unread], true, [B.Provider.Codex]) })
            Assert.Same(cache, QuotaRefresh.Opening(cache));
    }
}
