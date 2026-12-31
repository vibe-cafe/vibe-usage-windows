using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using VibeUsage.Display;

namespace VibeUsage.App.State;

/// <summary>Which quota readings a scene shows (Mac <c>PanelQuotas</c>, plus the Windows-only states).</summary>
public enum DemoQuotas
{
    Design, Normal, CodexRedClaudeNormal, ClaudeFastCodexNormal, FiveCalm, Special, FableAlert, ClaudeExtra,
    CursorLoading, CursorReadFailed, ClaudeLoginExpired, CursorNotEntitled, ClaudeStale, Dots,
    CursorSignIn, CursorSignInExpired, CodexPausedKept, CodexPausedEmpty, ClaudePolicy, ClaudePolicyKept,
    ClaudeNonSubscription, CodexExhaustedNoWindow, GrokExpired, ClaudeWeeklyFable, ClaudePro, AgyCrowded,
    AgyNoAnswer, CursorBreakdown, KimiIncompatible, FoldedWeekly, ClaudeWeeklyModels, ClaudeCacheReset,
    /// <summary>Nothing read yet: every snapshot without a time (the start-up wait for the proxy).</summary>
    NeverRead,
    /// <summary>
    /// Mac <c>AppearancePanelSample</c>, the readings behind Settings → 外观's panel pictures: Claude
    /// 5h 64 % (3 h to go) and 7d 69 % (64 h), Max; Codex 5h 88 % (3 h) and 7d 21 % (88 h), Plus, two
    /// reset credits; Cursor's month 59 % (300 h of 720); Grok 7d 12 % (105 h).
    /// </summary>
    AppearanceSample,
    /// <summary>One provider replaced by <see cref="DemoScene.Reading"/> (the Windows state scenes).</summary>
    Custom,
}

/// <summary>订阅配额: what a scene reads and shows on the card.</summary>
public sealed partial record DemoScene
{
    public DemoQuotas Quotas { get; init; } = DemoQuotas.Design;
    public string QuotaDisplayMode { get; init; } = "used";
    /// <summary>「显示订阅配额」 in Settings → 外观.</summary>
    public bool ShowQuotaSection { get; init; } = true;
    /// <summary>For <see cref="DemoQuotas.Custom"/>: the provider shown and its reading.</summary>
    public (string Provider, Func<DemoReadings, JsonObject> Read)? Reading { get; init; }
    public string[] Refreshing { get; init; } = [];
    /// <summary>The backend waits for the proxy at a sign-in start: refreshing, with no providers named.</summary>
    public bool StartupWait { get; init; }
    /// <summary>Providers the app did not detect (「未检测到安装」).</summary>
    public string[] NotDetected { get; init; } = [];
    /// <summary>The row under the pointer: its light band (Mac <c>hoveredOverviewRow</c>).</summary>
    public Provider? HoveredRow { get; init; }
    /// <summary>Whose popover is up; a folded row shows the 「其余 N 个」 popover (Mac <c>hoveredOverviewBadge</c>).</summary>
    public Provider? HoveredBadge { get; init; }
    /// <summary>「其余 N 个」 opened.</summary>
    public bool FoldOpen { get; init; }
    /// <summary>Each 「刷新额度」 answers with Codex's 5h five points further on (CI: a reading that changes rows in place, #163).</summary>
    public bool RefreshMoves { get; init; }
}

public static partial class DemoScenes
{
    /// <summary>The backend's words for a sync held back by the system proxy (<c>sync_engine.rs</c>).</summary>
    private const string ProxyUnresolvedSync = "系统代理没响应，已暂停同步";

    /// <summary>A Windows state: the provider among Claude, Codex and Grok (or in Cursor's place), its popover up.</summary>
    private static DemoScene State(string id, string title, string provider, Func<DemoReadings, JsonObject> read)
    {
        string[] subs = provider is "claudeCode" or "codex" or "cursor" or "grok"
            ? ["claudeCode", "codex", "cursor", "grok"]
            : ["claudeCode", "codex", provider, "grok"];
        return new DemoScene(id, title)
        {
            Subscriptions = subs,
            Quotas = DemoQuotas.Custom,
            Reading = (provider, read),
            HoveredBadge = DisplayProvider(provider),
        };
    }

    private static DemoScene[] Quota()
    {
        string[] eight = ["claudeCode", "codex", "antigravity", "kimi-code", "cursor", "grok", "opencode-go", "zcode"];
        return
        [
            // 订阅配额, one row per subscription (12-04 design, #145 W2): the Mac PanelSnapshotTests scenes of the same number.
            new("01", "平时（4 个订阅）"),
            new("02", "点了 Codex：近期消耗只算 Codex") { Selected = Provider.Codex },
            new("03", "2 个订阅") { Subscriptions = ["codex", "claudeCode"], Quotas = DemoQuotas.CodexRedClaudeNormal },
            new("04", "8 个订阅：收起成其余 5 个") { Subscriptions = eight },
            new("05", "用完了、要登录、读不到、不走订阅") { Subscriptions = ["codex", "claudeCode", "cursor", "kimi-code"], Quotas = DemoQuotas.Special },
            new("06", "还没有订阅") { Subscriptions = [] },
            new("07", "8 个订阅：点开其余") { Subscriptions = eight, FoldOpen = true, RefreshMoves = true },
            new("08", "点开其余后指着 Kimi") { Subscriptions = eight, FoldOpen = true, HoveredBadge = Provider.KimiCode },
            new("09", "指着 Codex：浮层") { HoveredBadge = Provider.Codex },
            new("10", "指着 Claude：5h、7d、Fable、额外") { Quotas = DemoQuotas.ClaudeExtra, HoveredBadge = Provider.ClaudeCode },
            new("34", "网络暂停且无数字") { Quotas = DemoQuotas.CodexPausedEmpty },
            new("35", "组织策略关闭读取且无数字") { Quotas = DemoQuotas.ClaudePolicy },
            new("36", "网络暂停并保留缓存") { Quotas = DemoQuotas.CodexPausedKept, HoveredBadge = Provider.Codex },
            new("37", "组织策略关闭读取并保留桌面端记录（Windows 照常显示记录）") { Quotas = DemoQuotas.ClaudePolicyKept, HoveredBadge = Provider.ClaudeCode },
            new("38", "读取超时后显示缓存") { Quotas = DemoQuotas.ClaudeStale, HoveredBadge = Provider.ClaudeCode },
            // Mac savedReading: the design's reading from a saved source, its popover up.
            State("39", "读取超时后显示桌面端记录", "claudeCode", b => b.Saved("claudeCode", "desktopRecord", timedOut: true)),
            State("40", "读取超时后显示本地日志", "grok", b => b.Saved("grok", "localLog", timedOut: true)),
            State("41", "正常显示缓存", "codex", b => b.Saved("codex", "cache", timedOut: false)),
            State("42", "正常显示桌面端记录", "claudeCode", b => b.Saved("claudeCode", "desktopRecord", timedOut: false)),
            State("43", "正常显示本地日志", "grok", b => b.Saved("grok", "localLog", timedOut: false)),
            new("44", "读取超时且无数字") { Quotas = DemoQuotas.CursorReadFailed, HoveredBadge = Provider.Cursor },
            new("45", "配额 CLI 版本不兼容") { Subscriptions = ["codex", "kimi-code"], Quotas = DemoQuotas.KimiIncompatible, HoveredBadge = Provider.KimiCode },
            new("46", "首次读取额度中") { Refreshing = ["cursor"], Quotas = DemoQuotas.CursorLoading },
            new("47", "单订阅行内短名和浮层全名") { Subscriptions = ["opencode-go"], HoveredRow = Provider.OpenCodeGo, HoveredBadge = Provider.OpenCodeGo },
            new("48", "指着 Cursor：额度拆分") { Quotas = DemoQuotas.CursorBreakdown, HoveredRow = Provider.Cursor, HoveredBadge = Provider.Cursor },
            new("49", "收起时指着其余 2 个：都只有 7d") { Subscriptions = ["claudeCode", "codex", "antigravity", "cursor", "grok"], Quotas = DemoQuotas.FoldedWeekly, HoveredBadge = Provider.Cursor },
            new("50", "8 个订阅收起时指着其余 5 个") { Subscriptions = eight, HoveredBadge = Provider.KimiCode },
            // Numbers of two hours ago after a read that gave none (Mac 74, 75).
            new("74", "Antigravity 没有返回额度：指着看旧数字多久前") { Subscriptions = ["claudeCode", "codex", "antigravity", "cursor"], Quotas = DemoQuotas.AgyNoAnswer, HoveredBadge = Provider.Antigravity },
            new("75", "Antigravity 没有返回额度：显示两小时前的数字，灰色角标") { Subscriptions = ["claudeCode", "codex", "antigravity", "cursor"], Quotas = DemoQuotas.AgyNoAnswer },
            new("win-old-numbers-fold", "收起的 Antigravity 是两小时前的数字：指着其余 2 个") { Subscriptions = ["claudeCode", "codex", "cursor", "antigravity", "grok"], Quotas = DemoQuotas.AgyNoAnswer, HoveredBadge = Provider.Antigravity },

            // Windows states without a Mac scene of their own.
            new("win-remaining", "剩余模式：同一份额度写剩余") { QuotaDisplayMode = "remaining", HoveredBadge = Provider.Codex },
            new("win-selected-hover", "选中 Codex 后指着 Claude：选中的更亮") { Selected = Provider.Codex, HoveredRow = Provider.ClaudeCode, HoveredBadge = Provider.ClaudeCode },
            new("win-refreshing", "刷新额度：读取中转圈，数字留着") { Refreshing = ["claudeCode"] },
            new("win-five", "5 个订阅：其余 2 个都正常，没有角标") { Subscriptions = ["claudeCode", "codex", "cursor", "kimi-code", "grok"], Quotas = DemoQuotas.FiveCalm },
            new("win-agy", "5 个订阅：Antigravity 名字最长、两个 100%") { Subscriptions = ["claudeCode", "codex", "antigravity", "cursor", "grok"], Quotas = DemoQuotas.AgyCrowded },
            new("win-fable-alert", "Fable 快用完：角标，浮层写 Fable") { Quotas = DemoQuotas.FableAlert, HoveredBadge = Provider.ClaudeCode },
            new("win-claude-login-expired", "Claude 要重新登录：去登录") { Quotas = DemoQuotas.ClaudeLoginExpired, HoveredBadge = Provider.ClaudeCode },
            new("win-cursor-signin", "Cursor 需要登录：去登录直达设置里的登录") { Quotas = DemoQuotas.CursorSignIn, HoveredBadge = Provider.Cursor },
            new("win-cursor-expired", "Cursor 登录已失效") { Quotas = DemoQuotas.CursorSignInExpired },
            new("win-cursor-not-entitled", "未订阅 Cursor") { Quotas = DemoQuotas.CursorNotEntitled, HoveredBadge = Provider.Cursor },
            new("win-nonsub", "Claude Code 未使用订阅登录：去设置") { Quotas = DemoQuotas.ClaudeNonSubscription, HoveredBadge = Provider.ClaudeCode },
            new("win-exhausted-nowindow", "已用完（没有窗口）") { Quotas = DemoQuotas.CodexExhaustedNoWindow, HoveredBadge = Provider.Codex },
            new("win-expired", "已过重置时间：不算要留意") { Quotas = DemoQuotas.GrokExpired, HoveredBadge = Provider.Grok },
            new("win-claude-no5h-fable", "Claude 没有 5h、有 Fable：只画 7d") { Quotas = DemoQuotas.ClaudeWeeklyFable, HoveredBadge = Provider.ClaudeCode },
            new("win-claude-pro", "Claude Pro：没有 Fable") { Quotas = DemoQuotas.ClaudePro, HoveredBadge = Provider.ClaudeCode },
            new("win-claude-models", "Claude 带 Opus、Sonnet 和额外：Fable 后两行，额外最后") { Quotas = DemoQuotas.ClaudeWeeklyModels, HoveredBadge = Provider.ClaudeCode },
            new("win-claude-cache-reset", "读取超时后显示缓存，缓存里的 5h 已过重置时间：已重置，等下次读取") { Quotas = DemoQuotas.ClaudeCacheReset, HoveredBadge = Provider.ClaudeCode },
            new("win-single", "只有一个订阅：一行，点了不筛") { Subscriptions = ["claudeCode"] },
            new("win-claude-pro-single", "只开 Claude Pro 一家") { Subscriptions = ["claudeCode"], Quotas = DemoQuotas.ClaudePro },

            // A read in flight: 「重试」 waits for it.
            new("win-retry-busy", "Codex 在读、Cursor 读取失败：重试不可点") { Refreshing = ["codex"], Quotas = DemoQuotas.CursorReadFailed },
            // Sign-in start, waiting for the proxy: refreshing without providers.
            new("win-starting", "开机等代理：每家都是灰块，刷新转圈不可点") { StartupWait = true, Quotas = DemoQuotas.NeverRead },
            // Settings → 外观 → 显示订阅配额 off: neither panel draws the 订阅配额 card.
            new("win-quotas-hidden", "显示订阅配额关闭：没有订阅配额卡") { ShowQuotaSection = false },
            new("classic-quotas-hidden", "经典：显示订阅配额关闭") { Subscriptions = ["codex", "claudeCode"], ShowQuotaSection = false },
            new("classic-quotas-hidden-signed-out", "经典：没登录又关了显示订阅配额，更新数据不可点") { Subscriptions = ["codex", "claudeCode"], Linked = false, ShowQuotaSection = false },
            new("classic-sync", "经典：同步后用量变多") { Subscriptions = ["codex", "claudeCode"], SyncMovesUsage = true },

            // docs/SUBSCRIPTION_QUOTAS.md 「空态判定（不猜）」, row by row.
            State("win-empty-nowindow", "没有生效的额度窗口", "codex", b => b.Empty("codex", reason: "noWindow")),
            State("win-empty-notentitled", "未订阅 OpenCode Go", "opencode-go", b => b.Empty("opencode-go", reason: "notEntitled")),
            State("win-nonsub-kimi", "当前登录方式不含订阅额度", "kimi-code", b => b.Empty("kimi-code", reason: "sessionWithoutPlanLimits")),
            State("win-period-grok", "账期已结束 · 用一次 Grok 后更新", "grok", b => b.Empty("grok", reason: "periodEnded")),
            State("win-period-agy", "额度已重置 · 下次读取时更新", "antigravity", b => b.Empty("antigravity", reason: "periodEnded")),
            State("win-period-kimi", "上个周期已结束", "kimi-code", b => b.Empty("kimi-code", reason: "periodEnded")),
            State("win-norecord-grok", "暂无记录 · 用一次 Grok 后更新", "grok", b => b.Empty("grok", reason: "noLocalRecord")),
            State("win-norecord-agy", "用过 Antigravity 后显示", "antigravity", b => b.Empty("antigravity", reason: "noLocalRecord")),
            State("win-norecord-codex", "本机暂无记录", "codex", b => b.Empty("codex", reason: "noLocalRecord")),
            State("win-never-read", "尚未读取", "cursor", b => b.Bare("cursor")),
            State("win-unknown", "没读到额度，原因未知", "zcode", b => b.Empty("zcode")),
            State("win-not-installed", "未检测到安装", "kimi-code", b => b.Empty("kimi-code")) with { NotDetected = ["kimi-code"] },
            State("win-disabled", "订阅配额未启用", "codex", b => b.Empty("codex", status: "disabled")),

            // Sign-in and keys.
            State("win-zcode-needs-key", "ZCode 没配 Key：请在设置中配置 BigModel API Key", "zcode", b => b.Empty("zcode", status: "unauthorized", failure: "credentialsNotFound")),
            State("win-zcode-key-invalid", "ZCode Key 无效", "zcode", b => b.Empty("zcode", status: "unauthorized", failure: "credentialsRejected")),
            State("win-kimi-login", "请先登录 Kimi Code", "kimi-code", b => b.Empty("kimi-code", status: "unauthorized", failure: "credentialsNotFound")),
            State("win-agy-login", "请在 Antigravity 中登录", "antigravity", b => b.Empty("antigravity", status: "unauthorized", failure: "credentialsRejected")),
            State("win-opencode-missing", "OpenCode Go：在 OpenCode 里登录后自动显示", "opencode-go", b => b.Empty("opencode-go", failure: "credentialsNotFound")),
            State("win-opencode-expired", "OpenCode Go：打开 OpenCode 后自动显示", "opencode-go", b => b.Empty("opencode-go", failure: "credentialsExpired")),
            State("win-cursor-encrypted", "Cursor 登录信息已加密", "cursor", b => b.Empty("cursor", failure: "credentialsEncrypted")),
            State("win-cursor-refresh-failed", "Cursor 登录续期失败（可重试）", "cursor", b => b.Empty("cursor", status: "retryableError", failure: "loginRefreshFailed")),
            State("win-credential-store", "无法读取 Windows 凭据管理器", "zcode", b => b.Empty("zcode", status: "retryableError", failure: "credentialStoreUnavailable")),

            // Programs and reads.
            State("win-agy-not-installed", "请安装 agy 或 Antigravity", "antigravity", b => b.Empty("antigravity", failure: "programNotFound")),
            State("win-grok-local", "Grok 没有返回额度：本地日志的数", "grok", b => b.Local("grok")),
            State("win-node-missing", "缺少 Node.js（可重试）", "kimi-code", b => b.Empty("kimi-code", status: "retryableError", failure: "cliRuntimeMissing")),
            State("win-http-502", "接口报错 502（可重试）", "codex", b => b.Empty("codex", status: "retryableError", failure: "endpointHttpStatus", httpStatus: 502)),
            State("win-claude-not-found", "未找到 Claude Code", "claudeCode", b => b.Empty("claudeCode", failure: "claudeBinaryNotFound")),

            // Claude Desktop's record (Windows only).
            State("win-desktop-stale", "Claude 桌面端记录已过期", "claudeCode", b => b.Empty("claudeCode", failure: "desktopRecordStale", source: "desktopRecord")),
            State("win-desktop-multiple", "装了多份 Claude 桌面端", "claudeCode", b => b.Empty("claudeCode", failure: "desktopMultipleInstalls", source: "desktopRecord")),
            State("win-desktop-orgs", "Claude 桌面端记录涉及多个组织", "claudeCode", b => b.Empty("claudeCode", failure: "desktopMixedOrganizations", source: "desktopRecord")),
            State("win-desktop-unreadable", "Claude 桌面端记录无法解析", "claudeCode", b => b.Empty("claudeCode", failure: "desktopRecordUnreadable", source: "desktopRecord")),

            State("win-desktop-timeout", "读取超时后显示桌面端记录：没有重置倒计时和套餐", "claudeCode", b => b.DesktopRecord("claudeTimedOut")),
            State("win-desktop-paused", "网络出口在中国大陆，已暂停读取：桌面端记录留着", "claudeCode", b => b.DesktopRecord("egressRegionUnsupported", "CN")),
            State("win-claude-account", "和 Claude 桌面端不是同一个账号：来源写 Claude Code 登录的账号", "claudeCode", b => b.ClaudeCodeAccount()),
            State("win-claude-account-fold", "悬停其余 3 个，Claude 数字下标明与桌面端不同的账号来源", "claudeCode", b => b.ClaudeCodeAccount())
                with { Subscriptions = ["codex", "cursor", "antigravity", "grok", "claudeCode", "opencode-go"], HoveredBadge = Provider.Grok },

            // The pauses (network-privacy rule 3).
            State("win-pause-hk", "网络出口在香港，已暂停读取", "codex", b => b.Empty("codex", failure: "egressRegionUnsupported", region: "HK")),
            State("win-pause-unconfirmed", "无法确认网络出口，已暂停读取", "claudeCode", b => b.Empty("claudeCode", failure: "egressUnconfirmed")),
            State("win-pause-noproxy", "未检测到代理，已暂停读取", "codex", b => b.Empty("codex", failure: "proxyNotDetected")),
            State("win-pause-proxy-unsupported", "代理无法照着走，已暂停读取", "cursor", b => b.Empty("cursor", failure: "proxyUnsupported")),
            // The proxy app is off and its setup script cannot be read (#210): the card and the footer say so, on both panels.
            State("win-pause-proxy-unresolved", "系统代理没响应，已暂停读取和同步", "codex", b => b.Empty("codex", failure: "proxyUnresolved"))
                with { SyncStatus = "error", SyncMessage = ProxyUnresolvedSync, SyncPaused = true },
            State("win-pause-proxy-unresolved-kept", "系统代理没响应：旧数字留着", "codex", b => b.Saved("codex", "live", timedOut: false, paused: "proxyUnresolved"))
                with { SyncStatus = "error", SyncMessage = ProxyUnresolvedSync, SyncPaused = true },
            State("classic-pause-proxy-unresolved", "经典：系统代理没响应，已暂停读取和同步", "codex", b => b.Empty("codex", failure: "proxyUnresolved"))
                with { Subscriptions = ["codex", "claudeCode"], HoveredBadge = null, SyncStatus = "error", SyncMessage = ProxyUnresolvedSync, SyncPaused = true },
            State("classic-pause-proxy-unresolved-kept", "经典：系统代理没响应，旧数字留着", "codex", b => b.Saved("codex", "live", timedOut: false, paused: "proxyUnresolved"))
                with { Subscriptions = ["codex", "claudeCode"], HoveredBadge = null, SyncStatus = "error", SyncMessage = ProxyUnresolvedSync, SyncPaused = true },
        ];
    }
}

/// <summary>
/// The readings behind the scenes, after the Mac renderer's sample numbers
/// (Mac 01: Codex 5h 12% / 7d 79%, Claude 5h 36% / 7d 31% / Fable 58%,
/// Cursor mo 41%, Grok 7d 88%, …). Windows are placed relative to the
/// clock, so pace, forecasts and resets read the same every time.
/// </summary>
public sealed class DemoReadings(DateTimeOffset now)
{
    private const double Hour = 3600;
    private double Now => now.ToUnixTimeMilliseconds() / 1000.0;

    /// <summary><paramref name="remaining"/> percent left; <paramref name="due"/> percent of the window still to go.</summary>
    public JsonObject Window(double remaining, double hours, double due) => new()
    {
        ["utilization"] = 100 - remaining,
        ["resetsAt"] = Now + hours * Hour * due / 100,
        ["windowDuration"] = hours * Hour,
    };

    public JsonObject Snapshot(string provider, JsonObject? fiveHour, JsonObject? sevenDay, string? plan = null)
    {
        var q = Bare(provider);
        q["status"] = new JsonObject { ["kind"] = "ok" };
        q["source"] = "live";
        q["fetchedAt"] = Now;
        if (fiveHour != null) q["fiveHour"] = fiveHour;
        if (sevenDay != null) q["sevenDay"] = sevenDay;
        if (plan != null) q["planLabel"] = plan;
        return q;
    }

    /// <summary>A snapshot never read: no time, no reason.</summary>
    public JsonObject Bare(string provider) => new()
    {
        ["provider"] = provider,
        ["status"] = new JsonObject { ["kind"] = "noData" },
    };

    public JsonObject Empty(string provider, string status = "noData", string? reason = null, string? failure = null,
        string? source = null, int? httpStatus = null, string? region = null)
    {
        var q = Bare(provider);
        q["status"] = new JsonObject { ["kind"] = status };
        q["fetchedAt"] = Now;
        if (reason != null) q["emptyReason"] = reason;
        if (source != null) q["source"] = source;
        if (failure != null)
        {
            var f = new JsonObject { ["code"] = failure };
            if (httpStatus != null) f["status"] = httpStatus;
            if (region != null) f["region"] = region;
            q["liveFailure"] = f;
        }
        return q;
    }

    /// <summary>
    /// The design's reading of <paramref name="provider"/> from a saved source,
    /// after a live read that timed out or none (Mac <c>savedReading</c>).
    /// Claude Desktop's record carries the time it was written, an hour ago.
    /// <paramref name="paused"/>: the code of the pause that kept these numbers instead.
    /// </summary>
    public JsonObject Saved(string provider, string source, bool timedOut, string? paused = null)
    {
        var q = Design()[provider];
        q["fetchedAt"] = Now;
        q["source"] = source;
        if (timedOut || paused != null) q["liveFailure"] = new JsonObject { ["code"] = paused ?? "endpointTimedOut" };
        if (source == "desktopRecord") q["dataAsOf"] = Now - Hour;
        return q;
    }

    /// <summary>Claude Desktop's record as the backend sends it, standing in for a live read that <paramref name="failure"/> stopped.</summary>
    public JsonObject DesktopRecord(string failure, string? region = null)
    {
        var q = Empty("claudeCode", status: "ok", failure: failure, source: "desktopRecord", region: region);
        q["meters"] = Array(Meter("desktop-fh", "5h", new JsonObject { ["utilization"] = 64 }), Meter("desktop-sd", "7d", new JsonObject { ["utilization"] = 69 }));
        q["sourceLabel"] = "Claude 桌面历史额度 · 非实时 · 非本机独占用量";
        q["dataAsOf"] = Now - Hour;
        return q;
    }

    /// <summary>Claude Code's numbers while Claude Desktop is signed in to another account.</summary>
    public JsonObject ClaudeCodeAccount()
    {
        var q = Claude();
        q["sourceLabel"] = "Claude Code 登录的账号";
        return q;
    }

    /// <summary>Grok's week from its own log because the live read gave nothing (Windows: 「来源：本地日志 · 没有返回额度」).</summary>
    public JsonObject Local(string provider)
    {
        var q = Snapshot(provider, null, Window(88, 168, 71));
        q["source"] = "localLog";
        q["liveFailure"] = new JsonObject { ["code"] = "programNoAnswer" };
        return q;
    }

    private static JsonObject Meter(string id, string label, JsonObject window)
    {
        var m = new JsonObject { ["id"] = id, ["label"] = label };
        foreach (var (key, value) in window) m[key] = value?.DeepClone();
        return m;
    }

    private JsonObject Fable(double remaining, double due) => Meter("fable", "Fable", Window(remaining, 168, due));

    private static JsonArray Array(params JsonObject[] items) => new(items.Select(i => (JsonNode)i).ToArray());

    private JsonObject Codex()
    {
        var q = Snapshot("codex", Window(12, 5, 29), Window(79, 168, 53), "Plus");
        q["resetCreditsCount"] = 2;
        return q;
    }

    private JsonObject CodexNormal() => Snapshot("codex", Window(62, 5, 29), Window(79, 168, 53), "Plus");

    private JsonObject Claude()
    {
        var q = Snapshot("claudeCode", Window(36, 5, 16), Window(31, 168, 39), "Max");
        q["modelScopedMeters"] = Array(Fable(58, 39));
        return q;
    }

    private JsonObject ClaudeNormal() => Snapshot("claudeCode", Window(36, 5, 16), Window(53, 168, 39), "Max");

    private Dictionary<string, JsonObject> Design()
    {
        var cursor = Bare("cursor");
        cursor["status"] = new JsonObject { ["kind"] = "ok" };
        cursor["meters"] = Array(Meter("plan", "Month", Window(41, 720, 42)));
        cursor["planLabel"] = "Pro";
        cursor["source"] = "live";
        cursor["fetchedAt"] = Now;
        var opencode = Bare("opencode-go");
        opencode["status"] = new JsonObject { ["kind"] = "ok" };
        opencode["meters"] = Array(
            Meter("rolling", "5h", Window(64, 5, 16)),
            Meter("weekly", "Weekly", Window(48, 168, 42)),
            new JsonObject { ["id"] = "monthly", ["label"] = "Monthly", ["utilization"] = 78 });
        opencode["source"] = "live";
        opencode["fetchedAt"] = Now;
        return new()
        {
            ["codex"] = Codex(),
            ["claudeCode"] = Claude(),
            ["cursor"] = cursor,
            ["grok"] = Snapshot("grok", null, Window(88, 168, 71)),
            ["antigravity"] = Snapshot("antigravity", Window(9, 5, 22), Window(70, 168, 62)),
            ["kimi-code"] = Snapshot("kimi-code", Window(71, 5, 34), Window(40, 168, 52)),
            ["opencode-go"] = opencode,
            ["zcode"] = Snapshot("zcode", null, Window(72, 168, 67)),
        };
    }

    /// <summary>Every provider's reading for a scene (only the enabled ones are sent).</summary>
    public Dictionary<string, JsonObject> For(DemoScene scene)
    {
        var all = Design();
        void Set(JsonObject q) => all[(string)q["provider"]!] = q;
        foreach (var q in all.Values) q["fetchedAt"] ??= Now;
        switch (scene.Quotas)
        {
            case DemoQuotas.AppearanceSample:
                Set(Snapshot("claudeCode", Window(36, 5, 60), Window(31, 168, 64.0 / 168 * 100), "Max"));
                var sampleCodex = Snapshot("codex", Window(12, 5, 60), Window(79, 168, 88.0 / 168 * 100), "Plus");
                sampleCodex["resetCreditsCount"] = 2;
                Set(sampleCodex);
                var sampleCursor = Snapshot("cursor", null, null);
                sampleCursor["meters"] = Array(Meter("month", "mo", Window(41, 720, 300.0 / 720 * 100)));
                Set(sampleCursor);
                Set(Snapshot("grok", null, Window(88, 168, 105.0 / 168 * 100)));
                break;
            case DemoQuotas.Normal:
                Set(ClaudeNormal());
                Set(CodexNormal());
                break;
            case DemoQuotas.CodexRedClaudeNormal:
                Set(ClaudeNormal());
                break;
            case DemoQuotas.ClaudeFastCodexNormal:
                Set(CodexNormal());
                break;
            case DemoQuotas.FiveCalm:
                Set(Snapshot("kimi-code", Window(71, 5, 34), Window(60, 168, 52)));
                break;
            case DemoQuotas.Special:
                Set(Snapshot("codex", Window(0, 5, 40), Window(79, 168, 53)));
                Set(Empty("claudeCode", status: "unauthorized", failure: "credentialsNotFound"));
                Set(Empty("cursor", status: "retryableError", failure: "endpointTimedOut"));
                Set(Empty("kimi-code", reason: "sessionWithoutPlanLimits"));
                break;
            case DemoQuotas.FableAlert:
            {
                var claude = Snapshot("claudeCode", Window(36, 5, 16), Window(53, 168, 39), "Max");
                claude["modelScopedMeters"] = Array(Fable(9, 61));
                Set(claude);
                break;
            }
            case DemoQuotas.ClaudeExtra:
            {
                // The Mac's pay-as-you-go spend (18 of 100) is a fourth row 「额外 82%」. The backend
                // sends Claude's extra_usage (used_credits 1800, monthly_limit 10000) as exactly this meter.
                var claude = Claude();
                claude["meters"] = Array(new JsonObject { ["id"] = "on-demand", ["label"] = "额外", ["utilization"] = 18 });
                Set(claude);
                break;
            }
            case DemoQuotas.ClaudeCacheReset:
            {
                // ~/.claude.json read six hours after Claude Code wrote it, as the backend sends it: the 5h
                // window past its reset keeps its percentage and reset time without its length; no plan badge.
                var claude = Snapshot("claudeCode", new JsonObject { ["utilization"] = 64, ["resetsAt"] = Now - 2 * Hour },
                    Window(31, 168, 39));
                claude["source"] = "cache";
                claude["fetchedAt"] = Now - 6 * Hour;
                claude["dataAsOf"] = Now - 6 * Hour;
                claude["liveFailure"] = new JsonObject { ["code"] = "claudeTimedOut" };
                Set(claude);
                break;
            }
            case DemoQuotas.ClaudeWeeklyModels:
            {
                // A reply with seven_day_opus, seven_day_sonnet and extra_usage as the backend sends it: the two
                // windows after the named rows under their reserved ids, the spend as the on-demand meter.
                var claude = Claude();
                claude["modelScopedMeters"] = Array(Fable(58, 39), Meter("seven_day_opus", "Opus", Window(47, 168, 39)),
                    Meter("seven_day_sonnet", "Sonnet", Window(88, 168, 39)));
                claude["meters"] = Array(new JsonObject { ["id"] = "on-demand", ["label"] = "额外", ["utilization"] = 18 });
                Set(claude);
                break;
            }
            case DemoQuotas.CursorLoading:
                Set(Bare("cursor"));
                break;
            case DemoQuotas.CursorReadFailed:
            {
                var cursor = Empty("cursor", status: "retryableError", failure: "endpointTimedOut");
                cursor["planLabel"] = "Pro";
                Set(cursor);
                break;
            }
            case DemoQuotas.ClaudeLoginExpired:
            {
                var claude = Empty("claudeCode", status: "unauthorized", failure: "credentialsRejected");
                claude["planLabel"] = "Max";
                Set(claude);
                break;
            }
            case DemoQuotas.CursorNotEntitled:
                Set(Empty("cursor", reason: "notEntitled"));
                break;
            case DemoQuotas.ClaudeStale:
            {
                var claude = Claude();
                claude.Remove("modelScopedMeters");
                claude["source"] = "cache";
                claude["liveFailure"] = new JsonObject { ["code"] = "claudeTimedOut" };
                Set(claude);
                break;
            }
            case DemoQuotas.Dots:
                Set(Empty("claudeCode", status: "unauthorized", failure: "credentialsNotFound"));
                Set(Empty("cursor", status: "retryableError", failure: "endpointTimedOut"));
                break;
            case DemoQuotas.CursorSignIn:
            {
                var cursor = Empty("cursor");
                cursor["signIn"] = "required";
                Set(cursor);
                break;
            }
            case DemoQuotas.CursorSignInExpired:
            {
                var cursor = Empty("cursor");
                cursor["signIn"] = "expired";
                Set(cursor);
                break;
            }
            case DemoQuotas.CodexPausedKept:
            {
                var codex = Codex();
                codex["source"] = "cache";
                codex["liveFailure"] = new JsonObject { ["code"] = "egressRegionUnsupported", ["region"] = "CN" };
                Set(codex);
                break;
            }
            case DemoQuotas.CodexPausedEmpty:
                Set(Empty("codex", failure: "egressRegionUnsupported", region: "CN"));
                break;
            case DemoQuotas.ClaudePolicy:
                Set(Empty("claudeCode", reason: "nonessentialTrafficDisabled"));
                break;
            case DemoQuotas.ClaudePolicyKept:
            {
                // Windows reads Claude Desktop's record (no network) and shows it as such:
                // the record's note and time, no policy line (the Mac adds the policy reason).
                var claude = Snapshot("claudeCode", new JsonObject { ["utilization"] = 64 }, new JsonObject { ["utilization"] = 69 }, "Max");
                claude["source"] = "desktopRecord";
                claude["dataAsOf"] = Now - Hour;
                Set(claude);
                break;
            }
            case DemoQuotas.ClaudeNonSubscription:
                Set(Empty("claudeCode", reason: "sessionWithoutPlanLimits"));
                break;
            case DemoQuotas.CodexExhaustedNoWindow:
                Set(Empty("codex", reason: "limitReached"));
                break;
            case DemoQuotas.GrokExpired:
                Set(Snapshot("grok", null, new JsonObject { ["utilization"] = 40, ["resetsAt"] = Now - Hour, ["windowDuration"] = 168 * Hour }));
                break;
            case DemoQuotas.ClaudeWeeklyFable:
            {
                var claude = Snapshot("claudeCode", null, Window(62, 168, 55), "Max");
                claude["modelScopedMeters"] = Array(Fable(41, 55));
                Set(claude);
                break;
            }
            case DemoQuotas.ClaudePro:
                Set(Snapshot("claudeCode", Window(58, 5, 40), Window(74, 168, 60), "Pro"));
                break;
            case DemoQuotas.AgyCrowded:
                Set(Snapshot("codex", null, Window(53, 168, 64), "Pro"));
                Set(Snapshot("claudeCode", Window(99, 5, 88), Window(39, 168, 21), "Max"));
                Set(Snapshot("antigravity", new JsonObject { ["utilization"] = 0 }, Window(100, 168, 91)));
                break;
            case DemoQuotas.AgyNoAnswer:
            {
                var agy = Snapshot("antigravity", Window(83, 5, 70), Window(92, 168, 88));
                agy["source"] = "cache";
                agy["liveFailure"] = new JsonObject { ["code"] = "programNoAnswer" };
                agy["dataAsOf"] = Now - 2.1 * Hour;
                Set(agy);
                break;
            }
            case DemoQuotas.CursorBreakdown:
            {
                var cursor = Bare("cursor");
                cursor["status"] = new JsonObject { ["kind"] = "ok" };
                var plan = Meter("plan", "Month", Window(40, 720, 42));
                plan["breakdown"] = Array(
                    new JsonObject { ["label"] = "自家模型", ["utilization"] = 40 },
                    new JsonObject { ["label"] = "第三方模型", ["utilization"] = 20 });
                cursor["meters"] = Array(plan, new JsonObject { ["id"] = "on-demand", ["label"] = "On-demand", ["utilization"] = 12 });
                cursor["planLabel"] = "Pro";
                cursor["source"] = "live";
                cursor["fetchedAt"] = Now;
                Set(cursor);
                break;
            }
            case DemoQuotas.KimiIncompatible:
                Set(Empty("kimi-code", status: "error", failure: "cliSchemaMismatch"));
                break;
            case DemoQuotas.FoldedWeekly:
                Set(Snapshot("cursor", null, Window(63, 168, 48), "Pro"));
                Set(Snapshot("grok", null, Window(88, 168, 71)));
                break;
            case DemoQuotas.NeverRead:
                foreach (var id in all.Keys.ToArray()) all[id] = Bare(id);
                break;
            case DemoQuotas.Custom when scene.Reading is { } reading:
                Set(reading.Read(this));
                break;
        }
        return all;
    }
}
