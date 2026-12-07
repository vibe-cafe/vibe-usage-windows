using System;
using System.Collections.Generic;
using VibeUsage.App.Shell;
using Xunit;

namespace VibeUsage.App.Tests;

public class PanelMotionTests
{
    [Fact]
    public void OpenBecomesOpaqueBeforeSettlingAndCloseAccelerates()
    {
        var played = new List<Pop>();
        var motion = new PanelMotion((target, _) => played.Add(target), _ => Assert.Fail());
        motion.Play(true, true);
        motion.Play(false, true);
        Assert.Equal(new Pop(1, 1, 220, 154, new(.22f, 1), new(.36f, 1)), played[0]);
        Assert.Equal(new Pop(.94f, 0, 140, 140, new(.5f, 0), new(.9f, .4f)), played[1]);
        Assert.Equal(.9f, PanelMotion.InitialScale);
        Assert.Equal(4f, (1 - PanelMotion.InitialScale) * PanelMotion.PivotDistance, 4);
        Assert.Equal(2.4f, (1 - played[1].Scale) * PanelMotion.PivotDistance, 4);
    }

    [Fact]
    public void PopAdvancesBetweenFramesWithinTheSameMillisecond()
    {
        var open = PanelMotion.Open;
        foreach (int duration in new[] { open.TransformMs, open.FadeMs })
        {
            double first = PanelMotion.Progress(open, 8.25, duration);
            double next = PanelMotion.Progress(open, 8.75, duration);
            Assert.True(next > first);
        }
    }

    [Fact]
    public void TrayReopenOutlivesTheOldCloseCompletion()
    {
        var completions = new Queue<Action>();
        var motion = new PanelMotion((_, finish) => completions.Enqueue(finish), _ => Assert.Fail());
        int hides = 0;
        motion.Play(false, true, () => hides++);
        Assert.True(motion.Closing);
        motion.Play(true, true);
        completions.Dequeue()(); // DWM delivers the interrupted close's completion.
        Assert.False(motion.Closing);
        Assert.Equal(0, hides);
        motion.Play(false, true, () => hides++);
        completions.Dequeue()(); // Old open callback cannot complete the new close either.
        Assert.True(motion.Closing);
        completions.Dequeue()();
        Assert.False(motion.Closing);
        Assert.Equal(1, hides);
    }

    [Theory]
    [InlineData(TaskbarEdge.Bottom, true, 520, 640)]
    [InlineData(TaskbarEdge.Bottom, false, 0, 640)]
    [InlineData(TaskbarEdge.Top, true, 520, -40)]
    [InlineData(TaskbarEdge.Left, true, -40, 600)]
    [InlineData(TaskbarEdge.Right, false, 560, 0)]
    public void ScaleOriginFacesTheTrayCorner(TaskbarEdge edge, bool far, int x, int y)
    {
        Assert.Equal(new System.Numerics.Vector3(x, y, 0), PanelMotion.Pivot(edge, far, 520, 600));
    }

    [Fact]
    public void ReducedMotionSettlesEveryTransitionInTheRequest()
    {
        var snapped = new List<Pop>();
        var motion = new PanelMotion((_, _) => Assert.Fail(), snapped.Add);
        bool hidden = false;
        motion.Play(true, false);
        motion.Play(false, false, () =>
        {
            // A closing pose would shrink the still-visible HWND region.
            Assert.Equal([PanelMotion.Open], snapped);
            hidden = true;
        });
        Assert.True(hidden);
        Assert.Equal([PanelMotion.Open], snapped);
        Assert.False(motion.Closing);
    }

    /// <summary>Mac ModernPanelMotion.disclosure is Spring.snappy(duration: 0.2): SwiftUI Spring(duration: 0.2, bounce: 0.15).</summary>
    [Fact]
    public void DisclosureFollowsTheMacSnappySpring()
    {
        Assert.Equal(0, DisclosureSpring.Value(0));
        Assert.InRange(DisclosureSpring.Value(0.05), .50, .52);
        Assert.InRange(DisclosureSpring.Value(0.1), .89, .90);
        // A small bounce: past the end by under 1 %, then back.
        double peak = 0;
        for (double t = 0; t < DisclosureSpring.SettlingSeconds; t += 0.001) peak = Math.Max(peak, DisclosureSpring.Value(t));
        Assert.InRange(peak, 1.005, 1.008);
        Assert.InRange(DisclosureSpring.SettlingSeconds, 0.28, 0.29);
        Assert.Equal(1, DisclosureSpring.Value(DisclosureSpring.SettlingSeconds));
        Assert.Equal(0, DisclosureSpring.Velocity(DisclosureSpring.SettlingSeconds));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(4.0)]
    [InlineData(-3.0)]
    public void DisclosureSpeedIsTheSlopeOfItsWay(double start)
    {
        Assert.Equal(start, DisclosureSpring.Velocity(1e-9, start), 4);
        foreach (double t in new[] { 0.02, 0.07, 0.15, 0.25 })
        {
            double slope = (DisclosureSpring.Value(t + 1e-6, start) - DisclosureSpring.Value(t - 1e-6, start)) / 2e-6;
            Assert.Equal(slope, DisclosureSpring.Velocity(t, start), 3);
        }
    }

    /// <summary>A second click before the box settled turns back from the height on screen, at the speed it had.</summary>
    [Fact]
    public void ATurnBackKeepsTheHeightAndSpeedOnScreen()
    {
        double from = 400, to = 700, back = 400, at = 0.06;
        double height = from + (to - from) * DisclosureSpring.Value(at);
        double speed = (to - from) * DisclosureSpring.Velocity(at);
        double velocity = speed / (back - height);
        Assert.True(speed > 0);
        Assert.Equal(height, height + (back - height) * DisclosureSpring.Value(0, velocity), 6);
        Assert.Equal(speed, (back - height) * DisclosureSpring.Velocity(0, velocity), 6);
        // It keeps going up for a moment before it turns down.
        Assert.True(height + (back - height) * DisclosureSpring.Value(0.005, velocity) > height);
        Assert.Equal(back, height + (back - height) * DisclosureSpring.Value(DisclosureSpring.SettlingSeconds, velocity), 6);
    }

    [Fact]
    public void WithAnimationsOffADisclosureIsAtItsEndAtOnce()
    {
        Assert.Equal(1, DisclosureSpring.Progress(0, 0, animations: false));
        Assert.True(DisclosureSpring.Settled(0, animations: false));
        Assert.Equal(0, DisclosureSpring.Progress(0, 0, animations: true));
        Assert.False(DisclosureSpring.Settled(0.1, animations: true));
    }
}
