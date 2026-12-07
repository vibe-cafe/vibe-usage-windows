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

    /// <summary>Room for all of it: the card's far edge moves exactly with the box, the spring's bounce included.</summary>
    [Fact]
    public void WithRoomTheCardKeepsPaceWithTheBox()
    {
        foreach (double t in new[] { 0, .1, .5, 1, 1.006 })
            Assert.Equal(t, DisclosureSpring.CardShare(897, 1173, 897, 1173, 1500, t), 9);
    }

    /// <summary>
    /// Scene 04 at 150 % with 64 DIP (96 px) left above the panel and a 184 DIP (276 px)
    /// box: the top moves as far as the box has grown, so what is under the box stays
    /// put, until it meets the edge; then it holds there.
    /// </summary>
    [Fact]
    public void ShortOfRoomTheCardKeepsPaceUntilItMeetsTheEdge()
    {
        const double from = 897, cap = 993, wanted = 1173;
        foreach (double t in new[] { .05, .13, .2, .34 })
            Assert.Equal((wanted - from) * t, (cap - from) * DisclosureSpring.CardShare(from, cap, from, wanted, cap, t), 9);
        foreach (double t in new[] { .35, .6, 1, 1.006 })
            Assert.Equal(1, DisclosureSpring.CardShare(from, cap, from, wanted, cap, t), 9);
    }

    /// <summary>Folding away from the edge, the card holds there until its content fits, then shrinks with it.</summary>
    [Fact]
    public void ClosingFromTheEdgeTheCardHoldsUntilTheContentFits()
    {
        const double cap = 993, wantedFrom = 1173, end = 897;
        Assert.Equal(0, DisclosureSpring.CardShare(cap, end, wantedFrom, end, cap, .2), 9);
        double share = DisclosureSpring.CardShare(cap, end, wantedFrom, end, cap, .8);
        Assert.Equal(wantedFrom + (end - wantedFrom) * .8, cap + (end - cap) * share, 9);
        Assert.Equal(1, DisclosureSpring.CardShare(cap, end, wantedFrom, end, cap, 1), 9);
    }

    /// <summary>
    /// 「› 详情」 half folded away when 「› 其余 N 个」 is clicked: the new box starts closed
    /// and from rest where the card is on screen, so its progress stays within the
    /// spring's own small bounce. Borrowing the card's speed over the box's unrelated
    /// distance sent it to many times its height (Neon on #157).
    /// </summary>
    [Fact]
    public void AnotherDisclosureStartsFromRestWithItsOwnBox()
    {
        var details = new DisclosureMotion(DisclosureKind.Details, 1173, 897, 0, 0.05, 0.49);
        var (from, speed, opacity) = DisclosureSpring.Begin(DisclosureKind.Fold, expand: true, settledWanted: 897, cardHeight: 1040, details);
        Assert.Equal(1040, from);
        Assert.Equal(0, speed);
        Assert.Equal(0, opacity);
        double velocity = DisclosureSpring.Normalized(speed, from, 1061);
        for (double t = 0; t <= DisclosureSpring.SettlingSeconds; t += 0.001)
            Assert.InRange(DisclosureSpring.Value(t, velocity), 0, 1.0064);
        Assert.Equal(1, DisclosureSpring.Begin(DisclosureKind.Details, expand: false, 897, 1040,
            details with { Kind = DisclosureKind.Fold, Opacity = 0.2 }).Opacity);
    }

    /// <summary>The card's height at progress t (FlyoutController.UpdateDetails before rounding).</summary>
    private static double Card(double fromHeight, double endHeight, double wantedFrom, double wantedTo, double cap, double t) =>
        fromHeight + (endHeight - fromHeight) * DisclosureSpring.CardShare(fromHeight, endHeight, wantedFrom, wantedTo, cap, t);

    /// <summary>
    /// 「› 其余 N 个」 at 150 % (a 184 DIP box, 276 px) turned back 50 ms in: the new motion
    /// starts from the frame painted, so the card does not jump, keeps its speed, and the
    /// box (painted at the same progress) still matches it, so what is under it stays put.
    /// </summary>
    [Fact]
    public void AFoldTurningBackStartsFromTheFramePainted()
    {
        const double from = 897, wanted = 1173, cap = 1500, painted = 0.05;
        double t = DisclosureSpring.Value(painted);
        double card = Card(from, wanted, from, wanted, cap, t), box = 184 * t;
        var (start, speed, opacity) = DisclosureSpring.Begin(DisclosureKind.Fold, expand: false, settledWanted: wanted, cardHeight: card,
            new DisclosureMotion(DisclosureKind.Fold, from, wanted, 0, painted, 0.51));
        Assert.Equal(0.51, opacity);
        Assert.Equal(0, DisclosureSpring.CardShare(card, from, start, from, cap, 0), 9);
        Assert.Equal(card, Card(card, from, start, from, cap, 0), 9);
        Assert.Equal(box * 1.5, start - from, 9);
        double velocity = DisclosureSpring.Normalized(speed, start, from);
        Assert.Equal(276 * DisclosureSpring.Velocity(painted), (from - start) * velocity, 9);
        // Still: the settled height, from rest.
        Assert.Equal((1173.0, 0.0, 0.0), DisclosureSpring.Begin(DisclosureKind.Fold, expand: true, 1173, 1000, null));
    }

    /// <summary>
    /// Held at the work area's edge when turned back: the content still moves on, but the
    /// card's edge, which was not moving, stays at the edge until the content fits again.
    /// </summary>
    [Fact]
    public void AFoldTurningBackAtTheEdgeKeepsTheCardThere()
    {
        const double from = 897, wanted = 1173, cap = 993, painted = 0.1;
        double card = Card(from, cap, from, wanted, cap, DisclosureSpring.Value(painted));
        Assert.Equal(cap, card, 9);
        var (start, speed, _) = DisclosureSpring.Begin(DisclosureKind.Fold, expand: false, wanted, card,
            new DisclosureMotion(DisclosureKind.Fold, from, wanted, 0, painted, 1));
        Assert.True(start > cap && speed > 0);
        double velocity = DisclosureSpring.Normalized(speed, start, from);
        Assert.Equal(0, DisclosureSpring.CardShare(card, from, start, from, cap, 0), 9);
        Assert.Equal(cap, Card(card, from, start, from, cap, 0), 9);
        for (double s = 0.002; s < 0.02; s += 0.002)
        {
            double t = DisclosureSpring.Value(s, velocity);
            if (start + (from - start) * t >= cap) Assert.Equal(cap, Card(card, from, start, from, cap, t), 9);
            Assert.True(Card(card, from, start, from, cap, t) <= cap);
        }
    }

    /// <summary>「› 详情」 turned back eases on from the card painted, toward its own end.</summary>
    [Fact]
    public void DetailsTurningBackStartsFromTheCardPainted()
    {
        const double from = 909, end = 987, painted = 0.03;
        double card = Card(from, end, from, end, end, DisclosureSpring.Value(painted));
        var (start, speed, _) = DisclosureSpring.Begin(DisclosureKind.Details, expand: false, end, card,
            new DisclosureMotion(DisclosureKind.Details, from, end, 0, painted, 0.4));
        Assert.Equal(card, start, 9);
        Assert.Equal(0, DisclosureSpring.CardShare(card, from, start, from, end, 0), 9);
        Assert.Equal(card, Card(card, from, start, from, end, 0), 9);
        Assert.Equal(78 * DisclosureSpring.Velocity(painted), speed, 9);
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
