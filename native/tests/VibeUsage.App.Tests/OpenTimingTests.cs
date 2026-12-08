using System;
using System.Collections.Generic;
using VibeUsage.App.Shell;
using Xunit;

namespace VibeUsage.App.Tests;

public class OpenTimingTests
{
    [Fact]
    public void StepTimesListsEachStepAndFlagsOnlyASlowOne()
    {
        double now = 0;
        var began = new List<string>();
        var steps = new StepTimes(began.Add, () => now);

        steps.Begin("opening");
        now = 3;
        steps.Begin("layout");
        now = 503;
        steps.End();

        Assert.Equal(new[] { "opening", "layout" }, began);
        Assert.Equal("opening=3 layout=500", steps.ToString());
        Assert.Equal(503, steps.TotalMs);
        Assert.False(steps.Slow); // 500 ms is not over the line

        steps.Begin("show");
        now = 904;
        steps.End();
        steps.End(); // a second end adds nothing
        Assert.Equal("opening=3 layout=500 show=401", steps.ToString());
        Assert.False(steps.Slow); // 904 ms in all, none over 500

        steps.Begin("hooks");
        now = 1405;
        steps.End();
        Assert.True(steps.Slow); // hooks=501
    }

    [Fact]
    public void StepTimesFlagsALongOpenWhoseStepsAreEachShort()
    {
        double now = 0;
        var steps = new StepTimes(nowMs: () => now);
        foreach (var step in new[] { "opening", "prepare", "layout" })
        {
            steps.Begin(step);
            now += 333;
        }
        steps.End();
        Assert.False(steps.Slow); // 999 ms in all

        steps.Begin("show");
        now += 2;
        steps.End();
        Assert.True(steps.Slow); // 1001 ms in all, none over 500
    }

    [Fact]
    public void StallClockReportsOnceAfterASecondAndTheEndWhenAnswered()
    {
        var clock = new StallClock(1000);
        string where = "open step layout";

        Assert.Equal((true, (string?)null), clock.Tick(0, () => where));
        Assert.Equal((false, (string?)null), clock.Tick(250, () => where));
        Assert.Equal((false, (string?)null), clock.Tick(999, () => where));

        var stalled = clock.Tick(1000, () => where);
        Assert.False(stalled.Ping);
        Assert.Equal("ui thread stalled: no answer for 1000 ms (during open step layout)", stalled.Line);

        where = "first frame";
        Assert.Equal((false, (string?)null), clock.Tick(4000, () => where));
        Assert.Equal("ui thread answering again after 4977 ms (stalled during open step layout)", clock.Answered(4977));

        // The next tick sends a fresh ping; a quick answer logs nothing.
        Assert.Equal((true, (string?)null), clock.Tick(5000, () => where));
        Assert.Null(clock.Answered(5010));
        Assert.Null(clock.Answered(5020));
    }

    [Fact]
    public void StallWatchLogsAStallFromItsOwnThreadAndIgnoresAnswersAfterStop()
    {
        long now = 0;
        var queued = new List<Action>();
        var lines = new List<string>();
        var watch = new UiStallWatch(a => { queued.Add(a); return true; }, () => "open step prepare", lines.Add, () => now, _ => new Stopped());

        watch.Tick(); // not running: nothing
        Assert.Empty(queued);

        watch.Start();
        Assert.True(watch.Running);
        watch.Tick();
        Assert.Single(queued);
        now = 300;
        queued[0](); // answered in time
        Assert.Empty(lines);

        now = 500;
        watch.Tick();
        Assert.Equal(2, queued.Count);
        now = 1600;
        watch.Tick();
        Assert.Equal(new[] { "ui thread stalled: no answer for 1100 ms (during open step prepare)" }, lines);
        Assert.Equal(2, queued.Count); // no second ping while one is out

        now = 1700;
        watch.Stop(); // the UI thread runs Stop, so it is answering
        Assert.False(watch.Running);
        Assert.Equal("ui thread answering again after 1200 ms (stalled during open step prepare)", lines[1]);

        queued[1](); // the old ping runs late: ignored
        watch.Tick();
        Assert.Equal(2, lines.Count);
        Assert.Equal(2, queued.Count);
    }

    [Fact]
    public void StallWatchTriesAgainWhenTheQueueRefusesAPing()
    {
        long now = 0;
        bool accept = false;
        var queued = new List<Action>();
        var lines = new List<string>();
        var watch = new UiStallWatch(a => { if (accept) queued.Add(a); return accept; }, () => "open", lines.Add, () => now, _ => new Stopped());

        watch.Start();
        watch.Tick();
        now = 2000;
        accept = true;
        watch.Tick(); // the refused ping is not counted as a stall
        Assert.Empty(lines);
        Assert.Single(queued);
        watch.Dispose();
        Assert.False(watch.Running);
    }

    [Fact]
    public void StallWatchLogsAFailedTickInsteadOfThrowing()
    {
        var lines = new List<string>();
        var watch = new UiStallWatch(_ => throw new InvalidOperationException("queue gone"), () => "open", lines.Add, () => 0, _ => new Stopped());

        watch.Start();
        watch.Tick();
        Assert.Equal(new[] { "ui stall watch tick failed: InvalidOperationException: queue gone" }, lines);
    }

    private sealed class Stopped : IDisposable
    {
        public void Dispose() { }
    }
}
