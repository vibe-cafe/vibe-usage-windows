using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using VibeUsage.App.Settings;
using VibeUsage.App.State;
using VibeUsage.Backend;
using Xunit;

namespace VibeUsage.App.Tests;

/// <summary>What the CLI answered, read for 用量来源 (Mac <c>UsageSourceCLIBridgeTests</c>).</summary>
public class UsageSourcesTests
{
    private static SourcesFailure Reason(SourcesState state) => Assert.IsType<SourcesState.Failed>(state).Reason;

    [Fact]
    public void ReadsSourcesAndIgnoresUnknownFields()
    {
        var state = UsageSources.Parse("""
            {"schemaVersion":1,"futureEnvelopeField":true,"sources":[
              {"id":"codex","name":"Codex CLI","detected":true,"mergedInto":null,"futureSourceField":"ignored"},
              {"id":"mcode","name":"MiniMax Code","detected":true},
              {"id":"cindy","name":"Cindy","detected":false,"mergedInto":["codex","pi-coding-agent"]},
              {"id":"future-tool-38","name":"Future Tool 38","detected":false,"mergedInto":null},
              {"id":"codex","name":"Codex again","detected":false}]}
            """);
        var sources = Assert.IsType<SourcesState.Loaded>(state).Sources;
        Assert.Equal(["codex", "mcode", "cindy", "future-tool-38"], sources.Select(s => s.Id));
        Assert.Equal([true, true, false, false], sources.Select(s => s.Detected));
        Assert.Equal("Codex CLI", sources[0].Name);
        Assert.Equal("2 / 4 已检测到", UsageSources.Count(state));
        // Names where the list has them, the id otherwise.
        Assert.Equal("并入 Codex CLI / pi-coding-agent", UsageSources.MergedText(sources[2], sources));
        Assert.Null(UsageSources.MergedText(sources[0], sources));
    }

    [Theory]
    [InlineData("""{"schemaVersion":2,"sources":[]}""", SourcesFailure.UnsupportedSchema)]
    [InlineData("""{"schemaVersion":2,"sources":{"codex":true}}""", SourcesFailure.UnsupportedSchema)]
    [InlineData("""{"schemaVersion":1,"sources":{"codex":true}}""", SourcesFailure.UnrecognizedOutput)]
    [InlineData("""{"schemaVersion":1,"sources":[{"id":"codex","name":"Codex CLI"}]}""", SourcesFailure.UnrecognizedOutput)]
    [InlineData("""{"schemaVersion":1,"sources":[{"id":"cindy","name":"Cindy","detected":false,"mergedInto":"codex"}]}""", SourcesFailure.UnrecognizedOutput)]
    [InlineData("[]", SourcesFailure.UnrecognizedOutput)]
    [InlineData("not json", SourcesFailure.UnrecognizedOutput)]
    [InlineData("", SourcesFailure.UnrecognizedOutput)]
    public void RejectsAnotherSchemaAndMalformedOutput(string output, SourcesFailure reason) =>
        Assert.Equal(reason, Reason(UsageSources.Parse(output)));

    [Fact]
    public void FailuresAreNamedWithoutShowingStderr()
    {
        (string, StatusKind, string?) Shown(SourceDiscovery answer)
        {
            var state = UsageSources.Read(answer);
            var failure = Assert.IsType<SourcesState.Failed>(state);
            return (UsageSources.Text(failure), UsageSources.Kind(failure), UsageSources.Count(state));
        }
        Assert.Equal(("CLI 版本较旧，点「重新检测」更新", StatusKind.Warning, null),
            Shown(new("failed", Error: "Unknown command: source\nRun `vibe-usage help` to see available commands.")));
        Assert.Equal(("CLI 检测失败", StatusKind.Error, null), Shown(new("failed", Error: @"Error reading C:\Users\private-user\.secret-path")));
        Assert.Equal(("CLI 操作超时", StatusKind.Error, null), Shown(new("timedOut")));
        Assert.Equal(("自带 Node 无法启动，也未找到 Node.js 或 Bun", StatusKind.Error, null), Shown(new("runtimeMissing")));
        Assert.Equal(("本地来源协议版本不兼容（收到 2，需要 1）", StatusKind.Warning, null), Shown(new("ok", """{"schemaVersion":2}""")));
        Assert.Equal(("CLI 返回数据无法识别", StatusKind.Error, null), Shown(new("ok", "")));
        Assert.Null(UsageSources.Count(new SourcesState.Loading()));
    }
}

/// <summary>「反馈问题」 on 用量来源 (Mac <c>UsageSourceFeedbackTests</c>). Synthetic data only: no real sync record, browser, CLI or network.</summary>
public class UsageSourceFeedbackTests
{
    internal static readonly UsageSource[] Sources =
    [
        new("claude-code", "Claude Code", true, []),
        new("codex", "Codex CLI", true, []),
        new("cursor", "Cursor", true, []),
        new("grok", "Grok", true, []),
        new("kiro", "Kiro", true, []),
        new("cindy", "Cindy", true, ["codex", "pi-coding-agent"]),
        new("hermes", "Hermes", false, []),
        new("alma", "Alma", false, []),
    ];

    /// <summary>One finished sync in the CLI's own format.</summary>
    private const string Sync = """
        {"id":"ab12","startedAt":"2026-12-22T02:00:00.000Z","endedAt":"2026-12-22T02:00:18.000Z","surface":"windows-app",
         "cliVersion":"0.15.21","runtime":{"name":"node","version":"22.23.1"},"result":"partial","durationMs":18000,
         "uploaded":{"buckets":12,"sessions":3},"failure":{"code":"window_guard_held"},"parsed":true,"pending":[],
         "tools":{
           "claude-code":{"buckets":80,"sessions":9},
           "codex":{"buckets":40,"sessions":2,"windowGuard":{"accepted":3,"held":2,"rejected":0,"reasons":{"ledger_pending":2}}},
           "cursor":{"buckets":5,"sessions":0,"skipped":true},
           "kiro":{"buckets":0,"sessions":0,"skipped":true,"warnings":{"usage_missing":3,"read_failed":1}},
           "hermes":{"buckets":0,"sessions":0,"error":"parser_error"}
         }}
        """;

    private static readonly SystemFacts Windows = new("x86_64", 11, "25H2", 26200);
    private static readonly SyncRecord Synced = new(1, "scheduled", "success", 18000);

    private static string Record(string entries) => $$"""{"schemaVersion":1,"entries":[{{entries}}]}""";
    private static CliSyncHistory History(string entries) => CliSyncHistory.Parse(Record(entries))!;

    private static UsageFeedbackFacts Facts(string? entries = Sync) => new(Windows, new("found", "bundledNode", "22.23.1"), "321",
        "0.15.21", entries == null ? null : Record(entries));

    private static readonly UsageFeedbackFacts NoFacts = new(Windows, new("unread"));

    private static UsageSourceFeedback.Input Input(SourcesState? sources = null, SyncRecord[]? syncs = null, UsageFeedbackFacts? facts = null) =>
        new("0.8.3", sources ?? new SourcesState.Loaded(Sources), syncs ?? [Synced], facts ?? Facts());

    /// <summary>The form as the browser decodes it.</summary>
    internal static (string Title, string Body) Form(string url)
    {
        var fields = new Uri(url).Query.TrimStart('?').Split('&').Select(f => f.Split('=')).ToArray();
        Assert.Equal(["title", "body"], fields.Select(f => f[0]));
        return (Uri.UnescapeDataString(fields[0][1]), Uri.UnescapeDataString(fields[1][1]));
    }

    private static string[] Lines(UsageSourceFeedback.Input input)
    {
        var body = Form(UsageSourceFeedback.Url(input)).Body;
        Assert.StartsWith(UsageSourceFeedback.Template, body);
        return body.Split('\n');
    }

    [Fact]
    public void FillsInTheFormAndTheDiagnosticLines()
    {
        var url = UsageSourceFeedback.Url(Input());
        Assert.StartsWith("https://github.com/vibe-cafe/vibe-usage/issues/new?title=", url);
        Assert.InRange(url.Length, 1, 1500);
        var form = Form(url);
        Assert.Equal("用量不对：", form.Title);
        Assert.Equal("""
            ### 哪个工具不对


            ### 看到的是什么


            ### 应该是多少


            ### 诊断信息
            ```
            App：0.8.3 (321)
            系统：Windows 11 25H2 (build 26200) x86_64
            运行环境：App 自带 Node 22.23.1
            CLI：0.15.21
            最近同步：成功
            CLI 同步记录：partial window_guard_held
            来源：检测到 6 个，未检测到 2 个
            codex：window_held×2
            kiro：incomplete read_failed×1 usage_missing×3
            hermes（未检测到）：error:parser_error
            no_data：grok
            ok：claude-code cursor
            merged：cindy
            ```

            """.ReplaceLineEndings("\n"), form.Body);
    }

    [Fact]
    public void SaysWhatCouldNotBeRead()
    {
        var nothing = Lines(new(null, new SourcesState.Loading(), null, null));
        Assert.All(new[]
        {
            "App：没取到", "系统：没取到", "运行环境：没取到", "CLI：没取到", "最近同步：没取到", "CLI 同步记录：没取到",
            "来源：没取到（检测还没完成）", "来源状态：没取到",
        }, line => Assert.Contains(line, nothing));
        Assert.Contains("最近同步：暂无记录", Lines(Input(syncs: [])));

        Assert.Contains("来源：检测失败（CLI 操作超时）", Lines(Input(new SourcesState.Failed(SourcesFailure.TimedOut), facts: NoFacts)));
        // Without the list, the sync record still names the sources.
        var failed = Lines(Input(new SourcesState.Failed(SourcesFailure.CliFailed)));
        Assert.Contains("来源：检测失败（CLI 检测失败），清单来自同步记录", failed);
        Assert.Contains("hermes：error:parser_error", failed);
        Assert.Contains("ok：claude-code cursor", failed);
        // Without the sync record, the list still names the detected ones.
        var unsynced = Lines(Input(facts: NoFacts));
        Assert.Contains("检测到：claude-code codex cursor grok kiro cindy", unsynced);
        Assert.Contains("来源状态：没取到", unsynced);

        var empty = Lines(Input(new SourcesState.Loaded([]), facts: new(new("aarch64"), new("unavailable"), CliSyncHistory: Record(""))));
        Assert.Contains("来源：检测到 0 个，未检测到 0 个", empty);
        Assert.Contains("运行环境：" + UsageSources.RuntimeMissing, empty);
        Assert.Contains("CLI 同步记录：暂无记录", empty);
        Assert.Contains("系统：Windows aarch64", empty);
        Assert.Contains("App：0.8.3", empty);
        Assert.Contains("来源：没取到（检测还没完成）", Lines(Input(new SourcesState.Loading(), facts: Facts(""))));
    }

    /// <summary>The CLI marks Cursor skipped on a computer that never had it, and an older sync may name a source that has been fine and idle since.</summary>
    [Fact]
    public void TheSyncRecordStandsInForAMissingList()
    {
        foreach (SourcesState state in new SourcesState[] { new SourcesState.Loading(), new SourcesState.Failed(SourcesFailure.TimedOut) })
        {
            var input = Input(state, facts: Facts("""
                {"parsed":true,"tools":{"grok":{"buckets":2}}},
                {"parsed":true,"tools":{"codex":{"buckets":3},"cursor":{"buckets":0,"sessions":0,"skipped":true},
                                        "kiro":{"warnings":{"read_failed":1}}}}
                """));
            Assert.Equal(["kiro：read_failed×1", "ok：codex"], UsageSourceFeedback.SourceLines(input));
            Assert.EndsWith("），清单来自同步记录", UsageSourceFeedback.EnvironmentLines(input)[^1]);
        }
    }

    [Fact]
    public void ASourceWithDataIsListedEvenWhenNotDetected()
    {
        var input = Input(new SourcesState.Loaded(
        [
            new("codex", "Codex CLI", true, []), new("hermes", "Hermes", false, []),
            new("cursor", "Cursor", false, []), new("alma", "Alma", false, []),
        ]), facts: Facts("""{"parsed":true,"tools":{"codex":{"buckets":3},"hermes":{"sessions":1},"cursor":{"skipped":true}}}"""));
        Assert.Equal(["ok：codex hermes（未检测到）"], UsageSourceFeedback.SourceLines(input));
        Assert.Equal("来源：检测到 1 个，未检测到 3 个", UsageSourceFeedback.EnvironmentLines(input)[^1]);
    }

    [Theory]
    [InlineData("0.15.21", "0.15.20", "0.15.21（最近同步用 0.15.20）")]
    [InlineData("0.15.21", "0.15.21", "0.15.21")]
    [InlineData("0.15.21", null, "0.15.21")]
    [InlineData(null, "0.15.20", "0.15.20")]
    [InlineData(null, null, "没取到")]
    public void NamesTheVersionThatLastSyncedWhenItDiffers(string? cached, string? synced, string line)
    {
        var last = synced == null ? "{}" : $$"""{"cliVersion":"{{synced}}"}""";
        var input = Input(facts: Facts("""{"cliVersion":"0.15.1"},""" + last) with { CachedCliVersion = cached });
        Assert.Contains("CLI：" + line, UsageSourceFeedback.EnvironmentLines(input));
    }

    [Theory]
    [InlineData("timedOut", null, null, "超时，120s 时被 App 结束")]
    [InlineData("cliStartupFailed", "launcher", "network", "CLI 启动阶段失败（启动脚本连不上 npm 源）")]
    [InlineData("failed", "keyRejected", null, "失败（Key 被服务器拒绝）")]
    [InlineData("failed", "serverStatus", null, "失败（服务器错误 502）")]
    [InlineData("failed", "cliExit", null, "失败（退出码 1）")]
    [InlineData("failed", "somethingNew", null, "失败（原因未知）")]
    [InlineData("failed", null, null, "失败（原因未知）")]
    public void NamesTheAppsLastSync(string outcome, string? code, string? stage, string text)
    {
        var record = new SyncRecord(1, "manual", outcome, 1, code == null ? null : new(code, stage, 502, 1));
        Assert.Contains("最近同步：" + text, UsageSourceFeedback.EnvironmentLines(Input(syncs: [record, Synced])));
        Assert.Contains($"最近同步：{text} · 用了本机缓存的 CLI（新版下载或校验失败）",
            UsageSourceFeedback.EnvironmentLines(Input(syncs: [record with { CliFallback = "download" }])));
    }

    // -- privacy --------------------------------------------------------------------------------

    /// <summary>Every free-text place the inputs have, filled with what must not reach a public page.</summary>
    [Theory]
    [InlineData(@"C:\Users\张三\Coding\秘密项目")]
    [InlineData("C--Users-张三-Coding-秘密项目")]
    [InlineData("ZHANGSAN-DESKTOP")]
    [InlineData("zhangsan@example.com")]
    [InlineData("vbu_live_9f8e7d6c5b4a39281706f5e4d3c2b1a0")]
    [InlineData("sk-ant-api03-AbCdEfGhIjKlMnOpQrStUvWxYz0123456789")]
    [InlineData("http://zhangsan:hunter2@proxy.corp.example:8080")]
    [InlineData("HTTPS_PROXY")]
    [InlineData(@"Error: ENOENT, open 'C:\Users\张三\x'")]
    public void HostileValuesNeverReachTheAddress(string value)
    {
        var file = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["note"] = value,
            ["entries"] = new JsonArray(new JsonObject
            {
                ["id"] = value, ["startedAt"] = value, ["endedAt"] = value, ["surface"] = value, ["cliVersion"] = value,
                ["runtime"] = new JsonObject { ["name"] = value, ["version"] = value },
                ["result"] = "failed",
                ["hostname"] = value,
                ["failure"] = new JsonObject { ["code"] = value, ["status"] = value, ["message"] = value },
                ["parsed"] = true,
                ["pending"] = new JsonArray(value),
                ["tools"] = new JsonObject
                {
                    [value] = new JsonObject { ["buckets"] = 1, ["error"] = value },
                    ["codex"] = new JsonObject
                    {
                        ["buckets"] = 1, ["error"] = value, ["warnings"] = new JsonObject { [value] = 2 }, ["path"] = value,
                        ["indexing"] = new JsonObject { ["phase"] = value },
                        ["windowGuard"] = new JsonObject { ["held"] = 1, ["reasons"] = new JsonObject { [value] = 1 } },
                    },
                },
            }),
        };
        var facts = new UsageFeedbackFacts(Windows, new("found", "bundledNode", value), value, value, file.ToJsonString());
        foreach (var sources in new[]
        {
            new SourcesState.Loaded([new(value, value, true, [value]), new("codex", value, true, [])]),
            UsageSources.Read(new("failed", Error: value)),
        })
        {
            var url = UsageSourceFeedback.Url(new(value, sources, [], facts));
            var form = Form(url);
            foreach (var text in new[] { form.Title, form.Body, url })
            {
                foreach (var needle in new[]
                {
                    value, "张三", "秘密", "DESKTOP", "zhangsan", "example", "vbu_", "sk-", "hunter2", "HTTPS_PROXY", "ENOENT",
                    @"\Users", "-Users-",
                }) Assert.DoesNotContain(needle, text, StringComparison.OrdinalIgnoreCase);
            }
            Assert.Contains("codex：error:unknown_code indexing unknown_code×2 window_held×1", form.Body);
            Assert.Contains("CLI 同步记录：failed unknown_code", form.Body);
        }
    }

    /// <summary>The last filter still runs over the finished text.</summary>
    [Theory]
    [InlineData(@"C:\Users\张三\秘密 项目")]
    [InlineData(@"\\server\张三")]
    [InlineData("C--Users-张三-Coding")]
    [InlineData("vbu_live_123")]
    [InlineData("sk-ant-api03-abc")]
    [InlineData("Bearer abc.def")]
    [InlineData("socks5://张三:pw@127.0.0.1:1080")]
    [InlineData("zhangsan@example.com")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef")]
    public void TheFinishedTextIsRedacted(string value)
    {
        var body = UsageSourceFeedback.Body(Input(facts: Facts() with { System = new(value) }));
        Assert.Contains("系统：Windows ***\n", body);
        Assert.DoesNotContain(value, body);
        // Nothing the form is made of looks like a secret.
        Assert.DoesNotContain("***", UsageSourceFeedback.Body(Input()));
    }

    // -- the address ----------------------------------------------------------------------------

    [Fact]
    public void EncodesEverythingAFormValueCannotCarry()
    {
        const string text = "中文 &a=1 #2 +3 100%\n第二行?/";
        Assert.Equal("%E4%B8%AD%E6%96%87%20%26a%3D1%20%232%20%2B3%20100%25%0A%E7%AC%AC%E4%BA%8C%E8%A1%8C%3F%2F", UsageSourceFeedback.Encode(text));
        var query = UsageSourceFeedback.Url(Input()).Split('?', 2)[1];
        Assert.Matches(@"\Atitle=[A-Za-z0-9\-._~%]+&body=[A-Za-z0-9\-._~%]+\z", query);
    }

    /// <summary>400 detected sources, each with every warning the CLI knows, then all healthy: the user's part and the fixed lines stay, sources give way.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LongListsGiveWayFromTheEnd(bool broken)
    {
        var ids = Enumerable.Range(0, 400).Select(i => $"source-{i:000}-with-quite-a-long-name").ToArray();
        var tools = new JsonObject();
        foreach (var id in ids)
        {
            var warnings = new JsonObject();
            if (broken) foreach (var code in CliSyncHistory.WarningCodes) warnings[code] = 20;
            tools[id] = new JsonObject { ["buckets"] = 1, ["warnings"] = warnings };
        }
        var sync = new JsonObject
        {
            ["endedAt"] = "x", ["result"] = "failed", ["failure"] = new JsonObject { ["code"] = "server_error", ["status"] = 502 },
            ["parsed"] = true, ["tools"] = tools,
        };
        var input = Input(new SourcesState.Loaded(ids.Select(id => new UsageSource(id, id, true, [])).ToArray()), facts: Facts(sync.ToJsonString()));

        var url = UsageSourceFeedback.Url(input);
        Assert.InRange(url.Length, 1, UsageSourceFeedback.MaxUrlLength);
        var body = Form(url).Body;
        Assert.StartsWith(UsageSourceFeedback.Template + "### 诊断信息\n```\nApp：0.8.3 (321)\n", body);
        Assert.Contains("CLI 同步记录：failed server_error 502\n来源：检测到 400 个，未检测到 0 个\n", body);
        Assert.EndsWith("\n其余来源太长，已省略\n```\n", body);

        // As many lines as fit, in order.
        var kept = body.Split('\n').Where(line => line.StartsWith("source-", StringComparison.Ordinal)).ToArray();
        Assert.Equal(UsageSourceFeedback.SourceLines(input).Take(kept.Length), kept);
        var next = UsageSourceFeedback.Encode(UsageSourceFeedback.Body(input, kept.Length + 1));
        Assert.True(url.Length - UsageSourceFeedback.Encode(body).Length + next.Length > UsageSourceFeedback.MaxUrlLength);
    }

    /// <summary>The part that never gives way, at its longest.</summary>
    [Theory]
    [InlineData("runtimeUnavailable")]
    [InlineData("launcher")]
    [InlineData("cliExit")]
    [InlineData("serverStatus")]
    public void TheFixedLinesAlwaysFit(string reason)
    {
        // The longest version kept as it is: Redact masks an opaque string of 40.
        const string version = "1234567890123456789-1234567890123456789", synced = "9876543210987654321-9876543210987654321";
        var record = new SyncRecord(1, "manual", "cliStartupFailed", 1, new(reason, "network", null, -1073741510), "download");
        var warnings = new JsonObject();
        foreach (var code in CliSyncHistory.WarningCodes) warnings[code] = 20;
        var tools = new JsonObject { ["codex"] = new JsonObject { ["warnings"] = warnings } };
        var facts = new UsageFeedbackFacts(new("x86_64", 11, "25H2", 26200), new("unavailable"), version, version,
            Record($$$"""{"cliVersion":"{{{synced}}}","endedAt":"x","result":"partial","failure":{"code":"settings_unavailable"},"tools":{{{tools.ToJsonString()}}}}"""));
        var input = new UsageSourceFeedback.Input(version, new SourcesState.Failed(SourcesFailure.UnsupportedSchema, long.MaxValue), [record], facts);
        var url = UsageSourceFeedback.Url(input);
        Assert.InRange(url.Length, 1, UsageSourceFeedback.MaxUrlLength);
        Assert.Equal(UsageSourceFeedback.Body(input, 0), Form(url).Body);
        Assert.DoesNotContain("***", Form(url).Body);
    }

    // -- the CLI's sync record ------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"entries":[]}""")]
    [InlineData("""{"schemaVersion":2,"entries":[]}""")]
    [InlineData("""{"schemaVersion":1}""")]
    [InlineData("""{"schemaVersion":1,"entries":{}}""")]
    [InlineData("""{"schemaVersion":1,"entries":[{"cliVersion":"\uD800"}]}""")]
    public void ReadsOnlyTheKnownSchema(string? text) => Assert.Null(CliSyncHistory.Parse(text));

    [Fact]
    public void ReadsTheNewestTenSyncs()
    {
        var entries = Enumerable.Range(1, 12).Select(i => $$"""{"cliVersion":"0.15.{{i}}"}""");
        Assert.Equal(Enumerable.Range(3, 10).Reverse().Select(i => $"0.15.{i}"), History(string.Join(",", entries)).Entries.Select(e => e.CliVersion));
        var kept = Assert.Single(History("7," + Sync).Entries);
        Assert.Equal(("0.15.21", "window_guard_held"), (kept.CliVersion, kept.Failure));
    }

    /// <summary><c>doctor</c>'s rule: the newest sync whose parsers finished for the source.</summary>
    [Fact]
    public void ASourceIsJudgedByItsNewestFinishedSync()
    {
        var history = History("""
            {"result":"success","endedAt":"x","parsed":true,"pending":[],"tools":{
              "codex":{"error":"parser_error"},"cursor":{"warnings":{"auth_rejected":1}},"kiro":{"buckets":2}}},
            {"result":null,"endedAt":null,"parsed":true,"pending":["cursor"],"tools":{"grok":{"serverDropped":4}}},
            {"result":null,"endedAt":null,"parsed":false,"pending":[],"tools":{}}
            """);
        Assert.Equal([null, null, "success"], history.Entries.Select(e => e.Result));
        // Recovered: absent from a later finished pass.
        Assert.Empty(history.LastSync("codex")!.Problems("codex"));
        Assert.False(history.LastSync("kiro")!.HasData);
        // Still running in the later one, so the earlier one counts.
        Assert.Equal(["auth_rejected×1"], history.LastSync("cursor")!.Problems("cursor"));
        Assert.Equal(["server_dropped×4"], history.LastSync("grok")!.Problems("grok"));
        Assert.Null(History("""{"parsed":false,"tools":{}}""").LastSync("codex"));
        Assert.Equal("unfinished", UsageSourceFeedback.EnvironmentLines(Input(facts: Facts("{}")))[5].Split('：')[1]);
    }
}

/// <summary>用量来源 on the settings window's model: when the CLI starts, which answer counts and what 「反馈问题」 opens.</summary>
public class UsageSourcesModelTests
{
    private const string Discover = "discover_usage_sources", Cancel = "cancel_usage_sources", Facts = "get_usage_feedback_facts";
    private static readonly SettingsDestination.OnPage SourcesPage = new(SettingsPage.Sources);

    private static (SettingsModel Settings, FakeBackend Fake, ConcurrentQueue<string> Sent) Start(string scene = "sources")
    {
        var (app, settings, sent) = SettingsModelTests.Start(scene);
        return (settings, (FakeBackend)app.Backend, sent);
    }

    private static JsonElement Json(JsonNode? node)
    {
        using var document = JsonDocument.Parse(node?.ToJsonString() ?? "null");
        return document.RootElement.Clone();
    }

    private static JsonElement List(params string[] ids) => Json(new JsonObject
    {
        ["kind"] = "ok",
        ["output"] = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["sources"] = new JsonArray(ids.Select(id => (JsonNode)new JsonObject { ["id"] = id, ["name"] = id, ["detected"] = true }).ToArray()),
        }.ToJsonString(),
    });

    /// <summary>The next detections wait for the test; every address handed to the browser is kept.</summary>
    private static (List<TaskCompletionSource<JsonElement>> Runs, ConcurrentQueue<string> Opened) Hold(FakeBackend fake)
    {
        var runs = new List<TaskCompletionSource<JsonElement>>();
        var opened = new ConcurrentQueue<string>();
        var respond = fake.Respond!;
        fake.Respond = (name, args) =>
        {
            var answer = respond(name, args);
            if (name == "open_external") opened.Enqueue(args.GetProperty("url").GetString()!);
            if (name != Discover) return answer;
            runs.Add(new());
            return runs[^1].Task;
        };
        return (runs, opened);
    }

    private static string[] Ids(SettingsModel settings) => settings.Sources is SourcesState.Loaded(var sources) ? sources.Select(s => s.Id).ToArray() : [];
    private static int Runs(ConcurrentQueue<string> sent) => sent.Count(name => name == Discover);

    [Fact]
    public void DetectsOnceOnTheFirstVisitOnly()
    {
        var (settings, _, sent) = Start();
        settings.Shown(SettingsDestination.Default);
        settings.ShowPage(SettingsPage.About);
        Assert.IsType<SourcesState.Idle>(settings.Sources);
        Assert.Equal(0, Runs(sent));

        settings.ShowPage(SettingsPage.Sources);
        SettingsModelTests.WaitFor(() => settings.Sources is SourcesState.Loaded);
        Assert.Equal("9 / 15 已检测到", UsageSources.Count(settings.Sources));
        Assert.False(settings.DetectingSources);
        settings.ShowPage(SettingsPage.About);
        settings.ShowPage(SettingsPage.Sources);
        settings.Shown(SettingsDestination.Default);
        Assert.Equal(1, Runs(sent));
        // The window does nothing else for the page, above all no sync and no quota read.
        Assert.All(sent.Where(name => name != Discover), name => Assert.Contains(name, SettingsModelTests.Local));

        settings.Hidden();
        Assert.IsType<SourcesState.Idle>(settings.Sources);
        Assert.DoesNotContain(Cancel, sent);
        settings.Shown(SourcesPage);
        Assert.Equal(2, Runs(sent));
    }

    [Fact]
    public void RedetectingKeepsTheListAndAsksOnce()
    {
        var (settings, fake, sent) = Start();
        var (runs, _) = Hold(fake);
        settings.Shown(SourcesPage);
        Assert.IsType<SourcesState.Loading>(settings.Sources);
        settings.RedetectSources();
        Assert.Equal(1, Runs(sent));
        runs[0].SetResult(List("kilo"));
        SettingsModelTests.WaitFor(() => !settings.DetectingSources);
        Assert.Equal(["kilo"], Ids(settings));

        settings.RedetectSources();
        settings.RedetectSources();
        Assert.Equal(2, Runs(sent));
        Assert.True(settings.DetectingSources);
        Assert.Equal(["kilo"], Ids(settings));
        runs[1].SetResult(List("kilo", "mcode"));
        SettingsModelTests.WaitFor(() => !settings.DetectingSources);
        Assert.Equal(["kilo", "mcode"], Ids(settings));
    }

    [Fact]
    public void AnOldCliOrAFailedCallShowsItsText()
    {
        var (settings, fake, _) = Start("sources-outdated");
        settings.Shown(SourcesPage);
        SettingsModelTests.WaitFor(() => settings.Sources is SourcesState.Failed);
        Assert.Equal(SourcesFailure.CliOutdated, ((SourcesState.Failed)settings.Sources).Reason);

        var (runs, _) = Hold(fake);
        settings.RedetectSources();
        // Nothing to keep on screen: 「正在检测…」.
        Assert.IsType<SourcesState.Loading>(settings.Sources);
        runs[0].SetException(new BackendException(new("backend", @"C:\Users\private-user\.secret")));
        SettingsModelTests.WaitFor(() => !settings.DetectingSources);
        Assert.Equal("CLI 检测失败", UsageSources.Text((SourcesState.Failed)settings.Sources));
    }

    /// <summary>Neither the directory change nor its sync waits for the detection.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void ADirectoryChangeDetectsAgainOnlyAfterAVisit(bool add, bool visited)
    {
        var (settings, fake, sent) = Start("directories");
        settings.Shown(new SettingsDestination.OnPage(SettingsPage.Directories));
        SettingsModelTests.WaitFor(() => settings.Roots != null);
        if (visited)
        {
            settings.ShowPage(SettingsPage.Sources);
            SettingsModelTests.WaitFor(() => settings.Sources is SourcesState.Loaded);
        }
        var (runs, _) = Hold(fake);
        settings.EditRoot(RootSource.Codex, settings.RootsOf(RootSource.Codex)[0], add);
        SettingsModelTests.WaitFor(() => sent.Contains("trigger_sync") && !settings.RootsBusy);
        Assert.Equal(visited ? 1 : 0, runs.Count);
        Assert.Equal(visited, settings.DetectingSources);
        if (visited) runs[0].SetResult(List("codex"));
        SettingsModelTests.WaitFor(() => !settings.DetectingSources);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RelinkAndResetDetectAgainOnlyAfterAVisit(bool visited)
    {
        var (settings, fake, sent) = Start("sync");
        if (visited) settings.Shown(SourcesPage);
        settings.Shown(new SettingsDestination.OnPage(SettingsPage.Sync));
        int before = visited ? 1 : 0;
        Assert.Equal(before, Runs(sent));
        settings.StartRelink();
        SettingsModelTests.WaitFor(() => settings.RelinkCode != null);
        Assert.Equal(before, Runs(sent));
        fake.Publish(new BackendEvent.DeviceLink(new DeviceLinkState("success")));
        SettingsModelTests.WaitFor(() => !settings.Relinking && Runs(sent) == 2 * before);
        settings.ResetConfig();
        SettingsModelTests.WaitFor(() => !settings.App.IsConfigured && Runs(sent) == 3 * before);
    }

    /// <summary>A directory changed during a detection: the later run's answer counts whenever the first one comes.</summary>
    [Fact]
    public void AStaleAnswerIsDropped()
    {
        var (settings, fake, _) = Start("directories");
        var (runs, _) = Hold(fake);
        settings.Shown(SourcesPage);
        settings.ShowPage(SettingsPage.Directories);
        SettingsModelTests.WaitFor(() => settings.Roots != null);
        settings.EditRoot(RootSource.Codex, @"C:\fixture\codex", add: true);
        SettingsModelTests.WaitFor(() => runs.Count == 2);
        runs[0].SetResult(Json(new JsonObject { ["kind"] = "cancelled" }));
        Thread.Sleep(50);
        Assert.IsType<SourcesState.Loading>(settings.Sources);
        Assert.True(settings.DetectingSources);
        runs[1].SetResult(List("codex"));
        SettingsModelTests.WaitFor(() => !settings.DetectingSources);
        Assert.Equal(["codex"], Ids(settings));
    }

    [Fact]
    public void ClosingTheWindowEndsTheDetection()
    {
        var (settings, fake, sent) = Start();
        var (runs, _) = Hold(fake);
        settings.Shown(SourcesPage);
        settings.Hidden();
        Assert.Single(sent, name => name == Cancel);
        Assert.IsType<SourcesState.Idle>(settings.Sources);
        Assert.False(settings.DetectingSources);
        runs[0].SetResult(List("codex"));
        Thread.Sleep(50);
        Assert.IsType<SourcesState.Idle>(settings.Sources);
        // The next opening starts over.
        settings.Shown(SourcesPage);
        Assert.Equal(2, runs.Count);
    }

    [Fact]
    public void FeedbackOpensOncePerClickAndWaitsForTheFirstDetection()
    {
        var (settings, fake, sent) = Start();
        var (runs, opened) = Hold(fake);
        settings.Shown(SourcesPage);
        settings.FeedbackLimit = TimeSpan.FromSeconds(30);
        settings.OpenSourceFeedback();
        Assert.True(settings.PreparingFeedback);
        // A second click while collecting does nothing.
        settings.OpenSourceFeedback();
        Thread.Sleep(50);
        Assert.Empty(opened);
        runs[0].SetResult(List("codex", "grok"));
        SettingsModelTests.WaitFor(() => !settings.PreparingFeedback);
        var body = UsageSourceFeedbackTests.Form(Assert.Single(opened)).Body;
        Assert.Contains("来源：检测到 2 个，未检测到 0 个", body);
        Assert.Contains("App：0.8.0 (321)", body);
        // The click started no detection of its own, and nothing that asks the network.
        settings.OpenSourceFeedback();
        SettingsModelTests.WaitFor(() => opened.Count == 2);
        Assert.Equal(1, Runs(sent));
        Assert.DoesNotContain("collect_diagnostics", sent);
        Assert.DoesNotContain("trigger_sync", sent);
    }

    [Fact]
    public void FeedbackOpensAtTheLimitWithWhatThereIs()
    {
        var (settings, fake, _) = Start("sources-feedback");
        var (runs, opened) = Hold(fake);
        settings.Shown(SourcesPage);
        settings.FeedbackLimit = TimeSpan.FromMilliseconds(100);
        settings.OpenSourceFeedback();
        SettingsModelTests.WaitFor(() => !settings.PreparingFeedback);
        var body = UsageSourceFeedbackTests.Form(Assert.Single(opened)).Body;
        Assert.Contains("来源：没取到（检测还没完成）", body);
        Assert.Contains("系统：没取到", body);
        // The record in memory was read all the same.
        Assert.DoesNotContain("最近同步：没取到", body);
        // The detection itself goes on.
        runs[0].SetResult(List("codex"));
        SettingsModelTests.WaitFor(() => settings.Sources is SourcesState.Loaded);
    }

    [Fact]
    public void FeedbackWorksWithoutAList()
    {
        var (settings, fake, sent) = Start("sources-outdated");
        settings.Shown(SourcesPage);
        SettingsModelTests.WaitFor(() => settings.Sources is SourcesState.Failed);
        var (_, opened) = Hold(fake);
        settings.OpenSourceFeedback();
        SettingsModelTests.WaitFor(() => opened.Count == 1);
        Assert.Contains("来源：检测失败（CLI 版本较旧，点「重新检测」更新）", UsageSourceFeedbackTests.Form(opened.Single()).Body);
        Assert.Contains(Facts, sent);
        Assert.Equal(1, Runs(sent));
    }

    [Fact]
    public void ClosingTheWindowWhileCollectingOpensNothing()
    {
        var (settings, fake, _) = Start();
        var (runs, opened) = Hold(fake);
        settings.Shown(SourcesPage);
        settings.FeedbackLimit = TimeSpan.FromSeconds(30);
        settings.OpenSourceFeedback();
        settings.Hidden();
        Assert.False(settings.PreparingFeedback);
        runs[0].SetResult(List("codex"));
        Thread.Sleep(150);
        Assert.Empty(opened);
    }
}
