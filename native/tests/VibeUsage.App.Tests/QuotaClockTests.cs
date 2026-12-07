using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VibeUsage.App.Panel;
using VibeUsage.App.Shell;
using VibeUsage.App.State;
using VibeUsage.Display;
using Xunit;

namespace VibeUsage.App.Tests;

/// <summary>
/// The panel's 30 s clock on 订阅配额 (#161, Mac <c>ModernQuotaCardBody</c>): a
/// tick keeps the card's shape, so its controls stay, while the bars' triangles
/// move; a window passing its reset changes the shape, and only then is the
/// card drawn again.
/// </summary>
public class QuotaClockTests
{
    private sealed class Inline : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => callback(state);
    }

    private static async Task<AppModel> Scene(string id)
    {
        ShellLog.UseDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vu-app-tests"));
        var model = new AppModel(DemoBackend.Create(new DemoScenario(id), new Inline()));
        await model.StartAsync();
        return model;
    }

    [Theory]
    [InlineData("01")]
    [InlineData("04")]
    [InlineData("07")]
    public async Task ATickKeepsTheShapeAndMovesTheTriangles(string scene)
    {
        using var model = await Scene(scene);
        var now = DemoUsage.FixedNow(TimeZoneInfo.Local);
        var before = model.QuotaDisplay(now);
        var after = model.QuotaDisplay(now.AddSeconds(30));
        Assert.Equal(QuotaClock.Shape(before, model.QuotasBusy), QuotaClock.Shape(after, model.QuotasBusy));
        var moved = before.Subscriptions.Zip(after.Subscriptions)
            .SelectMany(p => QuotaClock.Paces(p.First).Zip(QuotaClock.Paces(p.Second)))
            .Where(p => p.First is double a && p.Second is double b && b > a)
            .ToArray();
        Assert.NotEmpty(moved);
    }

    /// <summary>The quota smoke's Q12f runs scene 07 at four times real time across one tick: its shape holds that long.</summary>
    [Fact]
    public async Task TheClockSmokeSceneKeepsItsShapeAcrossTheTick()
    {
        using var model = await Scene("07");
        var now = DemoUsage.FixedNow(TimeZoneInfo.Local);
        string shape = QuotaClock.Shape(model.QuotaDisplay(now), model.QuotasBusy);
        for (int seconds = 10; seconds <= 180; seconds += 10)
            Assert.Equal(shape, QuotaClock.Shape(model.QuotaDisplay(now.AddSeconds(seconds)), model.QuotasBusy));
    }

    [Fact]
    public async Task AWindowPassingItsResetChangesTheShape()
    {
        using var model = await Scene("01");
        var now = DemoUsage.FixedNow(TimeZoneInfo.Local);
        var before = model.QuotaDisplay(now);
        var reset = before.Overview.Rows.SelectMany(r => r.RowWindows).Select(m => m.ResetsAt).OfType<DateTimeOffset>().Where(t => t > now).Min();
        var after = model.QuotaDisplay(reset.AddSeconds(1));
        Assert.NotEqual(QuotaClock.Shape(before, model.QuotasBusy), QuotaClock.Shape(after, model.QuotasBusy));
    }

    [Fact]
    public async Task ATriangleIsWhereTheDisplaySaysTimeIs()
    {
        using var model = await Scene("01");
        var row = model.QuotaDisplay(DemoUsage.FixedNow(TimeZoneInfo.Local)).Subscriptions.First(r => r.RowWindows.Count > 0);
        var paces = QuotaClock.Paces(row);
        Assert.Equal(row.RowWindows.Count, paces.Length);
        for (int i = 0; i < paces.Length; i++)
            Assert.Equal(row.RowWindows[i].ExpectedPercent(row.Mode) / 100, paces[i]);
    }
}
