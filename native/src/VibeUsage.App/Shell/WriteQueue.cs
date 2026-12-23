using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace VibeUsage.App.Shell;

/// <summary>
/// File writes in the order they were asked for, on a thread-pool thread, so a disk that does
/// not answer never holds the UI thread (#158: on CI runners a write hangs for seconds now and
/// then, and the first thing a tray click does is write a log line). A write that took longer than
/// <see cref="SlowMs"/> is reported once it is through. The actions handle their own errors.
/// </summary>
internal sealed class WriteQueue
{
    public const double SlowMs = 500;

    private readonly Action<string, double> slow;
    private readonly Func<double> nowMs;
    private readonly Queue<(string What, Action Write)> waiting = new();
    private bool writing;

    /// <param name="slow">Told what a slow write was and its milliseconds, on the writing thread; what it does is not timed.</param>
    /// <param name="nowMs">Milliseconds on a monotonic clock; tests pass their own.</param>
    public WriteQueue(Action<string, double> slow, Func<double>? nowMs = null)
    {
        this.slow = slow;
        this.nowMs = nowMs ?? (() => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
    }

    /// <summary>Asks for a write and returns at once.</summary>
    /// <param name="what">Its name in a slow write's report.</param>
    public void Post(string what, Action write)
    {
        lock (waiting)
        {
            waiting.Enqueue((what, write));
            if (writing) return;
            writing = true;
        }
        ThreadPool.QueueUserWorkItem(_ => WriteAll());
    }

    /// <summary>Waits until everything asked for is written, at most <paramref name="limit"/>; false when it ran out.</summary>
    public bool Flush(TimeSpan limit)
    {
        long end = Environment.TickCount64 + (long)limit.TotalMilliseconds;
        lock (waiting)
        {
            while (writing)
            {
                long left = end - Environment.TickCount64;
                if (left <= 0) return false;
                Monitor.Wait(waiting, TimeSpan.FromMilliseconds(left));
            }
            return true;
        }
    }

    private void WriteAll()
    {
        while (true)
        {
            (string What, Action Write) next;
            lock (waiting)
            {
                if (!waiting.TryDequeue(out next))
                {
                    writing = false;
                    Monitor.PulseAll(waiting);
                    return;
                }
            }
            double started = nowMs();
            next.Write();
            double took = nowMs() - started;
            if (took > SlowMs) slow(next.What, took);
        }
    }
}
