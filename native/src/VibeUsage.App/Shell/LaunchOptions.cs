using System;
using System.Collections.Generic;
using System.Globalization;

namespace VibeUsage.App.Shell;

/// <summary>
/// Which made-up data the fake backend shows: a scene of the Mac panel
/// renderer, by its design id (<c>State/DemoScenes.cs</c>; CI screenshots
/// pick one per run). Unknown ids show the default scene.
/// </summary>
public sealed record DemoScenario(string Id)
{
    /// <summary>Four subscriptions, one row each (Mac 01).</summary>
    public static readonly DemoScenario Subscriptions = new("01");

    /// <summary>One subscription: its row, nothing to pick.</summary>
    public static readonly DemoScenario Single = new("win-single");

    /// <summary>The classic panel on the frozen panel's fixture: 「classic」, or one of its variants (「classic-…」).</summary>
    public bool Classic => Id == "classic" || Id.StartsWith("classic-", StringComparison.Ordinal);

    public static DemoScenario Parse(string value) => value switch
    {
        "single" => Single,
        "subscriptions" => Subscriptions,
        _ => new(value),
    };

    /// <summary>The scene id, as the shell log writes it (「backend: fake (01)」).</summary>
    public override string ToString() => Id;
}

/// <summary>
/// Command line. <c>--autostart</c> is what the sign-in entry passes;
/// <c>--fake-backend</c> runs the shell on the in-memory fake backend instead
/// of the Rust DLL (development, screenshots, tray tests); the
/// <c>--test-*</c> switches exist for the CI jobs only.
/// </summary>
public sealed class LaunchOptions
{
    /// <summary>Started by the sign-in entry: stay in the tray, and a late second start does nothing.</summary>
    public bool Autostart { get; private set; }

    /// <summary>Write the log here instead of the app's local data folder.</summary>
    public string? LogDir { get; private set; }

    /// <summary>Never close by itself (screenshots on a runner, where the foreground is unpredictable).</summary>
    public bool Pin { get; private set; }

    /// <summary>The first open starts with 展开详情.</summary>
    public bool Expand { get; private set; }

    /// <summary>The first open scrolls the middle to its end (the expanded panel is taller than the runner's screen).</summary>
    public bool ScrollEnd { get; private set; }

    public DemoScenario Demo { get; private set; } = DemoScenario.Subscriptions;

    /// <summary>The in-memory fake backend with made-up data instead of the Rust DLL. Any --test-demo implies it.</summary>
    public bool FakeBackend { get; private set; }

    /// <summary>Keep the backend's settings and logs under this folder instead of the user's app data (CI).</summary>
    public string? DataDir { get; private set; }

    /// <summary>The backend's roaming config and local data folders: the user's, or two folders under --test-data-dir.</summary>
    public (string Roaming, string Local) DataFolders(string userRoaming, string userLocal) =>
        DataDir is string root ? (System.IO.Path.Combine(root, "roaming"), System.IO.Path.Combine(root, "local")) : (userRoaming, userLocal);

    /// <summary>After every open, write the panel's window handle and visible rectangle here.</summary>
    public string? RectFile { get; private set; }

    /// <summary>Keep writing the tray icon's rectangle here (only the icon's own process can ask Windows for it).</summary>
    public string? IconFile { get; private set; }

    /// <summary>Start on the fake backend with the settings window open in this state (<c>State/DemoSettings.cs</c>) instead of the panel.</summary>
    public string? SettingsScene { get; private set; }

    /// <summary>After the settings window shows, write its handle, client area and visible frame here.</summary>
    public string? SettingsRectFile { get; private set; }

    /// <summary>The fake backend's appearance: light, dark (the default, as before the choice existed) or system (follow the runner's app mode).</summary>
    public string? Appearance { get; private set; }

    /// <summary>
    /// The fake backend's scene in the classic panel (<c>--test-style=classic</c>) rather than the
    /// style the scene id implies: the appearance thumbnails draw the classic panel on scene 01 (CI).
    /// </summary>
    public bool ClassicStyle { get; private set; }

    /// <summary>Pretend the first N tray icon adds failed, to exercise the retry.</summary>
    public int TrayAddFailures { get; private set; }

    /// <summary>Hold each tray click this many ms on the UI thread before it opens or closes, as a busy UI thread would (CI; on the fake backend only).</summary>
    public int TraySelectDelayMs { get; private set; }

    /// <summary>
    /// The same at the click's press, before the pointer is looked up: a UI thread already busy when the click comes,
    /// so the press and the select are both handled late (CI; on the fake backend only).
    /// </summary>
    public int TrayPressDelayMs { get; private set; }

    // Stretch only the panel's animation clock for desktop frame sampling on the CI VM.
    public int PanelMotionTimeScale { get; private set; } = 1;

    /// <summary>Pretend the screen (and its work area) starts this many DIP lower, so the panel has little room left to grow (CI).</summary>
    public int ScreenTopDip { get; private set; }

    /// <summary>
    /// The fake backend's fixed clock runs from its 15:42 at this many times real
    /// time instead (CI: the panel's 30 s clock then has a minute to move on). 0 keeps it fixed.
    /// </summary>
    public int ClockRate { get; private set; }

    /// <summary>
    /// The backend answers this many ms late at the start, so the tray icon is up that long before the
    /// panel exists (CI: what is clicked meanwhile, #225). On the fake backend only.
    /// </summary>
    public int StartDelayMs { get => FakeBackend ? field : 0; private set; }

    public static LaunchOptions Parse(IEnumerable<string> args)
    {
        var o = new LaunchOptions();
        foreach (var raw in args)
        {
            var a = raw.Trim();
            if (a == "--autostart") o.Autostart = true;
            else if (Value(a, "--test-log-dir=") is string dir) o.LogDir = dir;
            else if (a == "--test-pin") o.Pin = true;
            else if (a == "--test-expand") o.Expand = true;
            else if (a == "--test-scroll-end") o.ScrollEnd = true;
            else if (a == "--fake-backend") o.FakeBackend = true;
            else if (a == "--test-slow-panel-motion")
            {
                o.FakeBackend = true;
                o.PanelMotionTimeScale = 6;
            }
            else if (Value(a, "--test-demo=") is string demo)
            {
                o.Demo = DemoScenario.Parse(demo);
                o.FakeBackend = true;
            }
            else if (Value(a, "--test-data-dir=") is string data) o.DataDir = data;
            else if (Value(a, "--test-rect-file=") is string rect) o.RectFile = rect;
            else if (Value(a, "--test-settings=") is string settings)
            {
                o.SettingsScene = settings;
                o.FakeBackend = true;
            }
            else if (Value(a, "--test-settings-rect-file=") is string settingsRect) o.SettingsRectFile = settingsRect;
            else if (Value(a, "--test-icon-file=") is string icon) o.IconFile = icon;
            else if (Value(a, "--test-appearance=") is string appearance) o.Appearance = appearance;
            else if (a == "--test-style=classic") o.ClassicStyle = true;
            else if (Value(a, "--test-clock-rate=") is string rate
                     && int.TryParse(rate, NumberStyles.None, CultureInfo.InvariantCulture, out var times))
                o.ClockRate = times;
            else if (Value(a, "--test-start-delay=") is string start
                     && int.TryParse(start, NumberStyles.None, CultureInfo.InvariantCulture, out var startMs))
                o.StartDelayMs = startMs;
            else if (Value(a, "--test-screen-top=") is string top
                     && int.TryParse(top, NumberStyles.None, CultureInfo.InvariantCulture, out var cut))
                o.ScreenTopDip = cut;
            else if (Value(a, "--test-tray-add-failures=") is string n
                     && int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var failures))
                o.TrayAddFailures = failures;
            else if (Value(a, "--test-tray-select-delay=") is string delay
                     && int.TryParse(delay, NumberStyles.None, CultureInfo.InvariantCulture, out var ms))
                o.TraySelectDelayMs = ms;
            else if (Value(a, "--test-tray-press-delay=") is string pressDelay
                     && int.TryParse(pressDelay, NumberStyles.None, CultureInfo.InvariantCulture, out var pressMs))
                o.TrayPressDelayMs = pressMs;
        }
        if (!o.FakeBackend) o.TraySelectDelayMs = o.TrayPressDelayMs = 0;
        return o;
    }

    private static string? Value(string arg, string prefix) =>
        arg.StartsWith(prefix, StringComparison.Ordinal) && arg.Length > prefix.Length ? arg[prefix.Length..] : null;
}
