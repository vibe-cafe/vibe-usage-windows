using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace VibeUsage.App.Shell;

/// <summary>
/// The first frame of an open: the panel stays cloaked until the card XAML
/// arranged has been presented (a compositor commit and a DWM flush), then it
/// is revealed. Each Rendered event of XAML looks at the arranged card; a card
/// replaced meanwhile (a backend reply drawing it again) needs its own
/// presentation. <paramref name="later"/> runs a look again on the dispatcher
/// once layout has had its turn: a wait that ended on a card replaced since its
/// frame, or a frame whose card was not arranged yet, must not depend on
/// another Rendered event, which a still panel may never raise.
/// </summary>
internal sealed class OpeningFrame(Func<object?> arrangedCard, Func<Task> present, Action<double, int, bool> reveal,
    Action<Func<Task>>? later = null)
{
    private object? pendingCard;
    private int generation;
    private int attempts;
    private long? started;
    /// <summary>Counts opens (<see cref="Cancel"/>): a look again queued for an earlier one does nothing.</summary>
    private int open;
    private bool lookQueued;

    /// <summary>How many cards this open has waited on so far.</summary>
    public int Attempts => attempts;

    /// <summary>Milliseconds since this open's first wait began; 0 before it.</summary>
    public double ElapsedMs => started is { } s ? Stopwatch.GetElapsedTime(s).TotalMilliseconds : 0;

    public async Task RenderedAsync()
    {
        var card = arrangedCard();
        if (card == null)
        {
            // An open under way whose card is not arranged yet: look again after layout.
            if (started != null) LookAgain();
            return;
        }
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
        if (card == arrangedCard()) reveal(Stopwatch.GetElapsedTime(started.Value).TotalMilliseconds, attempts, timedOut);
        // Its frame may have gone by already: look at the new card without waiting for another.
        else LookAgain();
    }

    private void LookAgain()
    {
        if (later == null || lookQueued) return;
        lookQueued = true;
        int thisOpen = open;
        later(async () =>
        {
            lookQueued = false;
            if (thisOpen == open) await RenderedAsync();
        });
    }

    public void Cancel()
    {
        generation++;
        open++;
        attempts = 0;
        pendingCard = null;
        started = null;
    }
}
