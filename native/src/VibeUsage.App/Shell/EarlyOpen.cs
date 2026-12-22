using System;

namespace VibeUsage.App.Shell;

/// <summary>
/// An open asked for while the app was still starting (#225). The tray icon is up seconds before the
/// panel, which waits for the backend's first answers. Only the last one is kept, and the panel opens
/// for it once, at the end of its warm-up.
///
/// The window in front and the one under the click are taken when the click comes, not when the panel
/// is ready: by then the 「^」 overflow has closed, and the window in front may already be one the user
/// went to meanwhile, with nothing left to compare it with.
///
/// It has no age limit. A user who went on to something else shows by the window in front, however long
/// the start took; one still at the taskbar is waiting for this panel, and dropping the click because
/// the start was slow is the bug this fixes.
/// </summary>
/// <param name="Foreground">The window in front then.</param>
/// <param name="ClickedClass">The class of the root window under the click then; null when not found or not a click on the icon.</param>
/// <param name="At"><see cref="Environment.TickCount64"/> then.</param>
internal sealed record EarlyOpen(Win32.POINT? Anchor, OpenSource Source, IntPtr Foreground, string? ClickedClass, long At)
{
    /// <summary>Asked now.</summary>
    public static EarlyOpen Take(Win32.POINT? anchor, OpenSource source)
    {
        string? clicked = null;
        if (source == OpenSource.TrayMouse && anchor is Win32.POINT at
            && Win32.GetAncestor(Win32.WindowFromPoint(at), Win32.GA_ROOT) is var root && root != IntPtr.Zero)
            clicked = Win32.ClassName(root);
        return new(anchor, source, Win32.GetForegroundWindow(), clicked, Environment.TickCount64);
    }

    /// <summary>
    /// Why the panel, ready now, does not open for it, or null: the user went to another window since, by
    /// #183's rule (<see cref="DismissPolicy.ClickedAwayBeforeShow"/>). The desktop in front is no such
    /// window here: at sign-in it is what lies under everything, not something the user went to. A second
    /// start of the exe opens whatever is in front, as a first one does: the Start menu it came from has
    /// closed since, so the window in front has changed anyway.
    /// </summary>
    /// <param name="foreground">The window in front now.</param>
    /// <param name="ours">It is the panel itself or one of its popups.</param>
    public string? ClickedAway(IntPtr foreground, string windowClass, bool ours)
    {
        if (Source == OpenSource.Relaunch || foreground == IntPtr.Zero || windowClass is "Progman" or "WorkerW") return null;
        return DismissPolicy.ClickedAwayBeforeShow(foreground != Foreground, windowClass, ours, ClickedClass);
    }
}
