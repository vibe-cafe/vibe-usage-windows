using System;
using System.Collections.Generic;

namespace VibeUsage.App.Shell;

/// <summary>How the panel was asked to open.</summary>
public enum OpenSource
{
    /// <summary>Left click on the tray icon, on the taskbar or in the 「^」 overflow.</summary>
    TrayMouse,
    /// <summary>Enter or Space on the tray icon after Win+B (<see cref="OpenPolicy.TraySource"/>).</summary>
    TrayKeyboard,
    /// <summary>「打开面板」 in the tray icon's menu opened by a right click.</summary>
    Menu,
    /// <summary>「打开面板」 in the tray icon's menu opened from the keyboard (menu key or Shift+F10 after Win+B).</summary>
    MenuKeyboard,
    /// <summary>The exe started again while running: Start menu, shortcut, restart after an update.</summary>
    Relaunch,
    /// <summary>This process started without --autostart.</summary>
    Startup,
}

/// <summary>
/// Who gets the keyboard when the panel opens (#85, maintainer decision 4).
/// A mouse open from the tray leaves the foreground with the taskbar: the
/// panel never takes keyboard focus, so the taskbar's 中/英 indicator does not
/// flip, and Esc is not available (no global hotkey); a click elsewhere or on
/// the icon closes it. Every other way in activates the panel, so it has the
/// keyboard, Esc closes it and clicking back to the previous window closes it.
/// </summary>
public static class OpenPolicy
{
    public static bool Activates(OpenSource source) =>
        source is OpenSource.TrayKeyboard or OpenSource.MenuKeyboard or OpenSource.Relaunch or OpenSource.Startup;

    /// <summary>
    /// Who selected the tray icon. Windows 11 sends NIN_SELECT for Enter and Space too, after the press and
    /// release of a click (#191, measured 2026-12-23), so for that message the place it came with and the
    /// pointer tell: at the icon's centre (<see cref="AnchorAtCentre"/>), with the pointer off the icon at the
    /// press and now and the taskbar or the 「^」 overflow still in front, it was the keyboard. A mouse
    /// click brings its own place, so a busy UI thread that gets to the press and the select only after the
    /// pointer has left still finds the mouse, except for a click as near that centre as counts. A touch leaves the
    /// pointer off the icon too, but Windows suppresses it then: that opens as a mouse click does, and so does
    /// the keyboard used after a touch until the mouse moves. Without the icon's place or the pointer's state, or
    /// with another window already in front (clicked before a busy UI thread got to the message), it stays a
    /// mouse click.
    /// </summary>
    /// <param name="keySelect">The message was NIN_KEYSELECT, always the keyboard's.</param>
    /// <param name="pressedOnIcon"><see cref="TrayPressTracker"/>: the pointer was on the icon at this click's press, wherever it is now.</param>
    /// <param name="cursorOnIcon">Whether it is on the icon now; null when the icon's place is unknown.</param>
    /// <param name="anchorAtCentre"><see cref="AnchorAtCentre"/> for this message; null when the icon's place is unknown.</param>
    /// <param name="cursorSuppressed"><see cref="Win32.CursorSuppressed"/>: the user is on touch or a pen; null when unknown.</param>
    /// <param name="foregroundClass">The class of the window in front as the message is handled.</param>
    public static OpenSource TraySource(bool keySelect, bool pressedOnIcon, bool? cursorOnIcon, bool? anchorAtCentre,
        bool? cursorSuppressed, string foregroundClass) =>
        keySelect || !pressedOnIcon && cursorOnIcon == false && anchorAtCentre == true && cursorSuppressed == false
                     && DismissPolicy.IsTaskbarOrOverflow(foregroundClass)
            ? OpenSource.TrayKeyboard : OpenSource.TrayMouse;

    /// <summary>
    /// Whether a tray message's anchor is the centre of the icon's rectangle, give or take
    /// <see cref="CentreTolerancePx"/>. Windows 11 puts it there for Enter and Space (measured on build 26300; the
    /// documentation says the upper-left corner), and where the click landed for the mouse. All in physical pixels.
    /// </summary>
    /// <param name="scale">The scale of the icon's monitor, 1 for 100 %.</param>
    public static bool AnchorAtCentre(int x, int y, Box icon, double scale)
    {
        int tolerance = CentreTolerancePx(scale);
        return Math.Abs(x - icon.Cx) <= tolerance && Math.Abs(y - icon.Cy) <= tolerance;
    }

    /// <summary>
    /// How far off the rectangle's centre still counts: 1 DIP, rounded up to whole pixels (1 at 100 %, 2 at 125 to
    /// 200 %, 3 at 225 to 300 %). The keyboard's anchor is the exact centre of the icon's button as UI Automation
    /// reads it, but the rectangle from Shell_NotifyIconGetRect is rounded otherwise: its centre was 0 or 1 px off
    /// at 100 to 200 % and 2 px at 225 % (build 26300, on the taskbar and in the 「^」 overflow).
    /// </summary>
    public static int CentreTolerancePx(double scale) => (int)Math.Ceiling(scale);

    /// <summary>Only keyboard opens show the focus ring on the first control.</summary>
    public static bool ShowsFocusRing(OpenSource source) => source is OpenSource.TrayKeyboard or OpenSource.MenuKeyboard;

    /// <summary>
    /// After the tray menu, the foreground goes back to where it was, except
    /// when 「打开面板」 came from the keyboard: then the panel takes it.
    /// Menu commands (<see cref="TrayMenu"/>): 0 dismissed, 1 打开面板, 2 立即同步, 3 设置, 4 退出,
    /// 5 年终总结 (the browser takes the foreground).
    /// </summary>
    public static bool RestoresForegroundAfterMenu(uint command, bool keyboard) =>
        command is 0 or 2 || command == 1 && !keyboard;
}

/// <summary>The tray icon's right-click menu, a native Windows menu.</summary>
public static class TrayMenu
{
    public const uint Open = 1, Sync = 2, Settings = 3, Quit = 4, YearReview = 5;

    /// <summary>
    /// Its items top to bottom; id 0 without text is a separator. While the server offers the 年终总结
    /// (<c>AppModel.YearReviewYear</c>), 「2026 年终总结」 heads it with a separator under it (Mac
    /// <c>StatusItemMenu</c>, vibe-usage-app#301); 「打开面板」 stays the default item.
    /// </summary>
    public static IReadOnlyList<(uint Id, string? Text)> Items(int? yearReview)
    {
        var items = new List<(uint Id, string? Text)>();
        if (yearReview is { } year)
        {
            items.Add((YearReview, $"{year} 年终总结"));
            items.Add((0, null));
        }
        items.Add((Open, "打开面板"));
        items.Add((0, null));
        items.Add((Sync, "立即同步"));
        items.Add((Settings, "设置"));
        items.Add((0, null));
        items.Add((Quit, "退出"));
        return items;
    }

    /// <summary>Before the panel exists (#225): what works without the data the start is still reading.</summary>
    public static readonly (uint Id, string? Text)[] Starting = [(Open, "打开面板"), (0, null), (Quit, "退出")];
}

/// <summary>What told the open panel that the user went elsewhere.</summary>
public enum DismissSignal
{
    /// <summary>The panel had been activated and lost it.</summary>
    Deactivated,
    /// <summary>Another program's window became the foreground.</summary>
    ForegroundChanged,
    /// <summary>
    /// The taskbar took a click while it already was the foreground (a tray
    /// open leaves it there), so no foreground change follows.
    /// </summary>
    TaskbarPressed,
    /// <summary>
    /// The panel shows with another program's window in front (Windows refused
    /// it the foreground on a start, or an open that takes none found that window
    /// there): a click back into it changes no foreground, but starts a mouse
    /// capture in that program.
    /// </summary>
    ForegroundAppPressed,
}

/// <summary>Whether a signal closes the panel. Pure, so the timing rules are unit-tested.</summary>
public static class DismissPolicy
{
    /// <summary>The click that opened the panel can still land on the taskbar or the overflow this long after.</summary>
    public const long OpeningGraceMs = 400;

    /// <summary>
    /// The 「^」 overflow closes itself after the click on our icon in it; its
    /// close and the focus moving back to the taskbar take longer than a
    /// plain taskbar click.
    /// </summary>
    public const long OverflowOpeningGraceMs = 1000;

    private static readonly HashSet<string> ShellTrayClasses = new(StringComparer.Ordinal)
    {
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "XamlExplorerHostIslandWindow",
    };

    private static readonly HashSet<string> TaskbarClasses = new(StringComparer.Ordinal)
    {
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
    };

    public static bool IsTaskbarOrOverflow(string windowClass) => ShellTrayClasses.Contains(windowClass);

    public static bool IsTaskbar(string windowClass) => TaskbarClasses.Contains(windowClass);

    /// <summary>
    /// Why the panel closes, or null when it stays.
    /// </summary>
    /// <param name="windowClass">The new foreground window's class; for <see cref="DismissSignal.TaskbarPressed"/> the class of the pressed window's root.</param>
    /// <param name="sinceOpenMs">Time since the panel was shown.</param>
    /// <param name="ownTransient">One of our own popups (tooltip, list, menu) took activation.</param>
    /// <param name="openedFromOverflow">The icon was in the 「^」 overflow when it was clicked.</param>
    public static string? HideReason(DismissSignal signal, string windowClass, long sinceOpenMs, bool ownTransient,
        bool openedFromOverflow = false)
    {
        if (ownTransient) return null;
        long grace = openedFromOverflow ? OverflowOpeningGraceMs : OpeningGraceMs;
        if (sinceOpenMs < grace && IsTaskbarOrOverflow(windowClass)) return null;
        if (signal == DismissSignal.TaskbarPressed && !IsTaskbar(windowClass)) return null;
        string what = signal switch
        {
            DismissSignal.Deactivated => "deactivated",
            DismissSignal.ForegroundChanged => "foreground-changed",
            DismissSignal.TaskbarPressed => "taskbar-pressed",
            _ => "foreground-app-pressed",
        };
        return $"{what} fg={windowClass}";
    }

    /// <summary>
    /// Why a tray open closes before it shows, or null: something the user clicked after the tray is in
    /// front. The taskbar, the 「^」 overflow, the panel and its popups in front never count (the settings
    /// window does, as for the hooks). When the window
    /// under the click, as the open began, was Explorer's own taskbar or overflow, the click gave it the
    /// foreground, so anything else in front came after it: closes whether that click landed before the
    /// open began (the UI thread busy when the tray's click came) or during it, and also for a click back
    /// into the window behind the overflow. Another shell's tray may never take the foreground, and the
    /// window under the click may not be found: then, as in #183, only a change since the open began
    /// counts. No time goes in: there is no grace to run out.
    /// </summary>
    /// <param name="foregroundChanged">The window in front is not the one in front when the open began.</param>
    /// <param name="ours">The panel itself or one of its popups.</param>
    /// <param name="clickedClass">The class of the root window under the tray click as the open began; null when not found.</param>
    public static string? ClickedAwayBeforeShow(bool foregroundChanged, string windowClass, bool ours, string? clickedClass = null)
    {
        if (ours || IsTaskbarOrOverflow(windowClass)) return null;
        if (clickedClass != null && IsTaskbarOrOverflow(clickedClass)) return $"clicked-away fg={windowClass}";
        return foregroundChanged ? $"foreground-changed fg={windowClass}" : null;
    }
}

/// <summary>
/// Tells a right-click menu from a keyboard one (menu key or Shift+F10 on the
/// icon): only a right click is preceded by the icon's WM_RBUTTONDOWN/UP.
/// Each menu request consumes the record, and the menu's close clears it
/// again (a button-up can arrive while the menu is up), so a right click
/// never makes a later keyboard menu look like a mouse one.
/// </summary>
public sealed class MenuSourceTracker
{
    public const long RightClickMenuMs = 1000;
    private const long None = long.MinValue / 2;
    private long lastRightButton = None;

    public void OnRightButton(long now) => lastRightButton = now;

    /// <summary>Whether the menu requested now came from the keyboard; consumes the right-button record.</summary>
    public bool TakeIsKeyboard(long now)
    {
        bool keyboard = now - lastRightButton > RightClickMenuMs;
        lastRightButton = None;
        return keyboard;
    }

    /// <summary>The menu closed: forget any right-button message that arrived while it was up.</summary>
    public void Clear() => lastRightButton = None;
}

/// <summary>
/// The press before a NIN_SELECT found the pointer on the icon: a mouse click, even when the pointer has moved
/// on by the time the select is handled (<see cref="OpenPolicy.TraySource"/>, #191). Every press replaces the
/// record (Windows 11 sends one for Enter and Space too, with the pointer elsewhere), the next select takes it,
/// and it expires, so an earlier click never makes a keyboard open look like a mouse one.
/// </summary>
public sealed class TrayPressTracker
{
    /// <summary>A click held down this long is still the same click, as for the gate.</summary>
    public const long SelectAfterPressMs = TrayToggleGate.SwallowExpiryMs;
    private const long None = long.MinValue / 2;
    private long pressedOnIconAt = None;

    /// <param name="cursorOnIcon">Null when not looked up (the panel is open) or the icon's place is unknown.</param>
    public void OnPress(long now, bool? cursorOnIcon) => pressedOnIconAt = cursorOnIcon == true ? now : None;

    /// <summary>Whether the select handled now had its press on the icon; consumes the record.</summary>
    public bool TakeOnIcon(long now)
    {
        bool onIcon = now - pressedOnIconAt <= SelectAfterPressMs;
        pressedOnIconAt = None;
        return onIcon;
    }
}

/// <summary>
/// When to try adding the tray icon again. At sign-in Explorer may not take
/// the icon yet; TaskbarCreated also triggers an add, the timer covers a
/// taskbar that was already up but busy.
/// </summary>
public static class TrayRetry
{
    public const int MaxDelayMs = 15000;

    /// <summary>Delay before retry number <paramref name="attempt"/> (1-based): 0.5, 1, 2, 4, 8, then every 15 s.</summary>
    public static TimeSpan Delay(int attempt)
    {
        int step = Math.Clamp(attempt - 1, 0, 5);
        return TimeSpan.FromMilliseconds(Math.Min(MaxDelayMs, 500 << step));
    }
}
