using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using VibeUsage.App.Panel;
using Windows.Graphics;

namespace VibeUsage.App.Shell;

/// <summary>
/// When the panel opens, where, and when it closes. Windows conventions, not
/// the Mac's: the panel sits against the taskbar next to the icon and closes
/// when the user goes elsewhere.
///
/// Opening (<see cref="OpenPolicy"/>): from a tray click the panel is shown
/// without activation (WS_EX_NOACTIVATE), so the window the user was in, or
/// the taskbar, keeps the keyboard and the input method's 中/英 does not flip;
/// there is no Esc then (no global hotkey, decision 4 of #85). Keyboard opens
/// and every start of the exe activate the panel: it has the keyboard and Esc.
///
/// Closing:
/// 1. An activated panel losing activation (<see cref="DismissSignal.Deactivated"/>).
/// 2. While open, an out-of-context EVENT_SYSTEM_FOREGROUND hook (accessibility
///    event, not an input hook) sees another window take the foreground,
///    including our settings window (a tray open never activates the panel,
///    so it gets no deactivation then); removed as soon as the panel hides.
/// 3. After a tray open the taskbar already is the foreground, so a click on
///    an empty part of it changes nothing there. While open, two more
///    out-of-context hooks limited to the taskbar's process (Explorer) watch
///    mouse capture starting and focus moving inside the taskbar.
/// 4. When the panel shows with another program's window in front (Windows
///    refused the foreground on a start, or an open that takes none found it
///    there), a fourth hook watches mouse captures in that program, so clicking
///    back into it still closes the panel. Explorer (the taskbar, the desktop,
///    its folder windows) and our own windows have their own rules; a click
///    that starts no capture there goes unseen.
/// 4a. A tray open with something clicked after the tray in front, as it ends
///    and again as it shows (a click elsewhere just after the icon's, before
///    the hooks, even before the open began), closes then, still cloaked.
/// 5. The click that opened the panel can still land on the taskbar or the
///    「^」 overflow; <see cref="DismissPolicy"/> gives it a short grace.
/// 6. Click race on the icon, and a double-click leaving the panel open: <see cref="TrayToggleGate"/>.
/// </summary>
internal sealed partial class FlyoutController : IDisposable
{
    private readonly PanelWindow panel;
    private readonly TrayIcon tray;
    private readonly LaunchOptions options;
    private readonly TrayToggleGate gate = new(() => Win32.GetDoubleClickTime());
    private readonly TrayPressTracker press = new();
    private readonly Win32.WinEventProc foregroundProc; // must stay referenced: native code calls them
    private readonly Win32.WinEventProc shellProc;
    private readonly Win32.WinEventProc appProc;
    private readonly uint pid = (uint)Environment.ProcessId;
    private DispatcherQueueTimer? warmUpTimer;
    /// <summary>The open's last resort (<see cref="OpeningFrame.FallbackDelay"/>): the panel still cloaked is revealed as it stands.</summary>
    private DispatcherQueueTimer? revealFallback;
    /// <summary>When the open began, for the fallback.</summary>
    private long openedAt;
    /// <summary>A delayed look again of <see cref="openingFrame"/> (one at a time) and what it runs.</summary>
    private DispatcherQueueTimer? lookTimer;
    private Func<Task>? lookAction;
    private IntPtr foregroundHook, captureHook, focusHook, appCaptureHook;
    private bool visible;
    private bool warmingUp;
    private bool relayoutQueued;
    /// <summary>The last open asked for during the warm-up, for its end.</summary>
    private Action? pendingShow;
    private (OpenSource Source, TaskbarEdge Edge, uint Dpi)? pendingReveal;
    private readonly OpeningFrame openingFrame;
    /// <summary>Logs a UI thread that stops answering between an open and the next close (#158).</summary>
    private readonly UiStallWatch stallWatch;
    /// <summary>What the open is doing, for <see cref="stallWatch"/>'s line; read from its thread.</summary>
    private volatile string openPhase = "closed";
    private long shownAt;
    private uint shownAtTick;
    private Win32.POINT? anchor;
    private bool openedFromOverflow;
    /// <summary>The window in front when this open began: for a tray click usually the taskbar or the overflow, but a click elsewhere before the open began (a busy UI thread) leaves that window here.</summary>
    private IntPtr openedWith;
    /// <summary>A tray click's: the class of the root window under it when this open began (the taskbar, the open overflow, another shell's tray); null otherwise, and for a click noted during the start.</summary>
    private string? clickedClass;
    private readonly PanelMotion motion;
    private bool ticking;
    private PanelLayout layout;
    private Box card;
    /// <summary>
    /// Where the panel goes. <paramref name="Wanted"/> is the card's height for all of its
    /// content (physical px), <paramref name="Cap"/> the most the work area gives it; the
    /// card is the smaller of the two.
    /// </summary>
    private readonly record struct PanelLayout(Box Host, Box Card, TaskbarEdge Edge, uint Dpi, bool FarCorner, double Wanted, double Cap);
    /// <summary>
    /// 「› 其余 N 个」 or 「› 详情」 opening or closing. The height the content wants moves
    /// from <paramref name="WantedFrom"/> to the layout's on <see cref="DisclosureSpring"/>,
    /// starting with <paramref name="Velocity"/> (distances per second) when it was already
    /// moving; the card takes that height up to the work area's cap (Mac
    /// <c>PanelHeightAnimator</c>), its far edge moving from <paramref name="From"/>, so it
    /// keeps pace with the box until it meets the edge.
    /// </summary>
    private sealed record DetailResize(DisclosureKind Kind, Box From, bool Expand, double FromOpacity, long Started, double Velocity, double WantedFrom);
    private DetailResize? detailResize;
    private double detailOpacity;
    /// <summary>The spring's seconds at the last frame painted: a turn starts from what is on screen.</summary>
    private double paintedSeconds;

    public Func<IntPtr>? SettingsWindowHandle { get; set; }

    public bool IsVisible => visible;

    /// <summary>A real open (warm-up excluded): reset the panel's navigation, tell the backend.</summary>
    public event Action<OpenSource>? Opening;

    public event Action? Hidden;

    private static long Now => Environment.TickCount64;

    public FlyoutController(PanelWindow panel, TrayIcon tray, LaunchOptions options)
    {
        this.panel = panel;
        this.tray = tray;
        this.options = options;
        motion = new(panel.AnimatePop, panel.SnapPop);
        // A look again on the dispatcher: a card replaced during the wait may never raise another Rendered event.
        openingFrame = new(() => panel.ArrangedOpeningCard, panel.PresentAsync, RevealPanel, LookLater);
        var queue = panel.DispatcherQueue; // captured on the UI thread; TryEnqueue works from any thread
        stallWatch = new(ping => queue.TryEnqueue(DispatcherQueuePriority.Normal, () => ping()), () => openPhase, ShellLog.Write);
        foregroundProc = OnForegroundEvent;
        shellProc = OnShellEvent;
        appProc = OnForegroundAppEvent;

        panel.Activated += OnPanelActivated;
        panel.CloseRequested += reason => Hide(reason);
        panel.ContentHeightChanged += OnContentHeightChanged;
        panel.DetailsToggled += OnDetailsToggled;
        tray.Selected += OnTraySelected;
        tray.DoubleClicked += OnTrayDoubleClicked;
        tray.LeftButtonDown += OnTrayPressed;
    }

    /// <summary>
    /// Shows the window once while cloaked (invisible), so XAML builds and lays
    /// out the content before the first real open and the first click doesn't
    /// flash an empty frame. No backend reads here.
    ///
    /// With <paramref name="openAfterwards"/> (a start by the user) the cloaked
    /// window is shown activated: Windows lets a process the user just started
    /// take the foreground with its first window, and showing a window without
    /// activation first would use that up. Once laid out it is placed and
    /// uncloaked as the <see cref="OpenSource.Startup"/> open. With --autostart
    /// it is shown without activation and hidden again.
    /// </summary>
    public void WarmUp(bool openAfterwards)
    {
        warmingUp = true;
        Win32.SetDwmInt(panel.Hwnd, Win32.DWMWA_CLOAK, 1);
        Place(ComputeLayout(null));
        panel.AppWindow.Show(openAfterwards);
        bool granted = openAfterwards && Win32.SetForegroundWindow(panel.Hwnd);
        warmUpTimer = panel.DispatcherQueue.CreateTimer();
        warmUpTimer.Interval = TimeSpan.FromMilliseconds(300);
        warmUpTimer.IsRepeating = false;
        warmUpTimer.Tick += (_, _) =>
        {
            warmUpTimer?.Stop();
            warmingUp = false;
            ShellLog.Write($"warm-up done contentDip={panel.MeasureDesiredHeightDip()} startupForeground={granted}");
            if (openAfterwards)
            {
                Show(null, OpenSource.Startup, alreadyShown: true);
            }
            else
            {
                panel.AppWindow.Hide();
                Win32.SetDwmInt(panel.Hwnd, Win32.DWMWA_CLOAK, 0);
            }
            if (pendingShow is { } show)
            {
                pendingShow = null;
                show();
            }
        };
        warmUpTimer.Start();
    }

    // -- tray events ----------------------------------------------------------------------

    private void OnTraySelected(Win32.POINT at, bool keySelect)
    {
        // CI: the UI thread busy when the tray's click comes, so a click elsewhere lands before the open (tray-smoke B4),
        // or the pointer has left the icon (B6).
        if (options.TraySelectDelayMs > 0) System.Threading.Thread.Sleep(options.TraySelectDelayMs);
        // The gate goes by the message alone. Who opens is looked up now, before anything slow: the pointer moves on.
        var decision = gate.OnSelect(Now, visible, keySelect);
        bool pressedOnIcon = press.TakeOnIcon(Now);
        bool? cursorSuppressed = Win32.CursorSuppressed;
        Win32.RECT? icon = null;
        bool? cursorOnIcon = keySelect || pressedOnIcon || decision != TrayToggleGate.Decision.Open ? null : CursorOnIcon("select", at, out icon);
        bool? anchorAtCentre = null;
        int? tolerance = null;
        if (icon is Win32.RECT r)
        {
            var box = ToBox(r);
            var centre = new Win32.POINT((int)box.Cx, (int)box.Cy);
            double scale = Win32.DpiOfMonitor(Win32.MonitorFromPoint(centre, Win32.MONITOR_DEFAULTTONEAREST)) / 96.0; // 1 when unknown
            anchorAtCentre = OpenPolicy.AnchorAtCentre(at.X, at.Y, box, scale);
            tolerance = OpenPolicy.CentreTolerancePx(scale);
        }
        string front = Win32.ClassName(Win32.GetForegroundWindow());
        var source = OpenPolicy.TraySource(keySelect, pressedOnIcon, cursorOnIcon, anchorAtCentre, cursorSuppressed, front);
        ShellLog.Write($"tray select keyboard={source == OpenSource.TrayKeyboard} message={(keySelect ? "NIN_KEYSELECT" : "NIN_SELECT")} " +
                       $"pressedOnIcon={pressedOnIcon} cursorOnIcon={cursorOnIcon} anchorAtCentre={anchorAtCentre} " +
                       $"cursorSuppressed={cursorSuppressed} fg={front} anchor={at} icon={icon} tolerance={tolerance} visible={visible} -> {decision}");
        switch (decision)
        {
            case TrayToggleGate.Decision.Open:
                Show(at, source);
                break;
            case TrayToggleGate.Decision.Close:
                Hide("tray-click");
                break;
        }
    }

    private void OnTrayPressed()
    {
        // CI: the UI thread already busy when the click comes, so its press is handled late too (tray-smoke B7).
        if (options.TrayPressDelayMs > 0) System.Threading.Thread.Sleep(options.TrayPressDelayMs);
        // The pointer is looked up before the log line: a slow disk must not give it time to leave the icon.
        long now = Now;
        bool open = visible;
        bool? cursorOnIcon = open ? null : CursorOnIcon("press");
        press.OnPress(Now, cursorOnIcon);
        ShellLog.Write($"tray press visible={open} cursorOnIcon={cursorOnIcon}");
        gate.OnButtonDown(now, open, cursorOnIcon);
    }

    /// <summary>A double-click's second press: the panel ends open (<see cref="TrayToggleGate.OnDoubleClick"/>).</summary>
    private void OnTrayDoubleClicked(Win32.POINT at)
    {
        var decision = gate.OnDoubleClick(Now, visible);
        ShellLog.Write($"tray double-click anchor={at} visible={visible} -> {decision}");
        if (decision == TrayToggleGate.Decision.Open) Show(at, OpenSource.TrayMouse);
    }

    /// <summary>Right-click: the panel closes and the menu opens, like system flyouts. An open still waiting for the warm-up is dropped too.</summary>
    public void PrepareForMenu()
    {
        pendingShow = null;
        Hide("context-menu");
        gate.Reset();
    }

    public static TaskbarEdge EdgeAt(Win32.POINT at)
    {
        var mon = Win32.MonitorFromPoint(at, Win32.MONITOR_DEFAULTTONEAREST);
        if (!Win32.TryMonitorInfo(mon, out var mi)) return TaskbarEdge.Bottom;
        return PanelPlacement.EdgeOf(ToBox(mi.rcMonitor), ToBox(mi.rcWork), new Box(at.X - 8, at.Y - 8, 16, 16)).Edge;
    }

    // -- show / hide ----------------------------------------------------------------------

    /// <param name="alreadyShown">The startup warm-up already showed (cloaked) and activated the window.</param>
    /// <param name="early">From <see cref="ShowEarly"/>.</param>
    public void Show(Win32.POINT? at, OpenSource source, bool alreadyShown = false, bool early = false)
    {
        if (warmingUp)
        {
            pendingShow = () => Show(at, source);
            return;
        }
        bool activate = OpenPolicy.Activates(source);
        panel.SetFocusVisuals(OpenPolicy.ShowsFocusRing(source));
        if (visible)
        {
            if (activate && pendingReveal is { } pending)
                pendingReveal = (source, pending.Edge, pending.Dpi);
            else if (activate)
                Activate(source);
            return;
        }

        gate.Reset();
        stallWatch.Start();
        try
        {
            Open(at, source, alreadyShown, activate, early);
        }
        catch
        {
            // The exception goes on as before; only the stall watch this open started stops.
            if (!visible)
            {
                stallWatch.Stop();
                openPhase = "closed";
            }
            throw;
        }
    }

    /// <summary>
    /// What was asked while the app was starting: the panel opens for it at the end of the warm-up, unless a
    /// start by the user has opened it already or the user has gone elsewhere since (<see cref="EarlyOpen.WentElsewhere"/>).
    /// </summary>
    public void ShowEarly(EarlyOpen early)
    {
        if (warmingUp)
        {
            pendingShow = () => ShowEarly(early);
            return;
        }
        var fg = Win32.GetForegroundWindow();
        string cls = Win32.ClassName(fg);
        string? elsewhere = visible ? null
            : early.WentElsewhere(fg, cls, fg == panel.Hwnd || IsOwnTransient(fg), Win32.IsWindowVisible(early.Foreground));
        string outcome = visible ? "finds the panel already open" : elsewhere == null ? "opens now" : "dropped, " + elsewhere;
        ShellLog.Write($"early open {outcome}: source={early.Source} asked {Now - early.At}ms ago, fg={cls}");
        if (elsewhere != null) return;
        if (early.Source == OpenSource.TrayMouse) gate.OnEarlyOpen(Now);
        Show(early.Anchor, early.Source, early: true);
    }

    /// <summary><see cref="Show"/> past its early returns, with the stall watch running.</summary>
    /// <param name="early">The click came during the start, and what is in front was judged by it just now (<see cref="ShowEarly"/>): only a change from here on counts.</param>
    private void Open(Win32.POINT? at, OpenSource source, bool alreadyShown, bool activate, bool early)
    {
        if (motion.Closing)
        {
            // The HWND and its arranged content are still on the desktop. Reverse
            // in place, without hiding, rebuilding or crossing another reveal fence.
            openPhase = "open";
            BeginVisible();
            motion.Play(true, Win32.AnimationsEnabled);
            if (activate) Activate(source);
            ShellLog.Write($"show source={source} reversed close");
            return;
        }

        openedWith = Win32.GetForegroundWindow();
        clickedClass = null;
        if (!early && source == OpenSource.TrayMouse && at is Win32.POINT click
            && Win32.GetAncestor(Win32.WindowFromPoint(click), Win32.GA_ROOT) is var clickedRoot && clickedRoot != IntPtr.Zero)
            clickedClass = Win32.ClassName(clickedRoot);
        // Each step's time on the UI thread, logged when one or all of them are slow (#158).
        var steps = new StepTimes(step => openPhase = "open step " + step);
        steps.Begin("overflow");
        anchor = at;
        openedFromOverflow = source is OpenSource.TrayMouse or OpenSource.TrayKeyboard && IconInOverflow(at);
        steps.Begin("opening");
        Opening?.Invoke(source);
        steps.Begin("prepare");
        panel.PrepareForOpen();
        steps.Begin("layout");
        var target = ComputeLayout(at);
        steps.Begin("place");
        Place(target);
        steps.Begin("dpi");
        uint windowDpi = Win32.GetDpiForWindow(panel.Hwnd);
        if (windowDpi != target.Dpi)
        {
            // Moved onto a monitor with another scale: WinUI rescales the window
            // on WM_DPICHANGED; put back the size computed for this monitor.
            ShellLog.Write($"dpi changed on move {windowDpi} -> {target.Dpi}, placing again");
            steps.Begin("relayout");
            target = ComputeLayout(at);
            Place(target);
        }

        // PrepareForOpen rebuilt the XAML children. Show the HWND so WinUI
        // can render them while the desktop still shows the window below.
        steps.Begin("cloak");
        if (!alreadyShown) Win32.SetDwmInt(panel.Hwnd, Win32.DWMWA_CLOAK, 1);
        steps.Begin("prime");
        panel.PrimePop(Win32.AnimationsEnabled);
        steps.Begin("hooks");
        BeginVisible();
        steps.Begin("reveal-setup");
        pendingReveal = (source, target.Edge, target.Dpi);
        CompositionTarget.Rendered += OnRendered;
        StartRevealFallback();
        steps.Begin("window-show");
        if (!alreadyShown) panel.AppWindow.Show(activate);
        steps.End();
        openPhase = "first frame";
        if (steps.Slow)
            ShellLog.Write($"open steps slow: totalMs={steps.TotalMs:F0} {steps} source={source} alreadyShown={alreadyShown}");
        if (source == OpenSource.TrayMouse) CloseIfClickedAway();
    }

    /// <summary>
    /// The user clicked elsewhere before the panel could show. The hooks only see what comes after them
    /// (InstallHooks, during the open), so a click before them, during the open's first steps or even
    /// before the open began (a busy UI thread), would leave the panel up over that window with no
    /// foreground change left to close it; it closes now, still cloaked, so it never shows. It is looked
    /// at again as the panel is about to show (<see cref="RevealPanel"/>). The taskbar or the overflow in
    /// front, and another shell's tray in front since the open began, stay fine however long the open took
    /// (<see cref="DismissPolicy.ClickedAwayBeforeShow"/>).
    /// </summary>
    private void CloseIfClickedAway()
    {
        if (!visible || options.Pin || ClickedAwayReason(out string cls) is not string reason) return;
        CloseClickedAway(reason, cls, "");
    }

    /// <summary>Logs which way the click away was told (Explorer's tray clicked, or the foreground changed), then closes still cloaked.</summary>
    private void CloseClickedAway(string reason, string cls, string when)
    {
        ShellLog.Write(reason.StartsWith("clicked-away", StringComparison.Ordinal)
            ? $"{cls} in front, not the {clickedClass} clicked, before the panel showed{when}"
            : $"foreground went to {cls} before the panel showed{when}");
        Hide(reason, cls);
    }

    /// <summary>
    /// <see cref="DismissPolicy.ClickedAwayBeforeShow"/> for this tray open, now. The window under the
    /// click is taken as the open began (<see cref="clickedClass"/>), while the taskbar or the overflow
    /// is still in place: looked up later, a click back into the window behind the overflow would find
    /// that window there, the overflow gone. Explorer's tray clicked, a click elsewhere before the open
    /// even began (the UI thread busy when the tray's click arrived) leaves that window in front from the
    /// start and unchanged since (#183's 35 ms try on CI), and still closes.
    /// </summary>
    private string? ClickedAwayReason(out string cls)
    {
        cls = "";
        var fg = Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero) return null;
        cls = Win32.ClassName(fg);
        return DismissPolicy.ClickedAwayBeforeShow(fg != openedWith, cls, fg == panel.Hwnd || IsOwnTransient(fg), clickedClass);
    }

    /// <summary>
    /// The first frame waits on XAML's Rendered events (<see cref="OpeningFrame"/>). Should none
    /// bring a presented card (a still panel raises none), the panel must not stay invisible
    /// while it counts as open. From <see cref="OpeningFrame.FallbackFirst"/> after the open the
    /// fallback looks at the open (<see cref="OpeningFrame.FallbackDelay"/>): a slow first layout
    /// and a young wait are given time, up to <see cref="OpeningFrame.FallbackCap"/>; a wait that
    /// ended without a reveal, or the cap, reveals the panel as it stands.
    /// </summary>
    private void StartRevealFallback()
    {
        openedAt = Stopwatch.GetTimestamp();
        if (revealFallback == null)
        {
            revealFallback = panel.DispatcherQueue.CreateTimer();
            revealFallback.IsRepeating = false;
            revealFallback.Tick += (_, _) =>
            {
                revealFallback?.Stop();
                if (pendingReveal == null) return;
                var sinceOpen = Stopwatch.GetElapsedTime(openedAt);
                double waited = openingFrame.ElapsedMs;
                int attempts = openingFrame.Attempts;
                bool waiting = openingFrame.Waiting;
                if (OpeningFrame.FallbackDelay(sinceOpen, attempts, waiting, waited) is { } delay)
                {
                    revealFallback!.Interval = delay;
                    revealFallback.Start();
                    return;
                }
                string why = sinceOpen >= OpeningFrame.FallbackCap ? "the cap"
                    : waiting ? "a wait past its 300 ms" : "a wait that ended without a reveal";
                ShellLog.Write($"reveal fallback: {why}, {sinceOpen.TotalMilliseconds:F0} ms after the open " +
                               $"(attempts={attempts} waiting={waiting} waitedMs={waited:F0}) {panel.OpeningCardState()}");
                RevealPanel(waited, attempts, true, RevealCause.Fallback);
            };
        }
        revealFallback.Stop();
        revealFallback.Interval = OpeningFrame.FallbackFirst;
        revealFallback.Start();
    }

    /// <summary><see cref="OpeningFrame"/>'s look again: the dispatcher's next low-priority turn, or a one-shot timer.</summary>
    private void LookLater(Func<Task> look, TimeSpan delay)
    {
        if (delay <= TimeSpan.Zero)
        {
            panel.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, async () => await look());
            return;
        }
        if (lookTimer == null)
        {
            lookTimer = panel.DispatcherQueue.CreateTimer();
            lookTimer.IsRepeating = false;
            lookTimer.Tick += async (_, _) =>
            {
                lookTimer?.Stop();
                if (lookAction is { } run)
                {
                    lookAction = null;
                    await run();
                }
            };
        }
        lookAction = look;
        lookTimer.Interval = delay;
        lookTimer.Stop();
        lookTimer.Start();
    }

    private void BeginVisible()
    {
        visible = true;
        panel.EnableCard(true);
        shownAt = Now;
        shownAtTick = unchecked((uint)Environment.TickCount);
        InstallHooks();
    }

    private async void OnRendered(object? sender, RenderedEventArgs args) => await openingFrame.RenderedAsync();

    private void RevealPanel(double presentWaitMs, int presentAttempts, bool timedOut, RevealCause cause)
    {
        if (pendingReveal is not { } pending) return;
        // The same look as at the end of the open, now that it shows: a tray open revealed with something
        // clicked after the tray in front closes still cloaked rather than showing over it.
        if (pending.Source == OpenSource.TrayMouse && !options.Pin && ClickedAwayReason(out string awayClass) is string away)
        {
            CloseClickedAway(away, awayClass, " (at the reveal)");
            return;
        }
        CancelPendingReveal();
        openPhase = "open";
        bool animations = Win32.AnimationsEnabled;
        motion.Play(true, animations);
        Win32.SetDwmInt(panel.Hwnd, Win32.DWMWA_CLOAK, 0);
        var (source, edge, dpi) = pending;
        bool activate = OpenPolicy.Activates(source);
        bool granted = activate && (Win32.GetForegroundWindow() == panel.Hwnd || Win32.SetForegroundWindow(panel.Hwnd));
        if (activate) panel.FocusFirst(OpenPolicy.ShowsFocusRing(source));

        var fg = Win32.GetForegroundWindow();
        // Another program in front of a panel that is not (Windows refused it the foreground on a start, or
        // the open does not take it): going back to that window changes no foreground, so watch its presses.
        if (fg != panel.Hwnd) WatchForegroundApp(fg);
        var actual = card;
        ShellLog.Write($"show source={source} anchor={(anchor?.ToString() ?? "none")} overflow={openedFromOverflow} " +
                       $"edge={edge} dpi={dpi} contentDip={panel.MeasureDesiredHeightDip()} rect={actual} " +
                       $"activate={(activate ? granted.ToString() : "no")} isForeground={fg == panel.Hwnd} fg={Win32.ClassName(fg)} " +
                       $"presentWaitMs={presentWaitMs:F1} presentAttempts={presentAttempts} animations={animations} revealBy={cause.ToString().ToLowerInvariant()}" +
                       (timedOut ? " reveal=timeout" : ""));
        WriteRectFile();

        // A mixed-DPI move can deliver WM_DPICHANGED after Show; check once more.
        panel.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!visible) return;
            Relayout();
        });
    }

    private void CancelPendingReveal()
    {
        revealFallback?.Stop();
        lookTimer?.Stop();
        lookAction = null;
        if (pendingReveal == null) return;
        CompositionTarget.Rendered -= OnRendered;
        openingFrame.Cancel();
        pendingReveal = null;
    }

    /// <summary>Already open and asked again by a start of the exe: give it the keyboard.</summary>
    private void Activate(OpenSource source)
    {
        bool granted = Win32.SetForegroundWindow(panel.Hwnd);
        panel.FocusFirst(OpenPolicy.ShowsFocusRing(source));
        ShellLog.Write($"show source={source} already open, activate={granted}");
    }

    public void Hide(string reason, string? autoCloseWindow = null)
    {
        if (!visible) return;
        bool? cursorOnIcon = autoCloseWindow != null ? CursorOnIcon("auto-close") : false;
        if (!visible) return; // the icon query waits on Explorer, and another close can run meanwhile
        bool fromTaskbar = autoCloseWindow != null && DismissPolicy.IsTaskbarOrOverflow(autoCloseWindow);
        if (fromTaskbar && gate.HoldsOpen(Now, cursorOnIcon))
        {
            // Maybe a double-click's second press, or one reported late after a double-click.
            ShellLog.Write($"{reason} {Now - shownAt}ms after opening, a press on the icon held for a double-click: staying open");
            return;
        }
        visible = false;
        stallWatch.Stop();
        openPhase = "closed";
        bool cloaked = pendingReveal != null;
        CancelPendingReveal();
        RemoveHooks();
        if (autoCloseWindow != null) gate.OnAutoClose(Now, cursorOnIcon, fromTaskbar);
        else gate.Reset();
        bool animate = !cloaked && Win32.AnimationsEnabled;
        ShellLog.Write($"hide reason={reason} auto={autoCloseWindow != null} cursorOnIcon={cursorOnIcon} openFor={Now - shownAt}ms animations={animate}");
        panel.EnableCard(false);
        motion.Play(false, animate, () =>
        {
            panel.AppWindow.Hide();
            EndResize();
            panel.FinishDisclosure();
            Hidden?.Invoke();
        });
    }

    // -- closing rules --------------------------------------------------------------------

    private void OnPanelActivated(object sender, WindowActivatedEventArgs e)
    {
        if (warmingUp) return;
        var state = e.WindowActivationState;
        ShellLog.Write($"activation {state} visible={visible}");
        if (state != WindowActivationState.Deactivated || !visible || options.Pin) return;
        // Look at the new foreground window once the switch has settled.
        panel.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, EvaluateDeactivation);
    }

    private void EvaluateDeactivation()
    {
        if (!visible) return;
        var fg = Win32.GetForegroundWindow();
        if (fg == panel.Hwnd) return;
        string cls = Win32.ClassName(fg);
        var reason = DismissPolicy.HideReason(DismissSignal.Deactivated, cls, Now - shownAt, IsOwnTransient(fg), openedFromOverflow);
        if (reason == null) ShellLog.Write($"deactivated to {cls} {Now - shownAt}ms after opening, staying open");
        else Hide(reason, cls);
    }

    private void OnForegroundEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint eventTime)
    {
        try
        {
            if (!visible || options.Pin || hwnd == panel.Hwnd) return;
            if (unchecked((int)(eventTime - shownAtTick)) < 0) return; // happened before this open
            string cls = Win32.ClassName(hwnd);
            // Our own windows count too (the settings window clicked while the panel is up);
            // only the panel's own popups don't.
            var reason = DismissPolicy.HideReason(DismissSignal.ForegroundChanged, cls, Now - shownAt, IsOwnTransient(hwnd), openedFromOverflow);
            if (reason == null) ShellLog.Write($"foreground -> {cls} {Now - shownAt}ms after opening, staying open");
            else Hide(reason, cls);
        }
        catch (Exception ex)
        {
            ShellLog.Write("foreground hook error " + ex.Message);
        }
    }

    private void OnShellEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint eventTime)
    {
        try
        {
            if (!visible || options.Pin || hwnd == IntPtr.Zero) return;
            if (unchecked((int)(eventTime - shownAtTick)) < 0) return;
            string rootClass = Win32.ClassName(Win32.GetAncestor(hwnd, Win32.GA_ROOT));
            string kind = eventType == Win32.EVENT_SYSTEM_CAPTURESTART ? "capture" : "focus";
            var reason = DismissPolicy.HideReason(DismissSignal.TaskbarPressed, rootClass, Now - shownAt, false, openedFromOverflow);
            ShellLog.Write($"shell {kind} root={rootClass} window={Win32.ClassName(hwnd)} {Now - shownAt}ms -> {reason ?? "stay"}");
            if (reason != null) Hide(reason, rootClass);
        }
        catch (Exception ex)
        {
            ShellLog.Write("shell hook error " + ex.Message);
        }
    }

    /// <summary>
    /// Another program's window stays in front of the shown panel: Windows refused the foreground
    /// on a start (logged as activate=False), or an open that does not take it found that window in
    /// front. Going back to it changes no foreground. Watch mouse captures in that program while the
    /// panel is up (out of context, removed on hide); most clicks in a window start one. The taskbar
    /// and the 「^」 overflow (Explorer) and our own windows have their own rules.
    /// </summary>
    private void WatchForegroundApp(IntPtr foreground)
    {
        uint owner = foreground == IntPtr.Zero ? 0 : Win32.ProcessOf(foreground);
        var taskbar = Win32.FindWindowW("Shell_TrayWnd", null);
        if (owner == 0 || owner == pid || (taskbar != IntPtr.Zero && owner == Win32.ProcessOf(taskbar)) || appCaptureHook != IntPtr.Zero) return;
        appCaptureHook = Win32.SetWinEventHook(Win32.EVENT_SYSTEM_CAPTURESTART, Win32.EVENT_SYSTEM_CAPTURESTART, IntPtr.Zero,
            appProc, owner, 0, Win32.WINEVENT_OUTOFCONTEXT);
        ShellLog.Write($"another program in front of the panel: watching presses in {Win32.ClassName(foreground)} hook={appCaptureHook != IntPtr.Zero}");
    }

    private void OnForegroundAppEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint eventTime)
    {
        try
        {
            if (!visible || options.Pin || hwnd == IntPtr.Zero) return;
            if (unchecked((int)(eventTime - shownAtTick)) < 0) return;
            string rootClass = Win32.ClassName(Win32.GetAncestor(hwnd, Win32.GA_ROOT));
            var reason = DismissPolicy.HideReason(DismissSignal.ForegroundAppPressed, rootClass, Now - shownAt, false, openedFromOverflow);
            if (reason != null) Hide(reason, rootClass);
        }
        catch (Exception ex)
        {
            ShellLog.Write("app hook error " + ex.Message);
        }
    }

    /// <summary>Our own popups (list, menu, tooltip) may take activation; that isn't "clicking away".</summary>
    private bool IsOwnTransient(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || Win32.ProcessOf(hwnd) != pid) return false;
        return hwnd != tray.Hwnd && hwnd != (SettingsWindowHandle?.Invoke() ?? IntPtr.Zero);
    }

    private void InstallHooks()
    {
        if (foregroundHook == IntPtr.Zero)
        {
            foregroundHook = Win32.SetWinEventHook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
                foregroundProc, 0, 0, Win32.WINEVENT_OUTOFCONTEXT);
            if (foregroundHook == IntPtr.Zero) ShellLog.Write("foreground hook unavailable");
        }
        var taskbar = Win32.FindWindowW("Shell_TrayWnd", null);
        uint explorer = taskbar == IntPtr.Zero ? 0 : Win32.ProcessOf(taskbar);
        if (explorer == 0)
        {
            ShellLog.Write("taskbar not found, taskbar clicks not watched");
            return;
        }
        if (captureHook == IntPtr.Zero)
            captureHook = Win32.SetWinEventHook(Win32.EVENT_SYSTEM_CAPTURESTART, Win32.EVENT_SYSTEM_CAPTURESTART, IntPtr.Zero,
                shellProc, explorer, 0, Win32.WINEVENT_OUTOFCONTEXT);
        if (focusHook == IntPtr.Zero)
            focusHook = Win32.SetWinEventHook(Win32.EVENT_OBJECT_FOCUS, Win32.EVENT_OBJECT_FOCUS, IntPtr.Zero,
                shellProc, explorer, 0, Win32.WINEVENT_OUTOFCONTEXT);
        if (captureHook == IntPtr.Zero || focusHook == IntPtr.Zero)
            ShellLog.Write($"taskbar hooks capture={captureHook != IntPtr.Zero} focus={focusHook != IntPtr.Zero}");
    }

    private void RemoveHooks()
    {
        foreach (var hook in new[] { foregroundHook, captureHook, focusHook, appCaptureHook })
            if (hook != IntPtr.Zero) Win32.UnhookWinEvent(hook);
        foregroundHook = captureHook = focusHook = appCaptureHook = IntPtr.Zero;
    }

    private bool? CursorOnIcon(string caller) => CursorOnIcon(caller, null, out _);

    /// <param name="anchor">The anchor a tray message carried: a rectangle elsewhere is the 「^」 button's (the overflow has closed), not the icon's.</param>
    /// <param name="icon">The rectangle Windows gave, wherever it is.</param>
    private bool? CursorOnIcon(string caller, Win32.POINT? anchor, out Win32.RECT? icon)
    {
        icon = null;
        if (!Win32.GetCursorPos(out var p)) return null;
        icon = tray.TryGetIconRect(caller);
        if (icon is not Win32.RECT r) return null;
        if (anchor is Win32.POINT a && !r.Contains(a)) return null;
        return p.X >= r.Left - 2 && p.X < r.Right + 2 && p.Y >= r.Top - 2 && p.Y < r.Bottom + 2;
    }

    /// <summary>The click came from the 「^」 overflow when it is not on the taskbar itself.</summary>
    private static bool IconInOverflow(Win32.POINT? at)
    {
        if (at is not Win32.POINT a) return false;
        var taskbar = Win32.FindWindowW("Shell_TrayWnd", null);
        return taskbar != IntPtr.Zero && Win32.GetWindowRect(taskbar, out var r) && !r.Contains(a);
    }

    // -- placement --------------------------------------------------------------------------

    private void OnContentHeightChanged()
    {
        if (!visible || relayoutQueued) return;
        relayoutQueued = true;
        panel.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            relayoutQueued = false;
            if (!visible) return;
            Relayout();
        });
    }

    private void Relayout()
    {
        Place(ComputeLayout(anchor));
        if (detailResize == null) WriteRectFile();
    }

    private void OnDetailsToggled(DisclosureKind kind, bool expand)
    {
        if (!visible)
        {
            panel.FinishDisclosure();
            return;
        }
        // Still, the same one turning back, or another one taking over (DisclosureSpring.Begin), all
        // as of the last frame painted: the box's height, the card's and their speed on screen.
        DisclosureMotion? moving = detailResize is { } m
            ? new(m.Kind, m.WantedFrom, Target(m.Kind), m.Velocity, paintedSeconds, detailOpacity)
            : null;
        var (wanted, speed, fromOpacity) = DisclosureSpring.Begin(kind, expand, Target(kind), card.H, moving);
        // Set before the new layout, so placing it keeps the card where it is on screen.
        detailResize = new(kind, card, expand, fromOpacity, Stopwatch.GetTimestamp(), 0, wanted);
        paintedSeconds = 0;
        Place(ComputeLayout(anchor));
        detailResize = detailResize with { Velocity = DisclosureSpring.Normalized(speed, wanted, Target(kind)) };
        if (!ticking)
        {
            ticking = true;
            CompositionTarget.Rendering += OnAnimationFrame;
        }
        UpdateDetails();
    }

    private void OnAnimationFrame(object? sender, object args) => UpdateDetails();

    private void UpdateDetails()
    {
        if (detailResize is not { } resize || panel.DetailFramePending) return;
        double elapsed = Stopwatch.GetElapsedTime(resize.Started).TotalSeconds / options.PanelMotionTimeScale;
        bool animations = Win32.AnimationsEnabled;
        double t = DisclosureSpring.Progress(elapsed, resize.Velocity, animations);
        var end = layout.Card;
        // The card follows the disclosure's target height up to the cap (Target); its share of
        // the way places both edges.
        double share = DisclosureSpring.CardShare(resize.From.H, end.H, resize.WantedFrom, Target(resize.Kind), layout.Cap, t);
        // Interpolate edges in physical pixels so rounding preserves the anchored edge.
        double y = Math.Max(layout.Host.Y, Math.Round(PanelMotion.Lerp(resize.From.Y, end.Y, share)));
        double bottom = Math.Min(layout.Host.Bottom, Math.Round(PanelMotion.Lerp(resize.From.Bottom, end.Bottom, share)));
        SetCard(new(end.X, y, end.W, bottom - y));
        detailOpacity = PanelMotion.Lerp(resize.FromOpacity, resize.Expand ? 1 : 0, Math.Clamp(t, 0, 1));
        panel.PaintDisclosure(detailOpacity, t, share);
        paintedSeconds = elapsed;
        if (DisclosureSpring.Settled(elapsed, animations) && !panel.DetailFramePending)
        {
            EndResize();
            panel.FinishDisclosure();
            WriteRectFile();
        }
    }

    /// <summary>
    /// The height a disclosure moves the card toward, on the spring. 「› 其余 N 个」 grows
    /// mid-card: its content's whole height, the card taking it up to the cap
    /// (<see cref="DisclosureSpring.CardShare"/>), so what is under the box stays put.
    /// 「› 详情」's box is laid out whole at the card's foot and revealed as the card grows,
    /// with nothing under it to slide: the card's own capped end, eased over the whole
    /// spring, which a cap close above would otherwise reach in a frame.
    /// </summary>
    private double Target(DisclosureKind kind) => kind == DisclosureKind.Fold ? layout.Wanted : layout.Card.H;

    private void EndResize()
    {
        detailResize = null;
        if (ticking) CompositionTarget.Rendering -= OnAnimationFrame;
        ticking = false;
    }

    private void SetCard(Box next)
    {
        card = next;
        panel.PlaceCard(card, layout.Host, layout.Dpi / 96.0, layout.Edge, layout.FarCorner, detailResize != null);
    }

    private void Place(PanelLayout next)
    {
        var host = next.Host;
        if (!Win32.GetWindowRect(panel.Hwnd, out var actual) || ToBox(actual) != host)
            panel.AppWindow.MoveAndResize(new RectInt32((int)host.X, (int)host.Y, (int)host.W, (int)host.H));
        layout = next;
        SetCard(detailResize == null ? next.Card : card);
    }

    private PanelLayout ComputeLayout(Win32.POINT? at)
    {
        var iconRect = tray.TryGetIconRect("layout");
        Box? icon = null;
        if (at is Win32.POINT a)
            icon = iconRect is Win32.RECT r && r.Contains(a) ? ToBox(r) : new Box(a.X - 8, a.Y - 8, 16, 16);
        else if (iconRect is Win32.RECT r2)
            icon = ToBox(r2);

        IntPtr monitor = icon is Box b
            ? Win32.MonitorFromPoint(new Win32.POINT((int)b.Cx, (int)b.Cy), Win32.MONITOR_DEFAULTTONEAREST)
            : Win32.MonitorFromPoint(new Win32.POINT(0, 0), Win32.MONITOR_DEFAULTTOPRIMARY);
        if (!Win32.TryMonitorInfo(monitor, out var mi))
        {
            mi.rcMonitor = new Win32.RECT { Right = 1920, Bottom = 1080 };
            mi.rcWork = new Win32.RECT { Right = 1920, Bottom = 1032 };
        }

        uint dpi = Win32.DpiOfMonitor(monitor);
        double scale = dpi / 96.0;
        var work = ToBox(mi.rcWork);
        var monitorBox = ToBox(mi.rcMonitor);
        if (options.ScreenTopDip > 0)
        {
            // CI: the screen starts this much lower (a panel with little room left to grow).
            double cut = Math.Round(options.ScreenTopDip * scale);
            work = new(work.X, work.Y + cut, work.W, work.H - cut);
            monitorBox = new(monitorBox.X, monitorBox.Y + cut, monitorBox.W, monitorBox.H - cut);
        }
        double w = Math.Round(PanelWindow.WidthDip * scale);
        double desired = panel.MeasureDesiredHeightDip();
        if (desired < 100) desired = 600; // not laid out yet (warm-up)
        var edge = PanelPlacement.EdgeOf(monitorBox, work, icon).Edge;
        double h = PanelPlacement.Height(desired, scale, 0, work.H, edge);
        double cap = PanelPlacement.Height(double.PositiveInfinity, scale, 0, work.H, edge);
        var p = PanelPlacement.Place(monitorBox, work, icon, w, h, scale);
        var target = new Box(Math.Round(p.X), Math.Round(p.Y), w, h);
        double pad = Math.Ceiling(10 * scale);
        double left = Math.Max(work.X, target.X - pad);
        var host = new Box(left, work.Y, Math.Min(work.Right, target.Right + pad) - left, work.H);
        bool far = p.Edge is TaskbarEdge.Top or TaskbarEdge.Bottom
            ? (icon?.Cx ?? work.Right) >= target.Cx : (icon?.Cy ?? work.Bottom) >= target.Cy;
        return new(host, target, p.Edge, dpi, far, Math.Ceiling(desired * scale), cap);
    }

    private static Box ToBox(Win32.RECT r) => new(r.Left, r.Top, r.Width, r.Height);

    private void WriteRectFile()
    {
        if (options.RectFile is not { Length: > 0 } file) return;
        string text = $"{(long)panel.Hwnd} {(int)card.X} {(int)card.Y} {(int)card.W} {(int)card.H}";
        ShellLog.Files.Post("panel rect file", () =>
        {
            try
            {
                File.WriteAllText(file, text);
            }
            catch (Exception ex)
            {
                ShellLog.Write("rect file: " + ex.Message);
            }
        });
    }

    public void Dispose()
    {
        visible = false;
        stallWatch.Dispose();
        warmUpTimer?.Stop();
        EndResize();
        motion.Cancel();
        CancelPendingReveal();
        RemoveHooks();
        // Quit can block in backend teardown, including during an unfinished close.
        panel.AppWindow.Hide();
        Hidden?.Invoke();
    }
}
