using System;

namespace VibeUsage.App.Shell;

/// <summary>
/// An open asked for while the app was still starting (#225). The tray icon is up seconds before the
/// panel, which waits for the backend's first answers. Only the last one is kept, and the panel opens
/// for it once, at the end of its warm-up.
///
/// The window in front and the one under the click are taken when it is asked, not when the panel is
/// ready: by then the 「^」 overflow has closed, and the window in front may already be one the user
/// went to meanwhile, with nothing left to compare it with.
///
/// It has no age limit. A user who went on to something else shows by the window in front, however long
/// the start took; one still at the taskbar is waiting for this panel, and dropping the click because
/// the start was slow is the bug this fixes.
/// </summary>
/// <param name="Foreground">The window in front then.</param>
/// <param name="ForegroundClass">Its class (<see cref="Win32.ClassName"/>).</param>
/// <param name="ClickedClass">The class of the root window under the click then; null when not found or not a click on the icon.</param>
/// <param name="At"><see cref="Environment.TickCount64"/> then.</param>
internal sealed record EarlyOpen(Win32.POINT? Anchor, OpenSource Source, IntPtr Foreground, string ForegroundClass, string? ClickedClass, long At)
{
    /// <summary>Asked now.</summary>
    public static EarlyOpen Take(Win32.POINT? anchor, OpenSource source)
    {
        string? clicked = null;
        if (source == OpenSource.TrayMouse && anchor is Win32.POINT at
            && Win32.GetAncestor(Win32.WindowFromPoint(at), Win32.GA_ROOT) is var root && root != IntPtr.Zero)
            clicked = Win32.ClassName(root);
        var fg = Win32.GetForegroundWindow();
        return new(anchor, source, fg, Win32.ClassName(fg), clicked, Environment.TickCount64);
    }

    /// <summary>
    /// Why the panel, ready now, does not open for it, or null: the user went to another window since.
    ///
    /// Asked at the icon: #183's rule (<see cref="DismissPolicy.ClickedAwayBeforeShow"/>). The desktop in
    /// front is no such window here: at sign-in it lies under everything, it is not something the user went to.
    ///
    /// A second start of the exe takes the keyboard, so it does not open over a window the user has gone to
    /// from the one it was started in (a folder, a terminal). Started from the shell (Start, search, the
    /// taskbar, the desktop) or from a window that closed or hid itself since (the Run dialog, a launcher),
    /// another window is in front anyway, without the user going anywhere: it opens, as it does whenever
    /// that is in doubt (no class to read).
    /// </summary>
    /// <param name="foreground">The window in front now.</param>
    /// <param name="ours">It is the panel itself or one of its popups.</param>
    /// <param name="askedFromIsUp">The window in front when it was asked is still on the screen.</param>
    public string? WentElsewhere(IntPtr foreground, string windowClass, bool ours, bool askedFromIsUp)
    {
        if (foreground == IntPtr.Zero || IsDesktop(windowClass)) return null;
        if (Source != OpenSource.Relaunch)
            return DismissPolicy.ClickedAwayBeforeShow(foreground != Foreground, windowClass, ours, ClickedClass);
        if (foreground == Foreground || ours || !askedFromIsUp || IsShell(ForegroundClass) || IsShell(windowClass)) return null;
        return $"foreground-changed fg={windowClass}";
    }

    private static bool IsDesktop(string windowClass) => windowClass is "Progman" or "WorkerW";

    /// <summary>
    /// The shell's own windows. Start, search and the notification centre are bare CoreWindows (a Store app's
    /// window is an ApplicationFrameWindow). A class that cannot be read counts as the shell's: when in doubt, open.
    /// </summary>
    private static bool IsShell(string windowClass) =>
        IsDesktop(windowClass) || DismissPolicy.IsTaskbarOrOverflow(windowClass) || windowClass is "Windows.UI.Core.CoreWindow" or "(unknown)";
}
