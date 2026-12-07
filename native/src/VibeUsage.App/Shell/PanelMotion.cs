using System;
using System.Numerics;

namespace VibeUsage.App.Shell;

internal readonly record struct Pop(float Scale, float Opacity, int TransformMs, int FadeMs, Vector2 First, Vector2 Second);

internal sealed class PanelMotion(Action<Pop, Action> animate, Action<Pop> snap)
{
    public static readonly Pop Open = new(1, 1, 220, 154, new(.22f, 1), new(.36f, 1));
    public static readonly Pop Close = new(.94f, 0, 140, 140, new(.5f, 0), new(.9f, .4f));
    public const float InitialScale = .9f;
    // Both Mac transforms are equivalent to a scale around a point 40 DIP
    // beyond the tray corner: (1 - .9) * 40 = 4, (1 - .94) * 40 = 2.4.
    public const float PivotDistance = 40;

    public static Vector3 Pivot(TaskbarEdge edge, bool farCorner, float width, float height) => edge switch
    {
        TaskbarEdge.Left => new(-PivotDistance, farCorner ? height : 0, 0),
        TaskbarEdge.Right => new(width + PivotDistance, farCorner ? height : 0, 0),
        TaskbarEdge.Top => new(farCorner ? width : 0, -PivotDistance, 0),
        _ => new(farCorner ? width : 0, height + PivotDistance, 0),
    };

    private int generation;
    public bool Closing { get; private set; }

    public void Play(bool show, bool enabled, Action? hidden = null)
    {
        int request = ++generation;
        Closing = !show && enabled;
        var target = show ? Open : Close;
        if (enabled) animate(target, Finished);
        else if (show) snap(Open);
        else Finished(); // Applying the smaller close region can clip the last opaque frame before Hide.

        void Finished()
        {
            if (request != generation) return;
            Closing = false;
            if (!show) hidden?.Invoke();
        }
    }

    public void Cancel() { generation++; Closing = false; }


    public static double Progress(Pop target, double elapsed, int duration)
    {
        if (elapsed >= duration) return 1;
        if (elapsed <= 0) return 0;
        double x = elapsed / duration;
        double lo = 0, hi = 1;
        for (int i = 0; i < 18; i++)
        {
            double u = (lo + hi) / 2;
            if (Cubic(u, target.First.X, target.Second.X) < x) lo = u;
            else hi = u;
        }
        return Cubic((lo + hi) / 2, target.First.Y, target.Second.Y);
    }

    public static double Lerp(double from, double to, double t) => from + (to - from) * t;
    private static double Cubic(double u, double p1, double p2) =>
        3 * (1 - u) * u * ((1 - u) * p1 + u * p2) + u * u * u;
}

/// <summary>Which disclosure is opening or closing: 「› 详情」 or 「› 其余 N 个」.</summary>
internal enum DisclosureKind { None, Details, Fold }

/// <summary>
/// A disclosure still on its way: which one, the height it moves the card toward from and
/// to (physical px), its starting velocity (distances per second), and as of the last
/// frame painted, the spring's seconds and its box's opacity.
/// </summary>
internal readonly record struct DisclosureMotion(DisclosureKind Kind, double WantedFrom, double WantedTo, double Velocity, double Seconds, double Opacity);

/// <summary>
/// How 「› 其余 N 个」 and 「› 详情」 open and close (Mac <c>ModernPanelMotion.disclosure</c>,
/// <c>Spring.snappy(duration: 0.2)</c>): SwiftUI's <c>Spring(duration: 0.2, bounce: 0.15)</c>,
/// unit mass, stiffness (2π / 0.2)², damping ratio 1 − 0.15. The content and
/// the panel's far edge move on it from the same instant, as the Mac's cards
/// and <c>PanelHeightAnimator</c> do. A new target while moving starts from the
/// height on screen with its speed (normalized to the new distance).
/// </summary>
internal static class DisclosureSpring
{
    public const double Duration = 0.2, Bounce = 0.15;
    private static readonly double Omega = 2 * Math.PI / Duration;
    private static readonly double Zeta = 1 - Bounce;
    private static readonly double DampedOmega = Omega * Math.Sqrt(1 - Zeta * Zeta);

    /// <summary>When the step is within 0.1 % of its distance for good (about 283 ms), at rest from zero speed.</summary>
    public static readonly double SettlingSeconds = Math.Log(1000 / Math.Sqrt(1 - Zeta * Zeta)) / (Zeta * Omega);

    /// <summary>
    /// The way from 0 to 1 after <paramref name="seconds"/>, starting with
    /// <paramref name="velocity"/> (distances per second). Past the settling time it is 1;
    /// before it, the spring may pass 1 by a fraction of a percent.
    /// </summary>
    public static double Value(double seconds, double velocity = 0)
    {
        if (seconds <= 0) return 0;
        if (seconds >= SettlingSeconds) return 1;
        var (c1, c2) = Coefficients(velocity);
        double decay = Math.Exp(-Zeta * Omega * seconds);
        return 1 + decay * (c1 * Math.Cos(DampedOmega * seconds) + c2 * Math.Sin(DampedOmega * seconds));
    }

    /// <summary>The speed along the way after <paramref name="seconds"/> (distances per second); 0 once settled.</summary>
    public static double Velocity(double seconds, double velocity = 0)
    {
        if (seconds <= 0) return velocity;
        if (seconds >= SettlingSeconds) return 0;
        var (c1, c2) = Coefficients(velocity);
        double decay = Math.Exp(-Zeta * Omega * seconds);
        double cos = Math.Cos(DampedOmega * seconds), sin = Math.Sin(DampedOmega * seconds);
        return decay * ((-Zeta * Omega * c1 + DampedOmega * c2) * cos + (-Zeta * Omega * c2 - DampedOmega * c1) * sin);
    }

    /// <summary>The way as it is drawn: the spring when animations are on, the end at once when the system turns them off.</summary>
    public static double Progress(double seconds, double velocity, bool animations) => animations ? Value(seconds, velocity) : 1;

    public static bool Settled(double seconds, bool animations) => !animations || seconds >= SettlingSeconds;

    /// <summary>
    /// Where a disclosure starts: the content height to move from, the speed (px per
    /// second) it already has and its box's opacity. Still: the settled height, from rest,
    /// the box closed (0) or open (1). The same disclosure turning back: the height on its
    /// way, its speed and its opacity carry on (Mac PanelHeightAnimator). Another one still
    /// moving: its content took its end at once, so this one starts where the card is on
    /// screen, from rest, its own box closed or open; the other's speed and opacity belong
    /// to a different distance and a different box.
    /// </summary>
    public static (double WantedFrom, double Speed, double Opacity) Begin(DisclosureKind kind, bool expand, double settledWanted,
        double cardHeight, DisclosureMotion? moving)
    {
        if (moving is not { } m) return (settledWanted, 0, expand ? 0 : 1);
        if (m.Kind != kind) return (cardHeight, 0, expand ? 0 : 1);
        double way = m.WantedTo - m.WantedFrom;
        return (m.WantedFrom + way * Value(m.Seconds, m.Velocity), way * Velocity(m.Seconds, m.Velocity), m.Opacity);
    }

    /// <summary>A speed in px per second as distances per second of the way ahead (none over a vanishing way).</summary>
    public static double Normalized(double speed, double wantedFrom, double wantedTo) =>
        Math.Abs(wantedTo - wantedFrom) >= 0.5 ? speed / (wantedTo - wantedFrom) : 0;

    /// <summary>
    /// The card's share of its way from <paramref name="fromHeight"/> to
    /// <paramref name="endHeight"/> at spring progress <paramref name="t"/>. It takes
    /// the height its content wants on the spring (<paramref name="wantedFrom"/> to
    /// <paramref name="wantedTo"/>, physical px) up to the work area's
    /// <paramref name="cap"/> (Mac <c>PanelHeightAnimator</c>), so until it meets the cap
    /// its far edge moves exactly as far as the box has grown, and what is under the box
    /// stays put. Past its end with the spring it passes 1 a little, never at the cap.
    /// </summary>
    public static double CardShare(double fromHeight, double endHeight, double wantedFrom, double wantedTo, double cap, double t)
    {
        double height = Math.Min(cap, wantedFrom + (wantedTo - wantedFrom) * t);
        double span = endHeight - fromHeight;
        return Math.Abs(span) >= 0.5 ? (height - fromHeight) / span : t;
    }

    // x(t) − 1 = e^(−ζωt) (c1 cos ωd t + c2 sin ωd t), x(0) = 0, x′(0) = velocity.
    private static (double C1, double C2) Coefficients(double velocity) => (-1, (velocity - Zeta * Omega) / DampedOmega);
}
