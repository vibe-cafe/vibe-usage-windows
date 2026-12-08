using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace VibeUsage.App.Shell;

/// <summary>How an open's reveal came: a Rendered event, a look again (<see cref="OpeningFrame"/>) or the controller's fallback.</summary>
internal enum RevealCause { Rendered, Look, Fallback }

/// <summary>
/// The first frame of an open: the panel stays cloaked until the card XAML
/// arranged has been presented (a compositor commit and a DWM flush), then it
/// is revealed. Each Rendered event of XAML looks at the arranged card; a card
/// replaced meanwhile (a backend reply drawing it again) needs its own
/// presentation. <paramref name="later"/> looks again on the dispatcher, after
/// the given delay (none: the next turn at low priority), so a wait that ended on
/// a card replaced since its frame does not depend on another Rendered event,
/// which a still panel may never raise. A card not arranged yet is looked at again
/// a few times, <see cref="EmptyLookDelay"/> apart, at most <see cref="EmptyLooks"/>
/// in a row; past that, Rendered events and the controller's fallback carry on.
/// </summary>
internal sealed class OpeningFrame(Func<object?> arrangedCard, Func<Task> present, Action<double, int, bool, RevealCause> reveal,
    Action<Func<Task>, TimeSpan>? later = null)
{
    public static readonly TimeSpan EmptyLookDelay = TimeSpan.FromMilliseconds(15);
    public const int EmptyLooks = 3;

    private object? pendingCard;
    private int generation;
    private int attempts;
    private long? started;
    /// <summary>Counts opens (<see cref="Cancel"/>): a look again queued for an earlier one does nothing.</summary>
    private int open;
    private bool lookQueued;
    /// <summary>Looks again in a row that found no arranged card.</summary>
    private int emptyLooks;

    /// <summary>How many cards this open has waited on so far.</summary>
    public int Attempts => attempts;

    /// <summary>A wait on a card is in progress.</summary>
    public bool Waiting => pendingCard != null;

    /// <summary>The controller's fallback looks first this long after the open.</summary>
    public static readonly TimeSpan FallbackFirst = TimeSpan.FromSeconds(1);
    /// <summary>Past this, the panel is revealed as it stands whatever the open is doing.</summary>
    public static readonly TimeSpan FallbackCap = TimeSpan.FromSeconds(3);
    /// <summary>While no card has been arranged yet, how often the fallback looks again.</summary>
    public static readonly TimeSpan FallbackStep = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// The controller's fallback, still cloaked <paramref name="sinceOpen"/> after the open:
    /// null reveals now; a delay looks again then. No card arranged yet (a cold, slow first
    /// layout) keeps waiting, up to <see cref="FallbackCap"/>; a wait under way less than its
    /// 300 ms ago gets the rest of them; a wait that ended without a reveal (the stuck open)
    /// reveals now, and so does the cap.
    /// </summary>
    public static TimeSpan? FallbackDelay(TimeSpan sinceOpen, int attempts, bool waiting, double waitedMs)
    {
        var left = FallbackCap - sinceOpen;
        if (left <= TimeSpan.Zero) return null;
        if (attempts == 0) return left < FallbackStep ? left : FallbackStep;
        if (waiting && waitedMs < 300)
        {
            var rest = TimeSpan.FromMilliseconds(300 - waitedMs + 20);
            return rest < left ? rest : left;
        }
        return null;
    }

    /// <summary>Milliseconds since this open's first wait began; 0 before it.</summary>
    public double ElapsedMs => started is { } s ? Stopwatch.GetElapsedTime(s).TotalMilliseconds : 0;

    public Task RenderedAsync() => LookAsync(RevealCause.Rendered);

    private async Task LookAsync(RevealCause cause)
    {
        var card = arrangedCard();
        if (card == null)
        {
            // An open under way whose card is not arranged yet: look again shortly, a few times.
            if (started != null && (cause != RevealCause.Look || ++emptyLooks < EmptyLooks)) LookAgain(EmptyLookDelay);
            return;
        }
        emptyLooks = 0;
        if (card == pendingCard) return;
        pendingCard = card;
        int thisWait = ++generation;
        attempts++;
        started ??= Stopwatch.GetTimestamp();
        // Replacing the card must not restart the opening's timeout.
        var remaining = TimeSpan.FromMilliseconds(300) - Stopwatch.GetElapsedTime(started.Value);
        bool timedOut = remaining <= TimeSpan.Zero;
        if (!timedOut)
        {
            try { await present().WaitAsync(remaining); }
            catch (TimeoutException) { timedOut = true; }
        }
        if (thisWait != generation) return;
        pendingCard = null;
        // A backend reply can replace the tree before its next Rendered event.
        if (card == arrangedCard()) reveal(Stopwatch.GetElapsedTime(started.Value).TotalMilliseconds, attempts, timedOut, cause);
        // Its frame may have gone by already: look at the new card without waiting for another.
        else LookAgain(TimeSpan.Zero);
    }

    private void LookAgain(TimeSpan delay)
    {
        if (later == null || lookQueued) return;
        lookQueued = true;
        int thisOpen = open;
        later(async () =>
        {
            if (thisOpen != open) return;
            lookQueued = false;
            await LookAsync(RevealCause.Look);
        }, delay);
    }

    public void Cancel()
    {
        generation++;
        open++;
        attempts = 0;
        pendingCard = null;
        started = null;
        lookQueued = false;
        emptyLooks = 0;
    }
}
