using System;
using System.Linq;

namespace VibeUsage.App.Panel;

/// <summary>
/// What the footer's left side says about syncing (Mac <c>ModernSyncLabel</c>,
/// #258): it is only shown, not clicked; 「更新数据」 on the right syncs. Pure,
/// so the wording is unit-tested.
/// </summary>
public abstract record SyncLabel
{
    /// <summary>「同步中 · 上次同步 26 分钟前」, or 「同步中」 before any sync succeeded.</summary>
    public sealed record Syncing(string? LastSuccess) : SyncLabel
    {
        public string Text => LastSuccess is { } last ? $"同步中 · 上次同步 {last}" : "同步中";
    }

    /// <summary>「同步出错」 + the first line of the reason; <paramref name="Detail"/> is the full message (tooltip).</summary>
    public sealed record Failed(string Reason, string Detail) : SyncLabel;

    /// <summary>「读不到系统代理设置，已暂停同步」: a sync held back by the system proxy (#210). The sentence says it all, without 「同步出错」.</summary>
    public sealed record Paused(string Text) : SyncLabel;

    /// <summary>「上次同步 26 分钟前」.</summary>
    public sealed record Synced(string Ago) : SyncLabel
    {
        public string Text => "上次同步 " + Ago;
    }

    public sealed record Never : SyncLabel
    {
        public const string Text = "还没同步过";
    }

    private const string FailurePrefix = "同步失败: ";

    /// <param name="status">The backend's <c>sync-state</c> status: idle, syncing, success or error.</param>
    /// <param name="paused">The error is a pause (<c>SyncState.Paused</c>).</param>
    public static SyncLabel Make(string status, string? message, DateTimeOffset? lastSuccess, DateTimeOffset now, bool paused = false)
    {
        var relative = lastSuccess is { } last ? Relative(last, now) : null;
        switch (status)
        {
            case "syncing":
                return new Syncing(relative);
            case "error" when paused && message is { Length: > 0 }:
                return new Paused(message);
            case "error":
                var detail = message ?? "";
                var reason = detail.StartsWith(FailurePrefix, StringComparison.Ordinal) ? detail[FailurePrefix.Length..] : detail;
                reason = reason.Split('\n', '\r').FirstOrDefault() ?? "";
                return new Failed(reason.Trim(), detail);
            default:
                return relative is { } r ? new Synced(r) : new Never();
        }
    }

    /// <summary>Mac <c>Formatters.formatRelativeTime</c>.</summary>
    public static string Relative(DateTimeOffset date, DateTimeOffset now)
    {
        var seconds = (now - date).TotalSeconds;
        if (seconds < 60) return "刚刚";
        if (seconds < 3600) return $"{(int)(seconds / 60)} 分钟前";
        if (seconds < 86400) return $"{(int)(seconds / 3600)} 小时前";
        return $"{(int)(seconds / 86400)} 天前";
    }
}
