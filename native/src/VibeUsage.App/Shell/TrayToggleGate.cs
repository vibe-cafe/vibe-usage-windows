using System;

namespace VibeUsage.App.Shell;

/// <summary>
/// Decides what a tray click means, as a pure state machine (unit-tested).
///
/// The race it handles: with the panel open, pressing the mouse on the tray
/// icon first activates the taskbar, so the panel loses activation and closes;
/// only then, on mouse-up, does the click (NIN_SELECT) arrive. Taken at face
/// value that click would open the panel again ("closes and pops right back").
///
/// Two signals mark such a click as the one that closed the panel:
/// 1. When the panel auto-closed, the cursor was on the tray icon, or the
///    icon reported a button-down shortly after the auto-close. The next
///    click within <see cref="SwallowExpiryMs"/> is swallowed. This covers a
///    slow press-and-hold, which a pure timer would miss.
/// 2. A taskbar touch can leave the mouse pointer elsewhere. Keep the short
///    grace for a taskbar dismissal. A dismissal to another app allows an
///    immediate fresh tray press.
///
/// A double-click leaves the panel open, as it did in the Tauri app and as a
/// double-click on a notification icon does across Windows. Explorer reports
/// its second press as WM_LBUTTONDBLCLK, and the second click also brings a
/// NIN_SELECT, which a toggle would take as a close. On Windows Server 2025
/// (CI, 2026-12-11) each press comes as WM_LBUTTONDOWN or WM_LBUTTONDBLCLK
/// with its NIN_SELECT a millisecond later and nothing on the release, the
/// taskbar's capture event a millisecond before them; other Explorer versions
/// may send NIN_SELECT on the release, as the race above describes. Whatever
/// order the double-click, its NIN_SELECT and the auto-close the press can
/// cause arrive in, the panel ends open: <see cref="OnDoubleClick"/> opens a
/// closed panel and marks its NIN_SELECT, <see cref="OnSelect"/> keeps the
/// panel open for it, and <see cref="HoldsOpen"/> keeps a press on the icon
/// from closing the panel: within the system's double-click time
/// (<see cref="Win32.GetDoubleClickTime"/>) of the opening press, before
/// Explorer has told which it is, and after the double-click until the next
/// press, as the accessibility events that report the press are queued and
/// can come after everything else.
/// </summary>
public sealed class TrayToggleGate
{
    public const long AutoCloseGraceMs = 300;
    public const long ButtonDownWindowMs = 600;
    public const long SwallowExpiryMs = 1500;
    public const long KeyRepeatMs = 250;

    /// <summary><see cref="KeepOpen"/>: a double-click or its NIN_SELECT with the panel open, or a click just after <see cref="OnEarlyOpen"/>; nothing to do.</summary>
    public enum Decision { Open, Close, Swallow, IgnoreRepeat, KeepOpen }

    private const long Never = long.MinValue / 2;
    private readonly Func<long> doubleClickMs;
    private long _lastAutoClose = Never;
    private long _swallowUntil = Never;
    private long _lastKeySelect = Never;
    private bool _cursorWasOffIcon;
    // Kept across Reset: a double-click spans the open it causes.
    private long _closedPressAt = Never;
    private long _openPressAt = Never;
    private long _doubleClickAt = Never;
    private long _earlyOpenAt = Never;
    private bool _selectPending;

    /// <param name="doubleClickMs">The system's double-click time, read when needed (the user can change it).</param>
    public TrayToggleGate(Func<long>? doubleClickMs = null) => this.doubleClickMs = doubleClickMs ?? (() => 500);

    /// <summary>The panel closed by itself (lost activation, foreground moved).</summary>
    public void OnAutoClose(long now, bool? cursorOnIcon, bool fromTaskbar)
    {
        if (!fromTaskbar) { Reset(); return; }
        _cursorWasOffIcon = cursorOnIcon == false;
        _lastAutoClose = now;
        if (cursorOnIcon == true) _swallowUntil = now + SwallowExpiryMs;
    }

    /// <summary>Explorer can report the icon press before or after auto-close.</summary>
    public void OnButtonDown(long now, bool panelVisible, bool? cursorOnIcon)
    {
        // A new click: a double-click's NIN_SELECT, if any, has passed, and its hold ends.
        _doubleClickAt = Never;
        _selectPending = false;
        if (!panelVisible) _closedPressAt = now;
        if (!panelVisible && _cursorWasOffIcon && cursorOnIcon == true)
            Reset(); // pointer moved onto the icon for a fresh press
        else if (panelVisible || now - _lastAutoClose <= ButtonDownWindowMs)
            _swallowUntil = now + SwallowExpiryMs;
    }

    /// <summary>
    /// The second press of a double-click on the icon (WM_LBUTTONDBLCLK): the panel ends open.
    /// Closed by the first click, or by this press, it opens again; its NIN_SELECT keeps it open.
    /// </summary>
    public Decision OnDoubleClick(long now, bool panelVisible)
    {
        _doubleClickAt = now;
        _selectPending = true;
        if (panelVisible) return Decision.KeepOpen;
        Reset();
        return Decision.Open;
    }

    /// <summary>
    /// The panel would close for a press on the taskbar: keep it open when the press may be a
    /// double-click's second, on the icon (or nowhere known) within the double-click time of the
    /// press that opened it (Explorer's double-click or the click's NIN_SELECT then decides), or
    /// after a double-click until the next press (<see cref="SwallowExpiryMs"/> at most): its own
    /// press can be reported after its NIN_SELECT.
    /// </summary>
    public bool HoldsOpen(long now, bool? cursorOnIcon) =>
        cursorOnIcon != false && (now - _openPressAt <= doubleClickMs() || now - _doubleClickAt <= SwallowExpiryMs);

    /// <summary>
    /// The panel opens for a click made while the app was still starting (<see cref="EarlyOpen"/>), maybe seconds
    /// ago. A user who saw nothing happen may be clicking again just as it comes up: for the double-click time
    /// that is the same click repeated, not a close.
    /// </summary>
    public void OnEarlyOpen(long now) => _openPressAt = _earlyOpenAt = now;

    /// <summary>Right-click menu, explicit open or close: forget pending swallows.</summary>
    public void Reset()
    {
        _cursorWasOffIcon = false;
        _swallowUntil = Never;
        _lastAutoClose = Never;
    }

    public Decision OnSelect(long now, bool panelVisible, bool keyboard)
    {
        if (keyboard)
        {
            // Enter on a focused tray icon can arrive as two NIN_KEYSELECTs.
            if (now - _lastKeySelect < KeyRepeatMs) return Decision.IgnoreRepeat;
            _lastKeySelect = now;
        }
        else if (_selectPending && now - _doubleClickAt <= SwallowExpiryMs)
        {
            // The NIN_SELECT of a double-click's second click.
            _selectPending = false;
            Reset();
            return panelVisible ? Decision.KeepOpen : Decision.Open;
        }

        if (panelVisible)
        {
            Reset();
            return now - _earlyOpenAt <= doubleClickMs() ? Decision.KeepOpen : Decision.Close;
        }

        if (now < _swallowUntil)
        {
            Reset();
            return Decision.Swallow;
        }

        if (now - _lastAutoClose < AutoCloseGraceMs)
        {
            Reset();
            return Decision.Swallow;
        }

        // Windows times a double-click from the first press; Explorer may not report it.
        if (!keyboard) _openPressAt = now - _closedPressAt <= SwallowExpiryMs ? _closedPressAt : now;
        return Decision.Open;
    }
}
