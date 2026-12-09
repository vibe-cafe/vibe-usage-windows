using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using VibeUsage.App.Shell;
using VibeUsage.App.State;
using VibeUsage.Backend;
using Xunit;

namespace VibeUsage.App.Tests;

/// <summary>
/// The header's 「2026 年终总结」 entry: it follows the server's switch on the usage replies the panel
/// takes anyway (no request of its own), only for a signed-in account, and opens
/// <c>&lt;configured server&gt;/usage/&lt;year&gt;</c> through the backend's <c>open_external</c>.
/// </summary>
public class YearReviewTests
{
    private sealed class Inline : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => callback(state);
    }

    private sealed class Run(FakeBackend backend) : IDisposable
    {
        public AppModel Model { get; set; } = null!;
        public FakeBackend Backend { get; } = backend;
        public List<PanelArea> Areas { get; } = [];
        /// <summary>Every command the model sent, in order, with its arguments.</summary>
        public List<(string Name, JsonElement Args)> Sent { get; } = [];
        /// <summary>The account <c>get_app_status</c> reports: the configured server, signed in or not.</summary>
        public string Server { get; set; } = "https://example.invalid";
        public bool Configured { get; set; } = true;

        public List<(string Name, JsonElement Args)> SentSince(int count)
        {
            lock (Sent) return Sent.GetRange(count, Sent.Count - count);
        }

        public int SentCount
        {
            get { lock (Sent) return Sent.Count; }
        }

        public void Dispose()
        {
            Model.Dispose();
            Backend.Dispose();
        }
    }

    private static async Task<Run> Start(string scene)
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var backend = DemoBackend.Create(new DemoScenario(scene), new Inline());
        var demo = backend.Respond!;
        var run = new Run(backend);
        backend.Respond = async (name, args) =>
        {
            lock (run.Sent) run.Sent.Add((name, args.Clone()));
            var answer = await demo(name, args);
            if (name != "get_app_status") return answer;
            var status = JsonNode.Parse(answer.GetRawText())!.AsObject();
            status["apiUrl"] = run.Server;
            status["configured"] = run.Configured;
            using var doc = JsonDocument.Parse(status.ToJsonString());
            return doc.RootElement.Clone();
        };
        run.Model = new AppModel(backend);
        await run.Model.StartAsync();
        run.Model.PanelChanged += run.Areas.Add;
        return run;
    }

    private static void WaitFor(Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++) Thread.Sleep(10);
    }

    private static void Publish(Run run, YearReview? review) =>
        run.Backend.Publish(new BackendEvent.UsageChanged(new UsageSnapshot(run.Model.SelectionQuery,
            new UsageData([], true, YearReview: review))));

    [Theory]
    [InlineData("https://example.invalid", "https://example.invalid/usage/2026")]
    [InlineData("https://example.invalid/", "https://example.invalid/usage/2026")]
    [InlineData("https://example.invalid/team", "https://example.invalid/team/usage/2026")]
    [InlineData("https://example.invalid/team/", "https://example.invalid/team/usage/2026")]
    [InlineData("http://127.0.0.1:3000/a/b", "http://127.0.0.1:3000/a/b/usage/2026")]
    public void ThePageIsBuiltFromTheConfiguredServer(string server, string page) =>
        Assert.Equal(page, AppModel.WebAddress(server, AppModel.YearReviewPath(2026)));

    [Fact]
    public async Task TheEntryShowsWhenTheServerSwitchesItOn()
    {
        // The start-up reading already carries it; opening the panel reads again and keeps it.
        using var run = await Start("win-year-review");
        run.Model.PanelOpening();
        WaitFor(() => run.Model.YearReviewYear != null);
        Assert.Equal(2026, run.Model.YearReviewYear);
    }

    [Fact]
    public async Task AnOlderServerShowsNoEntry()
    {
        using var run = await Start("01");
        run.Model.PanelOpening();
        WaitFor(() => run.Areas.Contains(PanelArea.UsageData));
        Assert.Contains(PanelArea.UsageData, run.Areas);
        Assert.Null(run.Model.YearReviewYear);
    }

    [Fact]
    public async Task EachReplyDecidesWhetherTheEntryShows()
    {
        using var run = await Start("01");
        Publish(run, new YearReview(2026, true));
        Assert.Equal(2026, run.Model.YearReviewYear);
        Assert.Equal([PanelArea.Header, PanelArea.UsageData], run.Areas);

        // The server turns it off: the next reply hides it.
        run.Areas.Clear();
        Publish(run, new YearReview(2026, false));
        Assert.Null(run.Model.YearReviewYear);
        Assert.Equal([PanelArea.Header, PanelArea.UsageData], run.Areas);

        Publish(run, new YearReview(2026, true));
        Assert.Equal(2026, run.Model.YearReviewYear);

        // A reply without the field (or one the backend could not read) hides it too.
        Publish(run, null);
        Assert.Null(run.Model.YearReviewYear);

        // The same answer again redraws only the figures.
        run.Areas.Clear();
        Publish(run, null);
        Assert.Equal([PanelArea.UsageData], run.Areas);
    }

    [Fact]
    public async Task SigningOutDropsTheEntry()
    {
        using var run = await Start("win-year-review");
        run.Model.PanelOpening();
        WaitFor(() => run.Model.YearReviewYear != null);
        run.Configured = false;
        await run.Model.ReloadStatusAsync();
        Assert.Null(run.Model.YearReviewYear);

        // Signed in again (another account): nothing until that account's own reply says so.
        run.Configured = true;
        await run.Model.ReloadStatusAsync();
        Assert.Null(run.Model.YearReviewYear);
        Publish(run, new YearReview(2026, true));
        Assert.Equal(2026, run.Model.YearReviewYear);
    }

    [Theory]
    [InlineData("https://example.invalid", "https://example.invalid/usage/2026")]
    [InlineData("https://example.invalid/team/", "https://example.invalid/team/usage/2026")]
    public async Task OpeningItHandsThePageToTheBackendAndReadsNothing(string server, string page)
    {
        using var run = await Start("win-year-review");
        run.Server = server;
        await run.Model.ReloadStatusAsync();
        run.Model.PanelOpening();
        WaitFor(() => run.Model.YearReviewYear != null);
        int before = run.SentCount;

        run.Model.OpenYearReview();
        WaitFor(() => run.SentCount > before);

        // open_external with the page, once; no read of any kind follows the click.
        var after = run.SentSince(before);
        var open = Assert.Single(after, c => c.Name == "open_external");
        Assert.Equal(page, open.Args.GetProperty("url").GetString());
        Assert.DoesNotContain(after, c => c.Name is "fetch_usage" or "select_period" or "panel_opened" or "change_filters");
    }

    [Fact]
    public async Task WithoutTheSwitchOpeningDoesNothing()
    {
        using var run = await Start("01");
        int before = run.SentCount;
        run.Model.OpenYearReview();
        Assert.Equal(before, run.SentCount);
    }
}
