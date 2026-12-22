using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VibeUsage.App.Panel;
using VibeUsage.App.Shell;
using VibeUsage.App.State;
using VibeUsage.Backend;
using Xunit;

namespace VibeUsage.App.Tests;

/// <summary>
/// The classic panel signed out (Mac ClassicPanelSizing, vibe-usage-app#304): as tall as its
/// content and footer until the account is linked, then the dashboard's 620; the edge against the
/// taskbar stays when signing in or out moves the height.
/// </summary>
public class ClassicSizingTests
{
    private sealed class Inline : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => callback(state);
    }

    [Fact]
    public void TheDashboardIsSixHundredTwentyWithoutMeasuring() =>
        Assert.Equal(620, ClassicSizing.HeightDip(true, () => throw new InvalidOperationException("measured")));

    [Theory]
    // About what the signed-out states measure with the footer (idle, the code, failed).
    [InlineData(381.4, 382.0)]
    [InlineData(489.0, 489.0)]
    [InlineData(404.01, 405.0)]
    public void SignedOutTheHeightIsTheContentsOwnRoundedUp(double content, double height) =>
        Assert.Equal(height, ClassicSizing.HeightDip(false, () => content));

    private static readonly Box Screen = new(0, 0, 1920, 1080);

    public static IEnumerable<object[]> Taskbars()
    {
        foreach (double scale in new[] { 1.0, 1.5 })
        {
            yield return [TaskbarEdge.Bottom, Screen with { H = 1032 }, new Box(1820, 1040, 32, 40), scale];
            yield return [TaskbarEdge.Top, Screen with { Y = 48, H = 1032 }, new Box(1820, 4, 32, 40), scale];
            yield return [TaskbarEdge.Left, Screen with { X = 60, W = 1860 }, new Box(10, 900, 40, 32), scale];
            yield return [TaskbarEdge.Right, Screen with { W = 1860 }, new Box(1870, 300, 40, 32), scale];
        }
    }

    /// <summary>The card as <c>FlyoutController.ComputeLayout</c> places it for a content height in DIPs.</summary>
    private static (Box Card, TaskbarEdge Edge) Card(Box work, Box icon, double dip, double scale)
    {
        double w = Math.Round(520 * scale);
        var edge = PanelPlacement.EdgeOf(Screen, work, icon).Edge;
        double h = PanelPlacement.Height(dip, scale, 0, work.H, edge);
        var p = PanelPlacement.Place(Screen, work, icon, w, h, scale);
        return (new Box(Math.Round(p.X), Math.Round(p.Y), w, h), p.Edge);
    }

    [Theory]
    [MemberData(nameof(Taskbars))]
    public void SigningInAndOutKeepsTheEdgeAgainstTheTaskbar(TaskbarEdge edge, Box work, Box icon, double scale)
    {
        var (signedOut, placed) = Card(work, icon, 382, scale);
        var (dashboard, _) = Card(work, icon, ClassicSizing.DashboardDip, scale);
        Assert.Equal(edge, placed);
        Assert.Equal(Math.Ceiling(382 * scale), signedOut.H);
        Assert.Equal(Math.Ceiling(620 * scale), dashboard.H);
        double gap = Math.Round(6 * scale);
        switch (edge)
        {
            // The edge against the taskbar stays 6 DIP from it; the far edge follows the height.
            case TaskbarEdge.Bottom:
                Assert.Equal(work.Bottom - gap, signedOut.Bottom);
                Assert.Equal(work.Bottom - gap, dashboard.Bottom);
                break;
            case TaskbarEdge.Top:
                Assert.Equal(work.Y + gap, signedOut.Y);
                Assert.Equal(work.Y + gap, dashboard.Y);
                break;
            case TaskbarEdge.Left:
                Assert.Equal(work.X + gap, signedOut.X);
                Assert.Equal(work.X + gap, dashboard.X);
                break;
            case TaskbarEdge.Right:
                Assert.Equal(work.Right - gap, signedOut.Right);
                Assert.Equal(work.Right - gap, dashboard.Right);
                break;
        }
        // Both inside the work area, at least 8 DIP from its other edges.
        double inset = Math.Round(8 * scale);
        foreach (var card in new[] { signedOut, dashboard })
        {
            Assert.InRange(card.Y, work.Y + (edge == TaskbarEdge.Top ? gap : inset), work.Bottom);
            Assert.InRange(card.Bottom, work.Y, work.Bottom - (edge == TaskbarEdge.Bottom ? gap : inset));
            Assert.InRange(card.X, work.X + (edge == TaskbarEdge.Left ? gap : inset), work.Right);
            Assert.InRange(card.Right, work.X, work.Right - (edge == TaskbarEdge.Right ? gap : inset));
        }
    }

    [Fact]
    public void OnAShortScreenTheDashboardIsCappedAndTheSignedOutPanelStillFollowsItsContent()
    {
        // 1366 × 768 at 125 % with a 40 px taskbar: 620 DIP (775 px) do not fit between the
        // 8 px gap to the taskbar and the 10 px inset at the top (the middle scrolls); 382 DIP do.
        var work = new Box(0, 0, 1366, 728);
        Assert.Equal(728 - 8 - 10, PanelPlacement.Height(620, 1.25, 0, work.H, TaskbarEdge.Bottom));
        Assert.Equal(478, PanelPlacement.Height(382, 1.25, 0, work.H, TaskbarEdge.Bottom));
    }

    /// <summary>
    /// 136j's sign-in through the model, as the panel draws it: each start of the demo's device
    /// link (waiting without a code, waiting with WDJB-MJHT, expired, success), then a reset.
    /// Signed out the panel keeps its content's height, whatever step the sign-in is at; the success
    /// makes it the 620 dashboard, the reset takes it back, and each change of account reaches the
    /// whole panel, so it is drawn and measured again.
    /// </summary>
    [Fact]
    public async Task SigningInAndOutSwitchesBetweenTheContentsHeightAndTheDashboard()
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var backend = DemoBackend.Create(new DemoScenario("136j"), new Inline());
        using var app = new AppModel(backend, style: new(true));
        await app.StartAsync();
        // Read while the pool still notifies (the usage read after a sign-in): a snapshot each time.
        var areas = new ConcurrentQueue<PanelArea>();
        app.PanelChanged += areas.Enqueue;
        const double content = 381.4;
        double Height() => ClassicSizing.HeightDip(app.IsConfigured, () => content);
        void SignedOut(string step)
        {
            Assert.True(app.Classic, step);
            Assert.False(app.IsConfigured, step);
            Assert.Equal(382, Height());
        }

        SignedOut("idle");
        _ = app.StartLinkAsync(); // the demo holds the first code back
        Assert.True(app.Linking);
        Assert.Null(app.LinkCode);
        SignedOut("waiting for a code");
        await app.CancelLinkAsync();
        await app.StartLinkAsync();
        Assert.Equal("WDJB-MJHT", app.LinkCode);
        SignedOut("waiting for the browser");
        await app.CancelLinkAsync();
        await app.StartLinkAsync();
        Assert.False(app.Linking);
        Assert.Equal("验证码已过期，请重新登录。", app.LinkError);
        SignedOut("failed");

        areas.Clear();
        await app.StartLinkAsync();
        WaitFor(() => app.IsConfigured);
        Assert.Equal(620, Height());
        Assert.False(app.Linking);
        Assert.Null(app.LinkCode);
        Assert.Contains(PanelArea.All, areas);

        areas.Clear();
        await backend.ResetConfigAsync();
        await app.ReloadStatusAsync();
        SignedOut("reset");
        Assert.Contains(PanelArea.All, areas);
    }

    /// <summary>
    /// A success straight from the code with a slow account read (the success event comes first,
    /// <c>get_app_status</c> after it): every state the panel is drawn in on the way is the code or
    /// the dashboard, never the idle sign-in between, so the panel goes from the code's height to 620
    /// in one step instead of shrinking to the idle height first.
    /// </summary>
    [Fact]
    public async Task ASuccessFromTheCodeGoesStraightToTheDashboard()
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var backend = DemoBackend.Create(new DemoScenario("136j"), new Inline());
        using var app = new AppModel(backend, style: new(true));
        await app.StartAsync();
        _ = app.StartLinkAsync(); // the demo holds the first code back; the second start shows it
        await app.CancelLinkAsync();
        await app.StartLinkAsync();
        Assert.Equal("WDJB-MJHT", app.LinkCode);

        var respond = backend.Respond!;
        var accountRead = new TaskCompletionSource();
        int accountReads = 0;
        backend.Respond = async (name, args) =>
        {
            if (name != "get_app_status") return await respond(name, args);
            Interlocked.Increment(ref accountReads);
            await accountRead.Task;
            using var doc = System.Text.Json.JsonDocument.Parse("""{"configured":true,"hostname":"demo","apiUrl":"https://example.invalid","version":"0.8.0","isDev":false,"runtimeAvailable":true,"testDiagnosticsAvailable":false,"updatesAvailable":true,"apiKeyDisplay":"vbu_k3f9...a41c"}""");
            return doc.RootElement.Clone();
        };
        // What the panel would measure in each drawn state, the footer included: the code 489, the idle sign-in 382.
        // The usage read that follows the landing still notifies from the pool while the asserts read this.
        var heights = new ConcurrentQueue<double>();
        app.PanelChanged += _ => heights.Enqueue(ClassicSizing.HeightDip(app.IsConfigured, () => app.LinkCode != null ? 489 : 382));
        backend.Publish(new BackendEvent.DeviceLink(new DeviceLinkState("success")));
        Assert.DoesNotContain(382.0, heights); // the account is not read yet: still the code
        // A second success while the account is read lands nothing more: one read, one landing.
        backend.Publish(new BackendEvent.DeviceLink(new DeviceLinkState("success")));
        Assert.Equal(1, accountReads);
        accountRead.SetResult();
        WaitFor(() => app.IsConfigured && !app.Linking);
        Assert.Null(app.LinkCode);
        Assert.DoesNotContain(382.0, heights);
        Assert.Equal(620, heights.Last());
        Assert.Equal(1, accountReads);
    }

    /// <summary>
    /// 136j-land, the CI scene of the landing: a round cancelled before its browser confirms
    /// lands nothing, not the next round either (the backend drops an old poll's result). Started
    /// again at once, only the new round's success comes, and it signs in.
    /// </summary>
    [Fact]
    public async Task InTheLandingSceneACancelledRoundConfirmsNothing()
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var backend = DemoBackend.Create(new DemoScenario("136j-land"), new Inline());
        using var app = new AppModel(backend, style: new(true));
        await app.StartAsync();
        int successes = 0;
        using var watch = backend.Subscribe(e =>
        {
            if (e is BackendEvent.DeviceLink { Value.Status: "success" }) Interlocked.Increment(ref successes);
        });
        await app.StartLinkAsync();
        Assert.Equal("WDJB-MJHT", app.LinkCode);
        await app.CancelLinkAsync();
        await app.StartLinkAsync();
        Assert.Equal("WDJB-MJHT", app.LinkCode);
        // 2.5 s to the browser's confirmation, then the account read answered 1.5 s late.
        WaitFor(() => app.IsConfigured && !app.Linking, 8000);
        Thread.Sleep(300);
        Assert.Equal(1, successes);
    }

    private static void WaitFor(Func<bool> done, int ms = 3000)
    {
        for (int i = 0; i < ms / 10 && !done(); i++) Thread.Sleep(10);
        Assert.True(done());
    }
}
