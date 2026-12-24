using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using VibeUsage.Backend;

namespace VibeUsage.App.Settings;

/// <summary>A tool the CLI can collect usage from; <paramref name="MergedInto"/> names the sources it is uploaded under when it has none of its own.</summary>
public sealed record UsageSource(string Id, string Name, bool Detected, IReadOnlyList<string> MergedInto);

public enum SourcesFailure { RuntimeMissing, CliOutdated, UnsupportedSchema, TimedOut, UnrecognizedOutput, CliFailed }

/// <summary>What 用量来源 shows (Mac <c>UsageSourcesState</c>).</summary>
public abstract record SourcesState
{
    /// <summary>The page has not been opened since the window was.</summary>
    public sealed record Idle : SourcesState;
    public sealed record Loading : SourcesState;
    public sealed record Loaded(IReadOnlyList<UsageSource> Sources) : SourcesState;
    /// <param name="Received">The schema version of <see cref="SourcesFailure.UnsupportedSchema"/>.</param>
    public sealed record Failed(SourcesFailure Reason, long Received = 0) : SourcesState;
}

/// <summary>
/// The CLI's versioned answer to <c>source discover --json</c> (Mac
/// <c>UsageSourceCLIBridge</c>, schemaVersion 1) and the page's words, which
/// are the Mac's character for character.
/// </summary>
public static class UsageSources
{
    public const long SchemaVersion = 1;
    public const string RuntimeMissing = "自带 Node 无法启动，也未找到 Node.js 或 Bun";
    /// <summary>What a CLI from before the command prints on stderr.</summary>
    private const string UnknownCommand = "Unknown command: source";

    /// <summary>Its stderr is only searched for <see cref="UnknownCommand"/>, never shown: it may carry local paths.</summary>
    public static SourcesState Read(SourceDiscovery answer) => answer.Kind switch
    {
        "ok" => Parse(answer.Output ?? ""),
        "runtimeMissing" => new SourcesState.Failed(SourcesFailure.RuntimeMissing),
        "timedOut" => new SourcesState.Failed(SourcesFailure.TimedOut),
        "failed" when answer.Error?.Contains(UnknownCommand, StringComparison.Ordinal) == true =>
            new SourcesState.Failed(SourcesFailure.CliOutdated),
        _ => new SourcesState.Failed(SourcesFailure.CliFailed),
    };

    /// <summary>Unknown fields are ignored; a known one of another type is not guessed at.</summary>
    public static SourcesState Parse(string output)
    {
        var unrecognized = new SourcesState.Failed(SourcesFailure.UnrecognizedOutput);
        try
        {
            using var document = JsonDocument.Parse(output);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out var version)
                || version.ValueKind != JsonValueKind.Number || !version.TryGetInt64(out long received)) return unrecognized;
            if (received != SchemaVersion) return new SourcesState.Failed(SourcesFailure.UnsupportedSchema, received);
            if (!root.TryGetProperty("sources", out var list) || list.ValueKind != JsonValueKind.Array) return unrecognized;
            var sources = new List<UsageSource>();
            foreach (var item in list.EnumerateArray())
            {
                if (Source(item) is not { } source) return unrecognized;
                // The counts and the rows use the same first row of an id.
                if (sources.All(s => s.Id != source.Id)) sources.Add(source);
            }
            return new SourcesState.Loaded(sources);
        }
        catch (JsonException)
        {
            return unrecognized;
        }
    }

    private static UsageSource? Source(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object
            || !item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String
            || !item.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String
            || !item.TryGetProperty("detected", out var detected) || detected.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return null;
        var merged = Array.Empty<string>();
        if (item.TryGetProperty("mergedInto", out var into) && into.ValueKind != JsonValueKind.Null)
        {
            if (into.ValueKind != JsonValueKind.Array || into.EnumerateArray().Any(t => t.ValueKind != JsonValueKind.String)) return null;
            merged = into.EnumerateArray().Select(t => t.GetString()!).ToArray();
        }
        return new UsageSource(id.GetString()!, name.GetString()!, detected.GetBoolean(), merged);
    }

    // -- the page's words ---------------------------------------------------------------------

    public static string Text(SourcesState.Failed failure) => failure.Reason switch
    {
        SourcesFailure.RuntimeMissing => RuntimeMissing,
        SourcesFailure.CliOutdated => "CLI 版本较旧，点「重新检测」更新",
        SourcesFailure.UnsupportedSchema => $"本地来源协议版本不兼容（收到 {failure.Received}，需要 {SchemaVersion}）",
        SourcesFailure.TimedOut => "CLI 操作超时",
        SourcesFailure.UnrecognizedOutput => "CLI 返回数据无法识别",
        _ => "CLI 检测失败",
    };

    /// <summary>Amber for what a newer version settles, red for the rest.</summary>
    public static StatusKind Kind(SourcesState.Failed failure) =>
        failure.Reason is SourcesFailure.CliOutdated or SourcesFailure.UnsupportedSchema ? StatusKind.Warning : StatusKind.Error;

    /// <summary>「9 / 15 已检测到」, only next to a list.</summary>
    public static string? Count(SourcesState state) => state is SourcesState.Loaded(var sources)
        ? $"{sources.Count(s => s.Detected)} / {sources.Count} 已检测到" : null;

    /// <summary>「并入 Codex CLI / pi」 under a tool without a source of its own.</summary>
    public static string? MergedText(UsageSource source, IReadOnlyList<UsageSource> all) => source.MergedInto.Count == 0 ? null
        : "并入 " + string.Join(" / ", source.MergedInto.Select(id => all.FirstOrDefault(s => s.Id == id)?.Name ?? id));
}
