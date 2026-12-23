using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VibeUsage.App.Settings;

/// <summary>One source in one of the CLI's syncs.</summary>
public sealed record CliSyncTool
{
    /// <summary>The parser read something in that sync.</summary>
    public bool HasData { get; init; }
    public bool Skipped { get; init; }
    public bool Indexing { get; init; }
    public string? Error { get; init; }
    public IReadOnlyDictionary<string, long> Warnings { get; init; } = new Dictionary<string, long>();
    public long ServerDropped { get; init; }
    public long WindowsHeld { get; init; }
    public long WindowsRejected { get; init; }

    /// <summary>Codes for whatever kept this source from a clean read; empty when healthy.</summary>
    public IReadOnlyList<string> Problems(string source)
    {
        var codes = new List<string>();
        if (Error != null) codes.Add("error:" + Error);
        if (Indexing) codes.Add("indexing");
        // Cursor only re-reads recent windows and marks every result skipped.
        if (Skipped && !Indexing && source != "cursor") codes.Add("incomplete");
        codes.AddRange(Warnings.OrderBy(w => w.Key, StringComparer.Ordinal).Select(w => $"{w.Key}×{w.Value}"));
        if (ServerDropped > 0) codes.Add($"server_dropped×{ServerDropped}");
        if (WindowsHeld > 0) codes.Add($"window_held×{WindowsHeld}");
        if (WindowsRejected > 0) codes.Add($"window_rejected×{WindowsRejected}");
        return codes;
    }
}

public sealed record CliSyncEntry
{
    public string? CliVersion { get; init; }
    /// <summary>success, failed or partial; null when the sync never recorded an end.</summary>
    public string? Result { get; init; }
    public string? Failure { get; init; }
    /// <summary>Only for <c>server_error</c>.</summary>
    public long? HttpStatus { get; init; }
    /// <summary>A parser pass finished, so a source missing from <see cref="Tools"/> ran and had nothing to report, unless it is still <see cref="Pending"/>.</summary>
    public bool Parsed { get; init; }
    public IReadOnlyList<string> Pending { get; init; } = [];
    public IReadOnlyDictionary<string, CliSyncTool> Tools { get; init; } = new Dictionary<string, CliSyncTool>();
}

/// <summary>
/// What <c>vibe-usage doctor --json</c> reports about each source, read from
/// the CLI's own record of its last ten syncs (<c>sync-history.json</c>, Mac
/// <c>CLISyncHistory</c>). <c>doctor</c> itself also sends two requests;
/// reading the file sends none. Only the fixed codes below, source ids,
/// version numbers and counts are kept, the CLI's own rule in
/// <c>sanitizeSyncEntry</c>.
/// </summary>
/// <param name="Entries">Newest first.</param>
public sealed record CliSyncHistory(IReadOnlyList<CliSyncEntry> Entries)
{
    private const int Limit = 10;
    private const string UnknownCode = "unknown_code";
    private static readonly string[] Results = ["success", "failed", "partial"];

    /// <summary>The CLI's <c>SYNC_FAILURE_CODES</c>.</summary>
    private static readonly HashSet<string> FailureCodes =
    [
        "unauthorized", "settings_unavailable", "network_failed", "server_error", "invalid_response",
        "codex_held", "window_guard_held", "proxy_unresolved", "config_changed", "unexpected_error",
    ];

    /// <summary>The CLI's <c>warning-codes.js</c>.</summary>
    internal static readonly HashSet<string> WarningCodes =
    [
        "read_failed", "dir_unreadable", "extra_root_unavailable", "extra_root_read_failed",
        "unsupported_format", "usage_missing", "legacy_sessions_pending", "merge_failed",
        "store_unavailable", "sqlite_unavailable", "decoder_unavailable", "cursor_token_encrypted",
        "cursor_login_expired", "cursor_app_account", "proxy_unsupported", "auth_rejected",
        "network_timeout", "network_failed", "remote_http_error", "export_unusable", "fallback_used",
        "backfill_paused", "account_changed", "events_regressed", "upload_withheld", "parser_error",
        "invalid_result", "other",
    ];

    /// <summary>The CLI's <c>SOURCE_RE</c>.</summary>
    public static bool IsSourceId(string id) => Regex.IsMatch(id, @"\A[a-z0-9][a-z0-9-]{0,39}\z");

    /// <summary><c>0.15.21</c>, <c>1.0.0-beta.1</c>, a build number; null for anything else.</summary>
    public static string? Version(string? text) =>
        text is { Length: <= 40 } && Regex.IsMatch(text, @"\A[0-9]+(\.[0-9]+)*(-[0-9A-Za-z.]+)?\z") ? text : null;

    /// <summary>Null for anything but a schemaVersion 1 record.</summary>
    public static CliSyncHistory? Parse(string? text)
    {
        if (text == null) return null;
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (Field(root, "schemaVersion") is not { ValueKind: JsonValueKind.Number } version
                || !version.TryGetInt64(out long schema) || schema != 1
                || Field(root, "entries") is not { ValueKind: JsonValueKind.Array } entries) return null;
            // The file is oldest first.
            return new(entries.EnumerateArray().TakeLast(Limit).Reverse()
                .Where(e => e.ValueKind == JsonValueKind.Object).Select(Entry).ToArray());
        }
        // InvalidOperationException: a string with a broken escape.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static CliSyncEntry Entry(JsonElement raw)
    {
        string? result = null, failure = null;
        long? status = null;
        if (String(raw, "endedAt") != null && String(raw, "result") is { } end && Results.Contains(end))
        {
            result = end;
            if (end != "success" && Field(raw, "failure") is { } details && String(details, "code") is { } code)
            {
                failure = FailureCodes.Contains(code) ? code : UnknownCode;
                if (code == "server_error" && Count(details, "status") is >= 100 and <= 599 and var http) status = http;
            }
        }
        var tools = new Dictionary<string, CliSyncTool>();
        if (Field(raw, "tools") is { ValueKind: JsonValueKind.Object } list)
        {
            foreach (var tool in list.EnumerateObject())
                if (IsSourceId(tool.Name) && tool.Value.ValueKind == JsonValueKind.Object) tools[tool.Name] = Tool(tool.Value);
        }
        return new CliSyncEntry
        {
            CliVersion = Version(String(raw, "cliVersion")),
            Result = result,
            Failure = failure,
            HttpStatus = status,
            Parsed = True(raw, "parsed"),
            Pending = Field(raw, "pending") is { ValueKind: JsonValueKind.Array } pending
                ? pending.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString()!).Where(IsSourceId).ToArray()
                : [],
            Tools = tools,
        };
    }

    private static CliSyncTool Tool(JsonElement raw)
    {
        static string Known(string code) => WarningCodes.Contains(code) ? code : UnknownCode;
        var warnings = new Dictionary<string, long>();
        if (Field(raw, "warnings") is { ValueKind: JsonValueKind.Object } list)
        {
            foreach (var warning in list.EnumerateObject())
                if (Count(warning.Value) is > 0 and var times) warnings[Known(warning.Name)] = warnings.GetValueOrDefault(Known(warning.Name)) + times;
        }
        var windows = Field(raw, "windowGuard");
        return new CliSyncTool
        {
            HasData = Count(raw, "buckets") > 0 || Count(raw, "sessions") > 0,
            Skipped = True(raw, "skipped"),
            Indexing = Field(raw, "indexing") is { ValueKind: JsonValueKind.Object },
            Error = String(raw, "error") is { } error ? Known(error) : null,
            Warnings = warnings,
            ServerDropped = Count(raw, "serverDropped"),
            WindowsHeld = windows is { } held ? Count(held, "held") : 0,
            WindowsRejected = windows is { } rejected ? Count(rejected, "rejected") : 0,
        };
    }

    private static JsonElement? Field(JsonElement raw, string name) =>
        raw.ValueKind == JsonValueKind.Object && raw.TryGetProperty(name, out var value) ? value : null;

    private static string? String(JsonElement raw, string name) =>
        Field(raw, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static bool True(JsonElement raw, string name) => Field(raw, name) is { ValueKind: JsonValueKind.True };

    private static long Count(JsonElement raw, string name) => Field(raw, name) is { } value ? Count(value) : 0;

    private static long Count(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long count) ? Math.Max(0, count) : 0;

    /// <summary><c>doctor</c>'s <c>lastSync</c>: the source in the newest sync whose parsers finished for it; null when there is none.</summary>
    public CliSyncTool? LastSync(string source)
    {
        var entry = Entries.FirstOrDefault(e => e.Tools.ContainsKey(source) || e.Parsed && !e.Pending.Contains(source));
        return entry == null ? null : entry.Tools.GetValueOrDefault(source) ?? new CliSyncTool();
    }
}
