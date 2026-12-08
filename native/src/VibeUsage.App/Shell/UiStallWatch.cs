using System;
using System.Threading;

namespace VibeUsage.App.Shell;

/// <summary>
/// Writes a line when the UI thread stops answering while the panel is open (#158). A
/// thread-pool timer posts an empty item to the UI thread's dispatcher every
/// <see cref="PingMs"/>; one not run within <see cref="StallMs"/> logs where the open was
/// (<see cref="StallClock"/>), its late run logs how long the thread was gone. The line is
/// written from the timer's thread, so it lands while the UI thread is still held.
/// Logging only: nothing waits on it, and it runs only between an open and the next close.
/// </summary>
internal sealed class UiStallWatch : IDisposable
{
    public const int PingMs = 250;

    private readonly Func<Action, bool> post;
    private readonly Func<string> where;
    private readonly Action<string> log;
    private readonly Func<long> nowMs;
    private readonly Func<Action, IDisposable> startTimer;
    private readonly object gate = new();
    private readonly StallClock clock = new(StallClock.StallMs);
    private IDisposable? timer;
    private int generation;

    /// <param name="post">Queues an action on the UI thread; false when the queue is gone.</param>
    /// <param name="where">What the UI thread is doing, read from the timer's thread.</param>
    /// <param name="nowMs">Milliseconds on a monotonic clock; tests pass their own.</param>
    /// <param name="startTimer">Calls the tick every <see cref="PingMs"/> until disposed; tests tick by hand.</param>
    public UiStallWatch(Func<Action, bool> post, Func<string> where, Action<string> log,
                        Func<long>? nowMs = null, Func<Action, IDisposable>? startTimer = null)
    {
        this.post = post;
        this.where = where;
        this.log = log;
        this.nowMs = nowMs ?? (() => Environment.TickCount64);
        this.startTimer = startTimer ?? (tick => new Timer(_ => tick(), null, PingMs, PingMs));
    }

    public bool Running
    {
        get { lock (gate) return timer != null; }
    }

    /// <summary>On the UI thread. Starting while running changes nothing.</summary>
    public void Start()
    {
        lock (gate)
        {
            if (timer != null) return;
            generation++;
            clock.Reset();
            timer = startTimer(Tick);
        }
    }

    /// <summary>On the UI thread, which is answering then: a stall still open is logged as over.</summary>
    public void Stop()
    {
        string? line;
        lock (gate)
        {
            if (timer == null) return;
            timer.Dispose();
            timer = null;
            generation++;
            line = clock.Answered(nowMs());
        }
        if (line != null) log(line);
    }

    public void Dispose() => Stop();

    /// <summary>One timer tick; tests call it directly. It runs on a thread-pool thread, where an
    /// exception would end the process: anything thrown is logged instead.</summary>
    internal void Tick()
    {
        try
        {
            TickOnce();
        }
        catch (Exception ex)
        {
            log($"ui stall watch tick failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void TickOnce()
    {
        int gen;
        bool ping;
        string? line;
        lock (gate)
        {
            if (timer == null) return;
            gen = generation;
            (ping, line) = clock.Tick(nowMs(), where);
        }
        if (line != null) log(line);
        if (ping && !post(() => Answered(gen)))
        {
            lock (gate)
            {
                if (gen == generation) clock.Reset();
            }
        }
    }

    private void Answered(int gen)
    {
        string? line;
        lock (gate)
        {
            if (gen != generation) return;
            line = clock.Answered(nowMs());
        }
        if (line != null) log(line);
    }
}

/// <summary>
/// The stall watch's decisions, without threads or clocks. One ping is out at a time; a ping
/// out for <see cref="StallMs"/> or longer is reported once, and its answer reports the end.
/// </summary>
internal sealed class StallClock
{
    public const long StallMs = 1000;

    private readonly long stallMs;
    private long sentAt = -1;
    private bool reported;
    private string stalledIn = "";

    public StallClock(long stallMs) => this.stallMs = stallMs;

    /// <summary>A tick at <paramref name="now"/>: whether to post a ping, and a line when the one out is overdue.</summary>
    public (bool Ping, string? Line) Tick(long now, Func<string> where)
    {
        if (sentAt < 0)
        {
            sentAt = now;
            return (true, null);
        }
        if (reported || now - sentAt < stallMs) return (false, null);
        reported = true;
        stalledIn = where();
        return (false, $"ui thread stalled: no answer for {now - sentAt} ms (during {stalledIn})");
    }

    /// <summary>The ping ran on the UI thread at <paramref name="now"/>; a line when a stall was reported.</summary>
    public string? Answered(long now)
    {
        if (sentAt < 0) return null;
        string? line = reported ? $"ui thread answering again after {now - sentAt} ms (stalled during {stalledIn})" : null;
        Reset();
        return line;
    }

    public void Reset()
    {
        sentAt = -1;
        reported = false;
        stalledIn = "";
    }
}
