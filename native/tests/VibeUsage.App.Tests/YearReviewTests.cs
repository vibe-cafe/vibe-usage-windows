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
        /// <summary>How <c>get_app_status</c> answers: normally, with an error, never, or 400 ms late (with the account as it was when asked).</summary>
        public string Status { get; set; } = "ok";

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
            if (name == "get_app_status" && run.Status == "fails") throw new BackendException(new("backend", "fixture"));
            if (name == "get_app_status" && run.Status == "hangs") return await new TaskCompletionSource<JsonElement>().Task;
            // The account as it is when asked, whenever the answer arrives.
            string server = run.Server;
            bool configured = run.Configured, late = run.Status == "late";
            var answer = await demo(name, args);
            if (name != "get_app_status") return answer;
            if (late) await Task.Delay(400);
            var status = JsonNode.Parse(answer.GetRawText())!.AsObject();
            status["apiUrl"] = server;
            status["configured"] = configured;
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

        await run.Model.OpenYearReviewAsync();
        WaitFor(() => run.SentSince(before).Exists(c => c.Name == "open_external"));

        // The account checked again (local get_app_status), then open_external with the page, once; no read
        // of any kind follows the click.
        var after = run.SentSince(before);
        Assert.Equal(["get_app_status", "open_external"], after.ConvertAll(c => c.Name));
        Assert.Equal(page, after[1].Args.GetProperty("url").GetString());
    }

    [Fact]
    public async Task WithoutTheSwitchOpeningDoesNothing()
    {
        using var run = await Start("01");
        int before = run.SentCount;
        await run.Model.OpenYearReviewAsync();
        Assert.Null(await run.Model.RecheckYearReviewAsync());
        // Nothing at all: not even the local account check.
        Assert.Equal(before, run.SentCount);
    }

    /// <summary>
    /// The tray menu comes without opening the panel: the CLI changed the shared config since the reply that
    /// switched the entry on (another server, signed out). Before the menu is built and at the click the
    /// account is read again (locally): the entry is gone and nothing opens the old server's page.
    /// </summary>
    [Theory]
    [InlineData("server")]
    [InlineData("signed-out")]
    public async Task AChangedAccountDropsTheEntryBeforeTheTrayMenu(string change)
    {
        using var run = await Start("win-year-review");
        run.Model.PanelOpening();
        WaitFor(() => run.Model.YearReviewYear != null);
        Assert.Equal(2026, run.Model.YearReviewYear);

        // The CLI changes the config; the panel stays closed, so nothing has read the account since.
        if (change == "server") run.Server = "https://other.invalid";
        else run.Configured = false;
        Assert.Equal(2026, run.Model.YearReviewYear);

        // The tray menu's check before it is built.
        int before = run.SentCount;
        Assert.Null(await run.Model.RecheckYearReviewAsync());
        Assert.Equal(TrayMenu.Items(null), TrayMenu.Items(await run.Model.RecheckYearReviewAsync()));
        Assert.Null(run.Model.YearReviewYear);

        // A click from a menu built before the change opens nothing.
        await run.Model.OpenYearReviewAsync();
        Assert.DoesNotContain(run.SentSince(before), c => c.Name == "open_external");
    }

    /// <summary>
    /// The menu was built with the entry (its check read 2026), then the CLI changed the account while the
    /// menu stayed open: the click checks again and opens nothing.
    /// </summary>
    [Theory]
    [InlineData("server")]
    [InlineData("signed-out")]
    public async Task AClickAfterTheMenuWasBuiltChecksTheAccountAgain(string change)
    {
        using var run = await Start("win-year-review");
        run.Model.PanelOpening();
        WaitFor(() => run.Model.YearReviewYear != null);
        Assert.Equal(2026, await run.Model.RecheckYearReviewAsync());

        if (change == "server") run.Server = "https://other.invalid";
        else run.Configured = false;
        int before = run.SentCount;
        await run.Model.OpenYearReviewAsync();
        Assert.Equal(["get_app_status"], run.SentSince(before).ConvertAll(c => c.Name));
    }

    /// <summary>
    /// The account cannot be read (the backend answers with an error, or not within the limit): the tray menu
    /// leaves the entry out this time and a click opens nothing; the entry stays for the next check.
    /// </summary>
    [Theory]
    [InlineData("fails")]
    [InlineData("hangs")]
    public async Task AnAccountCheckThatFailsOffersNothing(string status)
    {
        using var run = await Start("win-year-review");
        run.Model.PanelOpening();
        WaitFor(() => run.Model.YearReviewYear != null);
        run.Model.YearReviewCheckLimit = TimeSpan.FromMilliseconds(200);
        run.Status = status;

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(await run.Model.RecheckYearReviewAsync());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"the check waited {watch.Elapsed}");
        Assert.Equal(TrayMenu.Items(null), TrayMenu.Items(await run.Model.RecheckYearReviewAsync()));

        int before = run.SentCount;
        await run.Model.OpenYearReviewAsync();
        Assert.Equal(["get_app_status"], run.SentSince(before).ConvertAll(c => c.Name));
        Assert.Equal(2026, run.Model.YearReviewYear);

        // Read again: offered again.
        run.Status = "ok";
        Assert.Equal(2026, await run.Model.RecheckYearReviewAsync());
    }

    /// <summary>
    /// A check gives up at the limit; meanwhile the CLI moves to another server and a read in time takes it.
    /// The first read's answer (the old server) arrives later and is dropped, not applied over the new one.
    /// </summary>
    [Fact]
    public async Task AnAnswerAfterTheLimitIsDropped()
    {
        using var run = await Start("win-year-review");
        run.Model.PanelOpening();
        WaitFor(() => run.Model.YearReviewYear != null);
        run.Model.YearReviewCheckLimit = TimeSpan.FromMilliseconds(100);
        run.Status = "late";
        Assert.Null(await run.Model.RecheckYearReviewAsync());

        run.Status = "ok";
        run.Server = "https://other.invalid";
        await run.Model.ReloadStatusAsync();
        Assert.Equal("https://other.invalid", run.Model.Status!.ApiUrl);
        Assert.Null(run.Model.YearReviewYear);

        // The late answer for https://example.invalid has arrived by now.
        await Task.Delay(700);
        Assert.Equal("https://other.invalid", run.Model.Status!.ApiUrl);
        Assert.Null(run.Model.YearReviewYear);
    }

    [Fact]
    public async Task TheSameAccountKeepsTheEntryForTheTrayMenu()
    {
        using var run = await Start("win-year-review");
        run.Model.PanelOpening();
        WaitFor(() => run.Model.YearReviewYear != null);
        int before = run.SentCount;
        Assert.Equal(2026, await run.Model.RecheckYearReviewAsync());
        // Only the local account read.
        Assert.Equal(["get_app_status"], run.SentSince(before).ConvertAll(c => c.Name));
        Assert.Equal(TrayMenu.YearReview, TrayMenu.Items(2026)[0].Id);
    }
}
