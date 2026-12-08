using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace VibeUsage.App.Shell;

/// <summary>
/// How long each step of a panel open took on the UI thread (#158). The open logs them on one
/// line only when a step took more than <see cref="SlowMs"/>, so the log names the step that
/// held the UI thread. Logging only: nothing waits on these times.
/// </summary>
internal sealed class StepTimes
{
    public const double SlowMs = 200;

    private readonly Func<double> nowMs;
    private readonly Action<string>? began;
    private readonly List<(string Step, double Ms)> done = new();
    private string? current;
    private double startedAt;

    /// <param name="began">Told each step's name as it begins (the stall watch's context).</param>
    /// <param name="nowMs">Milliseconds on a monotonic clock; tests pass their own.</param>
    public StepTimes(Action<string>? began = null, Func<double>? nowMs = null)
    {
        this.began = began;
        this.nowMs = nowMs ?? (() => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
    }

    /// <summary>Ends the running step, if any, and starts timing <paramref name="step"/>.</summary>
    public void Begin(string step)
    {
        double now = nowMs();
        Close(now);
        current = step;
        startedAt = now;
        began?.Invoke(step);
    }

    /// <summary>Ends the running step.</summary>
    public void End() => Close(nowMs());

    public bool AnySlow => done.Any(s => s.Ms > SlowMs);

    public double TotalMs => done.Sum(s => s.Ms);

    /// <summary>"opening=3 prepare=41 layout=4870 …", whole milliseconds in step order.</summary>
    public override string ToString() => string.Join(" ", done.Select(s => $"{s.Step}={s.Ms:F0}"));

    private void Close(double now)
    {
        if (current == null) return;
        done.Add((current, now - startedAt));
        current = null;
    }
}
