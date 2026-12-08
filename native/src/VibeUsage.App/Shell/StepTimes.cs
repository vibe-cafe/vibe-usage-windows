using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace VibeUsage.App.Shell;

/// <summary>
/// How long each step of a panel open took on the UI thread (#158). The open logs them on one
/// line only when a step took more than <see cref="SlowMs"/> or all of them more than
/// <see cref="TotalSlowMs"/>, so the log names the step that held the UI thread. The lines sit
/// above the first open after a start (its opening step takes 210–430 ms in CI), so they mark
/// only what is out of the ordinary. Logging only: nothing waits on these times.
/// </summary>
internal sealed class StepTimes
{
    public const double SlowMs = 500;
    public const double TotalSlowMs = 1000;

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

    public bool Slow => done.Any(s => s.Ms > SlowMs) || TotalMs > TotalSlowMs;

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
