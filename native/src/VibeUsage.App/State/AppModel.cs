using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using VibeUsage.App.Shell;
using VibeUsage.Backend;
using VibeUsage.Display;
using DisplayProvider = VibeUsage.Display.Provider;

namespace VibeUsage.App.State;

/// <summary>The parts of the panel a change can reach, each redrawn on its own (#163).</summary>
[Flags]
public enum PanelArea
{
    None = 0,
    /// <summary>The header: the title and its update button, the links.</summary>
    Header = 1,
    /// <summary>订阅配额 (the classic quotas): readings, refresh, the enabled subscriptions and how they read.</summary>
    Quotas = 2,
    /// <summary>近期消耗 (the classic usage part) drawn again: what it shows was chosen anew (a period, filters, the curve's figure, a unit).</summary>
    Usage = 4,
    /// <summary>The footer: the sync line and 「更新数据」.</summary>
    Footer = 8,
    /// <summary>
    /// 近期消耗's figures alone: a usage or activity reading arrived or failed (#163; Mac
    /// <c>ModernRecentUsageBody</c> works the figures out again, its controls stay). Within
    /// <see cref="Usage"/>, which draws the card again anyway.
    /// </summary>
    UsageData = 16,
    All = Header | Quotas | Usage | Footer,
}

/// <summary>
/// The shell's one application state (Mac <c>AppState</c>), shared by the
/// panel and later the settings window. Backend events arrive on the UI
/// thread; every subscription reads the current value after subscribing and
/// drops it when a newer event already arrived (<see cref="BackendWatches"/>).
/// The panel's navigation lives in <see cref="Panel"/>, not in the view, so
/// hiding the window keeps it and a real open resets it.
/// </summary>
internal sealed partial class AppModel : IDisposable
{
    private readonly IBackend backend;
    private readonly List<IDisposable> watches = [];
    private bool disposed;

    public AppStatus? Status { get; private set; }
    public AppSettings? Settings { get; private set; }
    public QuotaCache? Quotas { get; private set; }
    /// <summary>Products the backend found installed (「未检测到安装」 vs 「没读到额度，原因未知」); null until read.</summary>
    public IReadOnlySet<DisplayProvider>? Detected { get; private set; }
    public SyncState Sync { get; private set; } = new("idle");
    public UsagePanelState Panel { get; } = new();
    public long UsageAccountGeneration => accountGeneration;

    /// <summary>Something the panel, the tray tip or Settings draws changed.</summary>
    public event Action? Changed;
    /// <summary>Which parts of the panel a change reaches (Mac: only the views that read what changed, #163).</summary>
    public event Action<PanelArea>? PanelChanged;

    private void NotifyChanged(bool usageOnly = false) => NotifyChanged(usageOnly ? PanelArea.Usage : PanelArea.All);

    private void NotifyChanged(PanelArea area)
    {
        if (area != PanelArea.None) PanelChanged?.Invoke(area);
        Changed?.Invoke();
    }

    /// <summary>The backend asked the host to quit (an update is being installed).</summary>
    public event Action? ExitRequested;

    public StylePreference Style { get; }
    /// <summary>浅色 / 深色 / 跟随系统 (Settings → 外观). The panel and settings windows repaint on its <see cref="AppearancePreference.Changed"/>.</summary>
    public AppearancePreference Appearance { get; }
    public bool Classic => Style.Style == InterfaceStyle.Classic;
    public ClassicFilters ClassicFilters { get; } = new();
    public QuotaProduct[] Products { get; private set; } = [];

    public AppModel(IBackend backend, bool autostart = false, StylePreference? style = null, AppearancePreference? appearance = null)
    {
        this.backend = backend;
        Style = style ?? new();
        Appearance = appearance ?? new(AppearanceMode.Dark, () => false);
        waitingForStartupUsage = autostart;
        // The demo clock and report are fixed for reproducible screenshots.
        if (DemoBackend.Find(backend) is { } demo)
        {
            Demo = demo;
            Clock = () => demo.Now;
            ActivitySource = demo.Activity;
        }
    }

    /// <summary>The fake backend's demo, for the CI scenes; null on the real backend.</summary>
    public DemoData? Demo { get; }

    public bool IsConfigured => Status?.Configured == true;

    public async Task StartAsync()
    {
        watches.Add(backend.Subscribe(e =>
        {
            if (e is BackendEvent.ExitRequested) ExitRequested?.Invoke();
            if (e is BackendEvent.ShortcutReady shortcut) ReceiveShortcut(shortcut.Value);
            if (e is BackendEvent.ActivityChanged(var activity) && ReadForEvent(activity.Query, activity.Context) is { } read
                && ReceiveActivity(activity, read)) NotifyChanged(PanelArea.UsageData);
            // The reason can name the server; the log keeps only that a read failed.
            if (e is BackendEvent.UsageFailed(var failed) && ReadForEvent(failed.Query, failed.Context) is { } failedRead)
            {
                ShellLog.Write("usage: read failed");
                Set(() => { waitingForStartupUsage = false; Fail(failedRead, failed.Error); }, PanelArea.UsageData);
            }
        }));
        // A reading reaches the quota card alone (Mac ModernQuotaCard); the sync state the footer alone (Mac ModernSyncStatus).
        watches.Add(await backend.WatchQuotasAsync(q => Set(() => { Quotas = q; LogQuotas(q); }, PanelArea.Quotas)));
        watches.Add(await backend.WatchAsync(backend.GetSyncStateAsync,
            e => e is BackendEvent.SyncChanged s ? (true, s.Value) : (false, Sync), s =>
            {
                Set(() =>
                {
                    Sync = s;
                    if (s.Status is "success" or "error") waitingForStartupUsage = false;
                    LogSync(s);
                }, PanelArea.Footer);
                // The backend now reads the usage of the account the CLI just synced (Mac: reloadConfig in fetchUsageData).
                if (s.Status == "success" && !disposed) Run(SameAccountAsync, "account check");
            }));
        watches.Add(await backend.WatchAsync<AppSettings?>(async () => await backend.GetSettingsAsync(),
            e => e is BackendEvent.SettingsChanged s ? (true, s.Value) : (false, null),
            s =>
            {
                if (disposed) return;
                bool first = Settings == null;
                var before = SettingsDrawn();
                string header = HeaderDrawn();
                if (Settings == null && s != null)
                    Panel.Hero = DisplayMapping.Hero(s.RecentUsageMetric);
                if (Settings != null && s != null && Settings.UpdateChannel != s.UpdateChannel)
                {
                    updateChannelRevision++;
                    switchedBackToStable = s.UpdateChannel == UpdateChannel.Stable;
                    CheckingUpdate = false;
                    UpdateCheckMessage = null;
                }
                Settings = s;
                // Hiding the card drops the subscription picked on it (Mac #177), here only:
                // a setting sends no request. Forgetting the active-time request keeps
                // UpdateActivityFilters quiet; the next open reads the wider view.
                if (!ShowQuotaSection && Panel.SelectedSubscription != null)
                {
                    Panel.SelectedSubscription = null;
                    requestedActivity = pendingActivity = null;
                }
                UpdateActivityFilters();
                NotifyChanged(SettingsAreas(first, before, SettingsDrawn()) | (HeaderDrawn() != header ? PanelArea.Header : PanelArea.None));
            }));
        watches.Add(await backend.WatchAsync(backend.CachedUsageAsync,
            e => e is BackendEvent.UsageChanged u ? (true, u.Value) : (false, null), u =>
            {
                if (disposed) return;
                // Only a reading the panel takes reaches it; the tray's tooltip hears every one.
                bool shown = ReceiveUsage(u);
                LogUsage(u);
                NotifyChanged(shown ? PanelArea.UsageData : PanelArea.None);
            }));
        ApplyStatus(await backend.GetAppStatusAsync());
        ShellLog.Write($"status: linked={Status!.Configured}");
        NotifyChanged();
        ReadDetected();
        // An update offer reaches the header alone (Mac availableUpdate).
        watches.Add(await backend.WatchUpdatesAsync(u => Set(() => ReceiveOffer(u), PanelArea.Header)));
    }

    /// <summary>The local product catalogue (no network): which products are installed.</summary>
    private async void ReadDetected()
    {
        try
        {
            var products = await backend.GetQuotaProductsAsync();
            UpdateDetected(products);
        }
        catch (Exception ex)
        {
            ShellLog.Write($"get_quota_products failed: {(ex is BackendException b ? b.Code : ex.GetType().Name)}");
        }
    }

    // One line per change of what the backend reports, for testers and CI.
    // Kinds and codes only: no tokens, keys, server addresses or numbers.
    private string? lastQuotaLine, lastSyncLine;

    private void LogQuotas(QuotaCache cache)
    {
        var parts = cache.Snapshots.Select(q =>
            $"{q.Provider}={q.Status.Kind}{(q.LiveFailure is { } f ? "/" + f.Code : "")}{(q.EmptyReason is { } r ? "/" + r : "")}");
        var line = $"quotas: refreshing={cache.Refreshing} scope={cache.Scope?.ToString() ?? "all"} {string.Join(" ", parts)}";
        if (line == lastQuotaLine) return;
        lastQuotaLine = line;
        ShellLog.Write(line);
    }

    private void LogSync(SyncState state)
    {
        var line = $"sync: {state.Status}";
        if (line == lastSyncLine) return;
        lastSyncLine = line;
        ShellLog.Write(line);
    }

    private static void LogUsage(UsageSnapshot? snapshot)
    {
        if (snapshot != null) ShellLog.Write($"usage: {snapshot.Data.Buckets.Length} buckets ({snapshot.Query.GetType().Name})");
    }

    private void Set(Action change, bool usageOnly = false) => Set(change, usageOnly ? PanelArea.Usage : PanelArea.All);

    private void Set(Action change, PanelArea area)
    {
        if (disposed) return;
        change();
        NotifyChanged(area);
    }

    /// <summary>
    /// The settings the panels draw from, as they stand: which part a settings
    /// change reaches (Mac: the quota card and the recent usage read the enabled
    /// subscriptions, the panel whether the quota card shows).
    /// </summary>
    private (bool Show, DisplayProvider? Selected, string Enabled, string Quotas, Display.Hero Hero) SettingsDrawn() =>
        (ShowQuotaSection, Panel.SelectedSubscription, string.Join(",", Enabled),
            Settings is { } s ? $"{string.Join(",", s.SelectedQuotaProductIds)}|{string.Join(",", s.QuotaProductOrder)}|{s.QuotaSelectedTabId}|{s.QuotaDisplayMode}|{s.ZCodeQuotaRegion}" : "",
            Panel.Hero);

    internal static PanelArea SettingsAreas(bool first, (bool Show, DisplayProvider? Selected, string Enabled, string Quotas, Display.Hero Hero) before,
        (bool Show, DisplayProvider? Selected, string Enabled, string Quotas, Display.Hero Hero) after)
    {
        if (first || before.Show != after.Show || before.Selected != after.Selected) return PanelArea.All;
        var area = PanelArea.None;
        if (before.Enabled != after.Enabled) area |= PanelArea.Quotas | PanelArea.Usage;
        if (before.Quotas != after.Quotas) area |= PanelArea.Quotas;
        if (before.Hero != after.Hero) area |= PanelArea.Usage;
        return area;
    }

    /// <summary>What the header's update button draws from (a new update channel resets the check under way).</summary>
    private string HeaderDrawn() => $"{Status?.UpdatesAvailable}|{UpdateOffer?.Version}|{UpdatePhase}|{InstallError}|{CheckingUpdate}";

    // -- what the panel draws ---------------------------------------------------------------

    /// <summary>Enabled subscriptions in the user's order (Mac <c>quotaCardProviders</c>).</summary>
    public IReadOnlyList<DisplayProvider> Enabled
    {
        get
        {
            if (Settings is not { } s) return [];
            var order = s.QuotaProductOrder.ToList();
            return s.SelectedQuotaProductIds
                .OrderBy(p => order.IndexOf(p) is int i && i >= 0 ? i : int.MaxValue)
                .Select(DisplayMapping.Provider)
                .ToArray();
        }
    }

    /// <summary>「显示订阅配额」: both panels draw the 订阅配额 card, and only then are quotas read for them. On until the settings say otherwise.</summary>
    public bool ShowQuotaSection => Settings?.ShowQuotaSection ?? true;

    public Display.QuotaDisplayMode QuotaMode => Settings?.QuotaDisplayMode == VibeUsage.Backend.QuotaDisplayMode.Remaining
        ? Display.QuotaDisplayMode.Remaining : Display.QuotaDisplayMode.Used;

    public QuotaPanelDisplay QuotaDisplay(DateTimeOffset now)
    {
        var snapshots = Quotas?.Snapshots.Select(DisplayMapping.Quota).ToArray() ?? [];
        var refreshing = QuotaRefresh.Reading(Quotas, Enabled.Select(DisplayMapping.Backend).ToArray())?
            .Select(DisplayMapping.Provider).ToHashSet();
        var region = Settings is { } s ? DisplayMapping.Region(s.ZCodeQuotaRegion) : VibeUsage.Display.ZCodeRegion.BigModel;
        return new QuotaPanelDisplay(snapshots, Enabled, Panel.SelectedSubscription, now, refreshing, Detected, region, QuotaMode);
    }

    public DateTimeOffset? LastSuccessfulSync =>
        (Sync.LastSyncAt ?? Settings?.LastSuccessfulSyncAt) is ulong ms ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms) : null;

    // -- actions -----------------------------------------------------------------------------

    /// <summary>
    /// A real open of the panel: no subscription picked and collapsed (Mac
    /// <c>panelWillOpen</c>), then tell the backend, which reads the selected
    /// period (kept for the session, 24H at first).
    /// </summary>
    public void PanelOpening()
    {
        Panel.PanelDidOpen();
        ReadOnOpen();
    }

    public void Select(DisplayProvider? provider)
    {
        Panel.SelectedSubscription = provider;
        UpdateActivityFilters();
        NotifyChanged();
    }

    /// <summary>
    /// A click on a 订阅配额 row: 近期消耗 counts only that subscription, a
    /// second click shows everything again (Mac <c>toggleSubscription</c>).
    /// Nothing to choose with one subscription.
    /// </summary>
    public void ToggleSubscription(DisplayProvider provider)
    {
        if (!Panel.ToggleSubscription(provider, Enabled)) return;
        ShellLog.Write($"subscription {(Panel.SelectedSubscription?.ToString() ?? "none")}");
        UpdateActivityFilters();
        NotifyChanged();
    }

    public void ToggleDetails()
    {
        Panel.DetailsExpanded = !Panel.DetailsExpanded;
        ShellLog.Write($"details {(Panel.DetailsExpanded ? "expanded" : "collapsed")}");
        NotifyChanged();
    }

    /// <summary>A quota read is in flight (any subscription, or the start-up wait): 「刷新额度」 and 「重试」 wait.</summary>
    public bool QuotasBusy => QuotaRefresh.Busy(Quotas);

    /// <summary>
    /// Null reads every enabled subscription: the new panel's 「刷新额度」,
    /// whichever row is picked (Mac #258). 「重试」 reads that row alone,
    /// except on classic where all but Codex still refresh every card.
    /// With 「显示订阅配额」 off there is nothing to refresh: 「更新数据」 only syncs.
    /// </summary>
    public void RefreshQuotas(DisplayProvider? target, bool classicRetry = false)
    {
        if (!ShowQuotaSection)
        {
            ShellLog.Write("quota refresh skipped: the quotas are hidden");
            return;
        }
        if (QuotasBusy)
        {
            ShellLog.Write("quota refresh ignored: a read is in flight");
            return;
        }
        var only = classicRetry && target != DisplayProvider.Codex ? null : target;
        ShellLog.Write($"quota refresh requested scope={(only?.ToString() ?? "all")}");
        if (only is { } provider)
            Run(() => backend.RefreshQuotaAsync(DisplayMapping.Backend(provider)), "refresh_quota");
        else
            Run(() => backend.GetRateLimitsAsync(force: true,
                retryProvider: target is { } retry ? DisplayMapping.Backend(retry) : null), "get_rate_limits");
    }

    /// <summary>
    /// 「更新数据」 has something to do. Signed out it only reads quotas (the classic footer), so with
    /// 「显示订阅配额」 off nothing is left, and the button stays in its place, disabled (as on the Mac).
    /// </summary>
    public bool HasDataToUpdate => IsConfigured || ShowQuotaSection;

    /// <summary>
    /// The footer's 「更新数据」 (Mac #258 <c>updatePanelData</c>): the usage sync and a
    /// refresh of every enabled quota shown together, the requests 「立即同步」 and 「刷新额度」
    /// already send. A quota read in flight is not asked twice.
    /// </summary>
    public void UpdatePanelData()
    {
        ShellLog.Write("update data requested");
        TriggerSync();
        RefreshQuotas(null);
    }

    public void TriggerSync()
    {
        ShellLog.Write("sync requested");
        Run(backend.TriggerSyncAsync, "trigger_sync");
    }

    /// <summary>「网页版」「排行榜」: the backend checks the address and hands it to the default browser.</summary>
    public void OpenWeb(string path)
    {
        if (Status?.ApiUrl is not { Length: > 0 } server) return;
        ShellLog.Write($"open web {path}");
        Run(() => backend.OpenExternalAsync(WebAddress(server, path)), "open_external");
    }

    /// <summary>A page under the configured server, whose address can carry a path of its own (<c>https://host/team</c>).</summary>
    public static string WebAddress(string server, string path) => server.TrimEnd('/') + "/" + path;

    /// <summary>The backend, for the settings window's own reads and actions.</summary>
    public IBackend Backend => backend;

    /// <summary>The account line again (local <c>get_app_status</c>): after the settings window opens, a re-link or a reset.</summary>
    public async Task ReloadStatusAsync()
    {
        await RefreshAccountAsync();
        NotifyChanged();
    }

    /// <summary>「重新检测」 in Settings found the products again: the panel's 「未检测到安装」 follows.</summary>
    public void UpdateDetected(IEnumerable<QuotaProduct> products) =>
        Set(() =>
        {
            Products = products.ToArray();
            Detected = Products.Where(p => p.IsDetected).Select(p => DisplayMapping.Provider(p.Provider)).ToHashSet();
        }, PanelArea.Quotas);

    /// <summary>Settings → 外观 → 深浅: saved at once; the windows repaint when what they show changes.</summary>
    public void ChangeAppearance(AppearanceMode mode)
    {
        if (mode == Appearance.Mode) return;
        Appearance.Select(mode);
        NotifyChanged();
    }

    public void ChangeStyle(Action<StylePreference> change)
    {
        var previous = Style.Style;
        change(Style);
        if (previous != Style.Style)
        {
            Panel.PanelDidOpen();
            // Carry the manual selections shared by both panels. Project is classic-only.
            if (Classic)
            {
                CopyToClassic(ClassicDimension.Tool, Panel.Filters.Sources);
                CopyToClassic(ClassicDimension.Model, Panel.Filters.Models);
                CopyToClassic(ClassicDimension.Terminal, Panel.Filters.Hostnames);
            }
            else
            {
                Panel.Filters = new(ClassicFilters[ClassicDimension.Tool], ClassicFilters[ClassicDimension.Model],
                    ClassicFilters[ClassicDimension.Terminal]);
            }
            // Both styles start on the rolling 24 hours (Mac 12-04).
            Panel.Range = new(Period.RollingDay);
            shownKey = null;
            pendingRead = null;
            requestedActivity = pendingActivity = null;
            var read = SelectionRead();
            if (IsConfigured && !results.ContainsKey(read.Key)) pendingRead = read;
            // Rust also remembers the skin and query when signed out, for the first sync after linking.
            ReadUsage(read);
        }
        NotifyChanged();

        void CopyToClassic(ClassicDimension dimension, IReadOnlySet<string> selections)
        {
            var target = ClassicFilters[dimension];
            target.Clear();
            target.UnionWith(selections);
        }
    }

    public string? ClassicQuotaError { get; private set; }
    public async void SaveClassicQuotaView(SettingChange change)
    {
        try
        {
            await backend.UpdateSettingAsync(change);
            if (ClassicQuotaError != null) Set(() => ClassicQuotaError = null, PanelArea.Quotas);
        }
        catch (Exception ex)
        {
            var error = ActionError(ex);
            if (ClassicQuotaError != error) Set(() => ClassicQuotaError = error, PanelArea.Quotas);
        }
    }

    private static async void Run(Func<Task> action, string what)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            // Codes only: backend messages are for the UI and may name local paths.
            ShellLog.Write($"{what} failed: {(ex is BackendException b ? b.Code : ex.GetType().Name)}");
        }
    }

    /// <summary>Closes the backend: it stops accepting commands, ends its child processes (up to ~5 s) and returns.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        linkAttempt?.Dispose();
        foreach (var w in watches) w.Dispose();
        watches.Clear();
        backend.Dispose();
    }
}
