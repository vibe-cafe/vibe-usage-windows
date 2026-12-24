using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using VibeUsage.Backend;

namespace VibeUsage.App.Settings;

/// <summary>
/// 「反馈问题」 on 用量来源 (Mac <c>UsageSourceFeedback</c>): the address of
/// GitHub's new-issue page with the title and body filled in. The app opens
/// it in the browser and sends nothing itself; the user reads, completes and
/// submits the issue there.
///
/// The issue is public, so the diagnostic part is narrower than
/// 「复制诊断信息」: versions, source ids and fixed codes only, built from
/// typed fields. <see cref="Redact"/> scans the finished text once more.
/// </summary>
public static class UsageSourceFeedback
{
    /// <summary>
    /// Longest address, percent-encoded (one Chinese character takes nine).
    /// The Mac allows 3600. Windows documents about 2083 for an address handed
    /// to the browser; 3600 did arrive whole on build 26100 with Edge
    /// (2026-12-23), older versions were not tried.
    /// </summary>
    public const int MaxUrlLength = 2000;

    /// <summary>How long the button collects before the page opens with what there is.</summary>
    public static readonly TimeSpan CollectionLimit = TimeSpan.FromSeconds(8);

    /// <param name="Sources">The page's list or failure; still <see cref="SourcesState.Loading"/> when it did not answer in time.</param>
    /// <param name="AppSyncs">The app's own sync records, newest first; null when they were not read.</param>
    /// <param name="Facts">Null when they were not read.</param>
    public sealed record Input(string? AppVersion, SourcesState Sources, SyncRecord[]? AppSyncs, UsageFeedbackFacts? Facts)
    {
        internal CliSyncHistory? History { get; } = CliSyncHistory.Parse(Facts?.CliSyncHistory);
    }

    // -- the page ---------------------------------------------------------------------------------

    public const string Title = "用量不对：";

    /// <summary>What the user fills in. Never shortened.</summary>
    public const string Template = "### 哪个工具不对\n\n\n### 看到的是什么\n\n\n### 应该是多少\n\n\n";

    /// <summary>The source lines give way from the last one up when the address would be too long, as few as needed; the rest has a fixed upper size.</summary>
    public static string Url(Input input)
    {
        string Address(int kept) =>
            $"{SettingsRules.CliRepository}/issues/new?title={Encode(Title)}&body={Encode(Body(input, kept))}";

        int fits = SourceLines(input).Count;
        var complete = Address(fits);
        if (complete.Length <= MaxUrlLength) return complete;
        int low = 0;
        while (fits - low > 1)
        {
            int middle = (low + fits) / 2;
            if (Address(middle).Length <= MaxUrlLength) low = middle;
            else fits = middle;
        }
        return Address(low);
    }

    public static string Body(Input input, int keptSourceLines = int.MaxValue)
    {
        var all = SourceLines(input);
        var lines = EnvironmentLines(input).Concat(all.Take(keptSourceLines)).ToList();
        if (keptSourceLines < all.Count) lines.Add("其余来源太长，已省略");
        // A code block keeps `_` and `#` in the codes from being formatted.
        return Redact($"{Template}### 诊断信息\n```\n{string.Join("\n", lines)}\n```\n");
    }

    /// <summary>Everything outside RFC 3986's unreserved set is encoded.</summary>
    public static string Encode(string text) => Uri.EscapeDataString(text);

    // -- the diagnostic lines -----------------------------------------------------------------------

    private const string Unread = "没取到";

    public static IReadOnlyList<string> EnvironmentLines(Input input)
    {
        var facts = input.Facts;
        var build = CliSyncHistory.Version(facts?.AppBuild) is { } number ? $" ({number})" : "";
        return new[]
        {
            $"App：{CliSyncHistory.Version(input.AppVersion) ?? Unread}{build}",
            $"系统：{(facts == null ? Unread : SystemText(facts.System))}",
            $"运行环境：{RuntimeText(facts?.Runtime)}",
            $"CLI：{CliText(CliSyncHistory.Version(facts?.CachedCliVersion), input.History)}",
            $"最近同步：{(input.AppSyncs == null ? Unread : input.AppSyncs.FirstOrDefault() is { } last ? SyncText(last) : "暂无记录")}",
            $"CLI 同步记录：{HistoryText(input.History)}",
            $"来源：{SourcesText(input)}",
        };
    }

    private static string SystemText(SystemFacts system)
    {
        var parts = new List<string> { "Windows" };
        if (system.WindowsRelease is { } release) parts.Add($"{release}");
        if (system.DisplayVersion is { } version) parts.Add(version);
        if (system.Build is { } build) parts.Add($"(build {build})");
        parts.Add(system.Architecture);
        return string.Join(" ", parts);
    }

    private static string RuntimeText(RuntimeFacts? runtime)
    {
        if (runtime?.State == "unavailable") return UsageSources.RuntimeMissing;
        var name = runtime?.Kind switch
        {
            "bundledNode" => "App 自带 Node",
            "systemNode" => "系统 Node",
            "bun" => "Bun",
            _ => null,
        };
        if (name == null) return Unread;
        return name + (CliSyncHistory.Version(runtime!.Version) is { } version ? $" {version}" : "（版本未知）");
    }

    /// <summary>Both versions when they differ: a background service may still sync with its own CLI, or the launcher updated after the last sync.</summary>
    private static string CliText(string? cached, CliSyncHistory? history)
    {
        var synced = history?.Entries.FirstOrDefault()?.CliVersion;
        return cached != null && synced != null && cached != synced ? $"{cached}（最近同步用 {synced}）" : cached ?? synced ?? Unread;
    }

    private static string HistoryText(CliSyncHistory? history)
    {
        if (history == null) return Unread;
        if (history.Entries.FirstOrDefault() is not { } last) return "暂无记录";
        return last.Result == null ? "unfinished"
            : string.Join(" ", new[] { last.Result, last.Failure, last.HttpStatus?.ToString() }.Where(part => part != null));
    }

    private static string SourcesText(Input input)
    {
        var standIn = input.History?.Entries.Count > 0 ? "，清单来自同步记录" : "";
        return input.Sources switch
        {
            SourcesState.Loaded(var sources) => $"检测到 {sources.Count(s => s.Detected)} 个，未检测到 {sources.Count(s => !s.Detected)} 个",
            SourcesState.Failed failure => $"检测失败（{UsageSources.Text(failure)}）{standIn}",
            _ => $"{Unread}（检测还没完成）{standIn}",
        };
    }

    /// <summary>The app's own last sync (Mac <c>DiagnosticSummary.syncResultText</c>).</summary>
    private static string SyncText(SyncRecord record)
    {
        var result = record.Outcome switch
        {
            "success" => "成功",
            "timedOut" => "超时，120s 时被 App 结束",
            "cliStartupFailed" => $"CLI 启动阶段失败（{ReasonText(record.Reason)}）",
            _ => $"失败（{ReasonText(record.Reason)}）",
        };
        return record.CliFallback is { } stage ? $"{result} · 用了本机缓存的 CLI（{FallbackText(stage)}）" : result;
    }

    private static string FallbackText(string stage) => stage switch
    {
        "network" => "连不上 npm 源",
        "registry" => "npm 源返回错误",
        "download" => "新版下载或校验失败",
        "install" => "新版安装失败",
        _ => "原因未知",
    };

    private static string ReasonText(SyncReason? reason) => reason?.Code switch
    {
        "runtimeUnavailable" => "没有可用的 Node.js 或 Bun",
        "spawnFailed" => "运行环境无法启动",
        "launcher" => reason.Stage switch
        {
            "network" => "启动脚本连不上 npm 源",
            "registry" => "npm 源返回错误",
            "download" => "下载或校验 CLI 失败",
            "install" => "安装 CLI 失败",
            _ => "启动脚本其他错误",
        },
        "keyRejected" => "Key 被服务器拒绝",
        "serverStatus" => $"服务器错误 {reason.Status?.ToString() ?? "未知状态码"}",
        "cliExit" => $"退出码 {reason.ExitCode?.ToString() ?? "未知"}",
        "waitFailed" => "等待进程失败",
        _ => "原因未知",
    };

    /// <summary>
    /// Sources with something wrong first, one line each, then the healthy
    /// ones grouped by state. As in <c>doctor</c>, a source that was not
    /// detected counts only when its last sync had data or a problem.
    /// </summary>
    public static IReadOnlyList<string> SourceLines(Input input)
    {
        var loaded = input.Sources is SourcesState.Loaded(var sources)
            ? sources.Where(s => CliSyncHistory.IsSourceId(s.Id)).ToArray() : null;
        if (input.History is not { } history)
        {
            var detected = (loaded ?? []).Where(s => s.Detected).Select(s => s.Id).ToArray();
            var state = "来源状态：" + Unread;
            return detected.Length == 0 ? new[] { state } : new[] { "检测到：" + string.Join(" ", detected), state };
        }
        // No list: the sources the sync record names, whether detected or not.
        var listed = loaded ?? history.Entries.SelectMany(e => e.Tools.Keys).Distinct().Order(StringComparer.Ordinal)
            .Select(id => new UsageSource(id, id, false, [])).ToArray();

        var lines = new List<string>();
        var groups = new Dictionary<string, List<string>> { ["no_data"] = [], ["no_record"] = [], ["ok"] = [], ["merged"] = [] };
        foreach (var source in listed)
        {
            // Uploaded under other sources, so it has no sync state of its own.
            bool merged = source.MergedInto.Count > 0;
            var last = merged ? null : history.LastSync(source.Id);
            var problems = last?.Problems(source.Id) ?? [];
            var name = source.Id + (source.Detected || loaded == null ? "" : "（未检测到）");
            if (problems.Count > 0) lines.Add($"{name}：{string.Join(" ", problems)}");
            else if (source.Detected || last?.HasData == true)
                groups[merged ? "merged" : last == null ? "no_record" : last.HasData ? "ok" : "no_data"].Add(name);
        }
        lines.AddRange(groups.Where(g => g.Value.Count > 0).Select(g => $"{g.Key}：{string.Join(" ", g.Value)}"));
        return lines;
    }

    // -- the last filter ----------------------------------------------------------------------------

    private const string Mask = "***";

    /// <summary>
    /// Mac <c>DiagnosticRedactor</c> with the Windows paths: the text is
    /// already built from typed fields and fixed words, so nothing matches;
    /// this keeps a mistake there from leaking a path, a key, a token, an
    /// email or a proxy address.
    /// </summary>
    public static string Redact(string text)
    {
        // A path runs to the end of its field: folder names may contain spaces.
        const string field = @"[^·\n（）]*";
        foreach (var pattern in new[]
        {
            // Any address: proxies (with or without user:password), hosts with query strings.
            @"[A-Za-z][A-Za-z0-9+.\-]*://\S+",
            @"[A-Za-z]:[\\/]" + field,
            @"\\\\" + field,
            @"(?i)/(?:Users|home)/" + field,
            // A Claude-encoded project directory (`C--Users-<name>-Coding-<project>`).
            @"(?i)(?:\b[a-z]-)?-(?:Users|home)-" + field,
            @"\bvbu_\S*",
            @"\bsk-[A-Za-z0-9_\-]+",
            @"(?i)\bBearer\s+\S+",
            @"\beyJ[A-Za-z0-9_\-.=+/]*",
            @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}",
        }) text = Regex.Replace(text, pattern, Mask);
        // Long opaque strings, except variable names.
        return Regex.Replace(text, @"[A-Za-z0-9_\-.=+/]{40,}",
            match => Regex.IsMatch(match.Value, @"\A[A-Z0-9_]+\z") ? match.Value : Mask);
    }
}
