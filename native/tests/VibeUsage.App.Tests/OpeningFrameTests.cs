using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using VibeUsage.App.Shell;
using Xunit;

namespace VibeUsage.App.Tests;

public class OpeningFrameTests
{
    [Fact]
    public async Task StalledPresentationRevealsOnceAfterAbout300Ms()
    {
        var card = new object();
        var present = new TaskCompletionSource();
        var reveals = new List<(double Elapsed, bool TimedOut)>();
        var opening = new OpeningFrame(() => card, () => present.Task, (elapsed, _, timedOut, _) => reveals.Add((elapsed, timedOut)));

        var wait = opening.RenderedAsync();
        Assert.Empty(reveals);
        await wait.WaitAsync(TimeSpan.FromSeconds(5));
        var reveal = Assert.Single(reveals);
        Assert.True(reveal.TimedOut);
        // No earlier than the limit; a busy CI machine wakes it hundreds of milliseconds late.
        Assert.True(reveal.Elapsed >= 275, $"revealed after {reveal.Elapsed} ms");

        present.SetResult();
        Assert.Single(reveals);
    }

    [Fact]
    public async Task ReplacedCardCannotRevealOnTimeoutAndItsReplacementUsesTheSameDeadline()
    {
        var card = new object();
        var present = new TaskCompletionSource();
        var reveals = new List<object>();
        var opening = new OpeningFrame(() => card, () => present.Task, (_, _, _, _) => reveals.Add(card));

        var oldWait = opening.RenderedAsync();
        card = new object();
        await oldWait.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Empty(reveals);

        // The replacement's first Rendered event arrives after the deadline.
        await opening.RenderedAsync().WaitAsync(TimeSpan.FromMilliseconds(150));
        Assert.Same(card, Assert.Single(reveals));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RebuiltCardNeedsItsOwnPresentation(bool nextFrameAlreadyRendered)
    {
        object? card = null;
        var waits = new Queue<TaskCompletionSource>();
        var first = new TaskCompletionSource();
        var second = new TaskCompletionSource();
        waits.Enqueue(first);
        waits.Enqueue(second);
        var reveals = new List<int>();
        var opening = new OpeningFrame(() => card, () => waits.Dequeue().Task, (_, attempts, timedOut, _) =>
        {
            Assert.False(timedOut);
            reveals.Add(attempts);
        });
        await opening.RenderedAsync(); // layout is still empty
        card = new object();
        var oldWait = opening.RenderedAsync();
        await opening.RenderedAsync(); // another tick for the same tree
        card = new object(); // usage arrived while the compositor was busy
        var newWait = nextFrameAlreadyRendered ? opening.RenderedAsync() : Task.CompletedTask;
        first.SetResult();
        await oldWait;
        Assert.Empty(reveals);
        if (!nextFrameAlreadyRendered) newWait = opening.RenderedAsync();
        second.SetResult();
        await newWait;
        Assert.Equal(2, Assert.Single(reveals));
    }

    /// <summary>
    /// #166's CI (scene 47): a reply replaced the card while the first wait ran, and the
    /// replacement's frame went by while it was not arranged yet (or before the wait ended):
    /// no Rendered event comes after the wait, and the panel must still be revealed.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACardReplacedDuringTheWaitIsRevealedWithoutAnotherFrame(bool replacementFrameUnarranged)
    {
        object? card = new object();
        var first = new TaskCompletionSource();
        var second = new TaskCompletionSource();
        var waits = new Queue<TaskCompletionSource>([first, second]);
        var later = new Queue<(Func<Task> Look, TimeSpan Delay)>();
        var reveals = new List<(object? Card, int Attempts, RevealCause Cause)>();
        var opening = new OpeningFrame(() => card, () => waits.Dequeue().Task, (_, attempts, _, cause) => reveals.Add((card, attempts, cause)),
            (look, delay) => later.Enqueue((look, delay)));

        var oldWait = opening.RenderedAsync();
        var replacement = new object();
        if (replacementFrameUnarranged)
        {
            // The replacement's frame: XAML has not arranged it yet. A look again shortly, not at once.
            card = null;
            await opening.RenderedAsync();
            Assert.Equal(OpeningFrame.EmptyLookDelay, Assert.Single(later).Delay);
        }
        card = replacement;
        first.SetResult();
        await oldWait;
        Assert.Empty(reveals);

        // No Rendered event from here on: only the dispatcher's looks.
        var look = Assert.Single(later);
        later.Dequeue();
        var running = look.Look();
        second.SetResult();
        await running;
        Assert.Empty(later);
        var reveal = Assert.Single(reveals);
        Assert.Same(replacement, reveal.Card);
        Assert.Equal(2, reveal.Attempts);
        Assert.Equal(RevealCause.Look, reveal.Cause);
    }

    /// <summary>
    /// A look that still finds no arranged card looks again <see cref="OpeningFrame.EmptyLookDelay"/>
    /// later, at most <see cref="OpeningFrame.EmptyLooks"/> times in a row (no spinning on the
    /// dispatcher); a card arriving reveals; a hide stops the looks.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyLooksAreSpacedAndBounded(bool cardArrives)
    {
        object? card = new object();
        var present = new TaskCompletionSource();
        var later = new Queue<(Func<Task> Look, TimeSpan Delay)>();
        var reveals = new List<RevealCause>();
        var opening = new OpeningFrame(() => card, () => present.Task, (_, _, _, cause) => reveals.Add(cause),
            (look, delay) => later.Enqueue((look, delay)));
        // The open's first wait; its card is replaced and the replacement not arranged yet when it ends.
        var firstWait = opening.RenderedAsync();
        card = null;
        present.SetResult();
        await firstWait; // its check finds no card: look again at once
        Assert.Equal(TimeSpan.Zero, Assert.Single(later).Delay);
        int looks = 0;
        while (later.TryDequeue(out var next))
        {
            looks++;
            Assert.True(looks <= OpeningFrame.EmptyLooks, "the looks must stop");
            if (looks > 1) Assert.Equal(OpeningFrame.EmptyLookDelay, next.Delay);
            if (cardArrives && looks == 3) card = new object();
            await next.Look();
        }
        if (cardArrives)
        {
            Assert.Equal(3, looks);
            Assert.Equal(RevealCause.Look, Assert.Single(reveals));
        }
        else
        {
            Assert.Equal(OpeningFrame.EmptyLooks, looks);
            Assert.Empty(reveals);
        }
    }

    /// <summary>
    /// The controller's fallback (3c0624a's CI: a cold, slow first start had no card arranged for
    /// about 970 ms, and a 1 s fallback cut the first wait 27 ms in). No card yet: keep waiting
    /// until the 3 s cap; a wait under way less than 300 ms: the rest of them; a wait that ended
    /// without a reveal: now.
    /// </summary>
    [Fact]
    public void TheFallbackGivesASlowFirstLayoutTimeAndRevealsAStuckOpen()
    {
        TimeSpan At(double ms) => TimeSpan.FromMilliseconds(ms);
        // No card arranged yet at 1 s, and on until the cap: look again shortly, never reveal.
        Assert.Equal(OpeningFrame.FallbackStep, OpeningFrame.FallbackDelay(OpeningFrame.FallbackFirst, attempts: 0, waiting: false, waitedMs: 0));
        Assert.Equal(At(100), OpeningFrame.FallbackDelay(At(2900), 0, false, 0));
        // At the 3 s cap: reveal whatever the open is doing.
        Assert.Null(OpeningFrame.FallbackDelay(OpeningFrame.FallbackCap, 0, false, 0));
        Assert.Null(OpeningFrame.FallbackDelay(At(3200), 1, true, 50));
        // A wait under way for 27 ms at 1 s: the rest of its 300 ms, and a little.
        Assert.Equal(At(300 - 27 + 20), OpeningFrame.FallbackDelay(OpeningFrame.FallbackFirst, 1, true, 27));
        // A wait that ended without a reveal (the stuck open), or one past its 300 ms: now.
        Assert.Null(OpeningFrame.FallbackDelay(OpeningFrame.FallbackFirst, 1, false, 400));
        Assert.Null(OpeningFrame.FallbackDelay(OpeningFrame.FallbackFirst, 2, true, 320));
        // A stuck open found after a slow first layout reveals at that look, not at the cap.
        Assert.Null(OpeningFrame.FallbackDelay(At(1750), 1, false, 300));
    }

    [Fact]
    public async Task WaitingSaysWhetherAWaitIsInProgress()
    {
        object? card = new object();
        var present = new TaskCompletionSource();
        var opening = new OpeningFrame(() => card, () => present.Task, (_, _, _, _) => { });
        Assert.False(opening.Waiting);
        var wait = opening.RenderedAsync();
        Assert.True(opening.Waiting);
        Assert.Equal(1, opening.Attempts);
        card = new object();
        present.SetResult();
        await wait;
        Assert.False(opening.Waiting); // ended without a reveal: the fallback reveals at its next look
    }

    [Fact]
    public async Task ALookQueuedForAnEarlierOpenRevealsNothing()
    {
        object? card = new object();
        var present = new TaskCompletionSource();
        var later = new Queue<(Func<Task> Look, TimeSpan Delay)>();
        var reveals = new List<int>();
        var opening = new OpeningFrame(() => card, () => present.Task, (_, attempts, _, _) => reveals.Add(attempts),
            (look, delay) => later.Enqueue((look, delay)));
        var wait = opening.RenderedAsync();
        card = new object();
        present.SetResult();
        await wait;
        opening.Cancel(); // hidden before the dispatcher's turn
        await later.Dequeue().Look();
        Assert.Empty(reveals);
        Assert.Empty(later);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HideAndImmediateReopenIgnoreTheOldWait(bool oldWaitTimesOut)
    {
        var card = new object();
        var first = new TaskCompletionSource();
        var second = new TaskCompletionSource();
        var present = first;
        var reveals = new List<int>();
        var opening = new OpeningFrame(() => card, () => present.Task, (_, attempts, _, _) => reveals.Add(attempts));
        var oldWait = opening.RenderedAsync();
        opening.Cancel();
        present = second;
        var newWait = opening.RenderedAsync();
        second.SetResult();
        await newWait;
        Assert.Equal(1, Assert.Single(reveals));
        if (!oldWaitTimesOut) first.SetResult();
        await oldWait.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, Assert.Single(reveals));
    }
}
