using System;
using System.Linq;
using VibeUsage.App.Shell;
using Xunit;

namespace VibeUsage.App.Tests;

public class OpenPolicyTests
{
    [Theory]
    [InlineData(OpenSource.TrayMouse, false)]
    [InlineData(OpenSource.Menu, false)]
    [InlineData(OpenSource.MenuKeyboard, true)]
    [InlineData(OpenSource.TrayKeyboard, true)]
    [InlineData(OpenSource.Relaunch, true)]
    [InlineData(OpenSource.Startup, true)]
    public void OnlyMouseOpensFromTheTrayLeaveTheKeyboardAlone(OpenSource source, bool activates)
    {
        // Decision 4: no global Esc hotkey; Esc works exactly when the panel has the keyboard.
        Assert.Equal(activates, OpenPolicy.Activates(source));
    }

    [Theory]
    // NIN_SELECT with the pointer on the icon: a mouse click, on the taskbar or in the 「^」 overflow.
    [InlineData(false, false, true, true, false, "Shell_TrayWnd", OpenSource.TrayMouse)]
    [InlineData(false, false, true, true, false, "TopLevelWindowForOverflowXamlIsland", OpenSource.TrayMouse)]
    // On the icon at the press, off it by now: a mouse click whose pointer moved on, not looked up again or found gone.
    [InlineData(false, true, null, null, false, "Shell_TrayWnd", OpenSource.TrayMouse)]
    [InlineData(false, true, false, true, false, "Shell_TrayWnd", OpenSource.TrayMouse)]
    // Off the icon, the message from its centre, with the tray in front: Enter or Space on Windows 11 (#191).
    [InlineData(false, false, false, true, false, "Shell_TrayWnd", OpenSource.TrayKeyboard)]
    [InlineData(false, false, false, true, false, "TopLevelWindowForOverflowXamlIsland", OpenSource.TrayKeyboard)]
    // Not from the centre: a mouse click whose press and select were both handled after the pointer had left.
    [InlineData(false, false, false, false, false, "Shell_TrayWnd", OpenSource.TrayMouse)]
    [InlineData(false, false, false, false, false, "TopLevelWindowForOverflowXamlIsland", OpenSource.TrayMouse)]
    // The same with the pointer suppressed: a touch or a pen. Not known to be shown: as the message says.
    [InlineData(false, false, false, true, true, "Shell_TrayWnd", OpenSource.TrayMouse)]
    [InlineData(false, false, false, true, null, "Shell_TrayWnd", OpenSource.TrayMouse)]
    // Off the icon with something else in front: the user clicked away before the message was handled (#183).
    [InlineData(false, false, false, true, false, "Chrome_WidgetWin_1", OpenSource.TrayMouse)]
    [InlineData(false, false, false, true, false, "", OpenSource.TrayMouse)]
    // The icon's place unknown: as the message says.
    [InlineData(false, false, null, null, false, "Shell_TrayWnd", OpenSource.TrayMouse)]
    [InlineData(false, false, false, null, false, "Shell_TrayWnd", OpenSource.TrayMouse)]
    [InlineData(true, false, null, null, true, "Shell_TrayWnd", OpenSource.TrayKeyboard)]
    [InlineData(true, false, null, null, false, "Chrome_WidgetWin_1", OpenSource.TrayKeyboard)]
    [InlineData(true, true, null, null, false, "Shell_TrayWnd", OpenSource.TrayKeyboard)]
    public void ASelectFromTheCentreOffTheIconIsTheKeyboards(bool keySelect, bool pressedOnIcon, bool? cursorOnIcon,
        bool? anchorAtCentre, bool? cursorSuppressed, string foregroundClass, OpenSource source)
    {
        Assert.Equal(source, OpenPolicy.TraySource(keySelect, pressedOnIcon, cursorOnIcon, anchorAtCentre, cursorSuppressed, foregroundClass));
    }

    [Theory]
    // Enter and Space on Windows 11 build 26300, with the rectangle Windows gave: on the taskbar, then in the 「^」 overflow.
    [InlineData(96, 1691, 1416, 1675, 1392, 32, 48)]
    [InlineData(96, 1640, 1355, 1620, 1335, 40, 40)]
    [InlineData(120, 1635, 1410, 1615, 1380, 40, 60)]
    [InlineData(120, 1569, 1334, 1543, 1308, 50, 50)]
    [InlineData(144, 1576, 1404, 1553, 1368, 48, 72)]
    [InlineData(144, 1499, 1312, 1470, 1283, 60, 60)]
    [InlineData(168, 1520, 1398, 1491, 1356, 56, 84)]
    [InlineData(168, 1428, 1291, 1393, 1256, 70, 70)]
    [InlineData(192, 1463, 1392, 1430, 1344, 64, 96)]
    [InlineData(192, 1359, 1270, 1319, 1230, 80, 80)]
    [InlineData(216, 1406, 1386, 1368, 1332, 72, 108)]
    [InlineData(216, 1287, 1249, 1240, 1202, 90, 90)]
    public void TheKeyboardsAnchorIsAtTheIconsCentre(int dpi, int x, int y, int left, int top, int width, int height)
    {
        Assert.True(OpenPolicy.AnchorAtCentre(x, y, new Box(left, top, width, height), dpi / 96.0));
    }

    [Theory]
    [InlineData(96, 1)]
    [InlineData(120, 2)]
    [InlineData(144, 2)]
    [InlineData(168, 2)]
    [InlineData(192, 2)]
    [InlineData(216, 3)]
    [InlineData(240, 3)]
    [InlineData(288, 3)]
    public void OneDipOffTheCentreCountsAndAPixelMoreDoesNot(int dpi, int tolerance)
    {
        double scale = dpi / 96.0;
        var icon = new Box(1000, 1000, 32 * scale, 48 * scale); // the centre falls on a whole pixel at each of these
        int cx = (int)icon.Cx, cy = (int)icon.Cy;
        Assert.Equal(tolerance, OpenPolicy.CentreTolerancePx(scale));
        foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
        {
            Assert.True(OpenPolicy.AnchorAtCentre(cx + dx * tolerance, cy + dy * tolerance, icon, scale));
            Assert.False(OpenPolicy.AnchorAtCentre(cx + dx * (tolerance + 1), cy + dy * (tolerance + 1), icon, scale));
        }
    }

    [Theory]
    // Clicks at 200 %: the icon's left edge (taken for the keyboard before this rule), 10 px above its centre, the screen's bottom row.
    [InlineData(1432, 1392, 1430, 1344, 64, 96)]
    [InlineData(1461, 1382, 1430, 1344, 64, 96)]
    [InlineData(1461, 1439, 1430, 1344, 64, 96)]
    // No anchor (NOTIFYICON_VERSION_4 not taken: the message carries the icon's id), and the 「^」 button's rectangle.
    [InlineData(1, 0, 1430, 1344, 64, 96)]
    [InlineData(1359, 1270, 1366, 1344, 64, 96)]
    public void AClicksOwnPlaceIsNotTheCentre(int x, int y, int left, int top, int width, int height)
    {
        Assert.False(OpenPolicy.AnchorAtCentre(x, y, new Box(left, top, width, height), 2));
    }

    [Fact]
    public void KeyboardMenuOpenKeepsTheForegroundForThePanel()
    {
        // Mouse menu: 打开面板 hands the foreground back (no activation); keyboard menu: the panel takes it.
        Assert.True(OpenPolicy.RestoresForegroundAfterMenu(1, keyboard: false));
        Assert.False(OpenPolicy.RestoresForegroundAfterMenu(1, keyboard: true));
        Assert.True(OpenPolicy.RestoresForegroundAfterMenu(0, keyboard: true));
        Assert.True(OpenPolicy.RestoresForegroundAfterMenu(2, keyboard: true));
        Assert.False(OpenPolicy.RestoresForegroundAfterMenu(3, keyboard: false));
        Assert.False(OpenPolicy.RestoresForegroundAfterMenu(4, keyboard: false));
        // 年终总结 opens the browser, which takes the foreground.
        Assert.False(OpenPolicy.RestoresForegroundAfterMenu(TrayMenu.YearReview, keyboard: false));
        Assert.False(OpenPolicy.RestoresForegroundAfterMenu(TrayMenu.YearReview, keyboard: true));
    }

    [Fact]
    public void TheTrayMenuIsAsBeforeWithoutTheYearReview()
    {
        Assert.Equal(
            [(1u, "打开面板"), (0u, null), (2u, "立即同步"), (3u, "设置"), (0u, null), (4u, "退出")],
            TrayMenu.Items(null).Select(i => (i.Id, i.Text)));
    }

    [Fact]
    public void TheYearReviewHeadsTheTrayMenuWithASeparatorUnderIt()
    {
        Assert.Equal(
            [(5u, "2026 年终总结"), (0u, (string?)null), (1u, "打开面板"), (0u, null), (2u, "立即同步"), (3u, "设置"), (0u, null), (4u, "退出")],
            TrayMenu.Items(2026).Select(i => (i.Id, i.Text)));
        Assert.Equal(TrayMenu.YearReview, TrayMenu.Items(2026)[0].Id);
    }

    [Fact]
    public void FocusRingOnlyForTheKeyboard()
    {
        Assert.True(OpenPolicy.ShowsFocusRing(OpenSource.TrayKeyboard));
        Assert.True(OpenPolicy.ShowsFocusRing(OpenSource.MenuKeyboard));
        Assert.False(OpenPolicy.ShowsFocusRing(OpenSource.Relaunch));
        Assert.False(OpenPolicy.ShowsFocusRing(OpenSource.Startup));
    }
}

public class DismissPolicyTests
{
    [Fact]
    public void TheOpeningClickLandingOnTheTaskbarDoesNotClose()
    {
        Assert.Null(DismissPolicy.HideReason(DismissSignal.ForegroundChanged, "Shell_TrayWnd", 120, false));
        Assert.Null(DismissPolicy.HideReason(DismissSignal.TaskbarPressed, "Shell_TrayWnd", 399, false));
        Assert.Null(DismissPolicy.HideReason(DismissSignal.ForegroundChanged, "TopLevelWindowForOverflowXamlIsland", 200, false));
    }

    [Fact]
    public void AnotherProgramClosesEvenRightAfterOpening()
    {
        Assert.Equal("foreground-changed fg=Notepad", DismissPolicy.HideReason(DismissSignal.ForegroundChanged, "Notepad", 50, false));
        Assert.Equal("deactivated fg=CabinetWClass", DismissPolicy.HideReason(DismissSignal.Deactivated, "CabinetWClass", 10, false));
        // The desktop clicked before the panel showed (the open's own check, a few ms in): it closes too.
        Assert.Equal("foreground-changed fg=Progman", DismissPolicy.HideReason(DismissSignal.ForegroundChanged, "Progman", 5, false));
        Assert.Equal("foreground-changed fg=WorkerW", DismissPolicy.HideReason(DismissSignal.ForegroundChanged, "WorkerW", 5, false));
        // Within the grace the 「^」 overflow, still closing after the click, keeps it open.
        Assert.Null(DismissPolicy.HideReason(DismissSignal.ForegroundChanged, "NotifyIconOverflowWindow", 5, false, openedFromOverflow: true));
    }

    [Fact]
    public void ClickingTheTaskbarLaterCloses()
    {
        Assert.Equal("taskbar-pressed fg=Shell_TrayWnd", DismissPolicy.HideReason(DismissSignal.TaskbarPressed, "Shell_TrayWnd", 2000, false));
        Assert.Equal("taskbar-pressed fg=Shell_SecondaryTrayWnd",
            DismissPolicy.HideReason(DismissSignal.TaskbarPressed, "Shell_SecondaryTrayWnd", 2000, false));
        Assert.Equal("foreground-changed fg=Shell_TrayWnd", DismissPolicy.HideReason(DismissSignal.ForegroundChanged, "Shell_TrayWnd", 900, false));
    }

    [Fact]
    public void PressesOutsideTheTaskbarItselfAreLeftToTheForegroundRule()
    {
        // A press inside the overflow flyout or another Explorer window changes the foreground on its own.
        Assert.Null(DismissPolicy.HideReason(DismissSignal.TaskbarPressed, "TopLevelWindowForOverflowXamlIsland", 3000, false));
        Assert.Null(DismissPolicy.HideReason(DismissSignal.TaskbarPressed, "CabinetWClass", 3000, false));
    }

    [Fact]
    public void ATrayOpenClosesBeforeShowingOnlyWhenTheForegroundMovedAway()
    {
        // In front all along: the taskbar, or another shell's tray, however slow the open (no time goes in).
        Assert.Null(DismissPolicy.ClickedAwayBeforeShow(false, "Shell_TrayWnd", false));
        Assert.Null(DismissPolicy.ClickedAwayBeforeShow(false, "RetroBar.Taskbar", false));
        Assert.Null(DismissPolicy.ClickedAwayBeforeShow(false, "Notepad", false));
        // Moved to another program or the desktop: closes.
        Assert.Equal("foreground-changed fg=Notepad", DismissPolicy.ClickedAwayBeforeShow(true, "Notepad", false));
        Assert.Equal("foreground-changed fg=Progman", DismissPolicy.ClickedAwayBeforeShow(true, "Progman", false));
        // Moved within the tray (the 「^」 overflow closing, the taskbar) or to the panel's own popups: stays.
        Assert.Null(DismissPolicy.ClickedAwayBeforeShow(true, "NotifyIconOverflowWindow", false));
        Assert.Null(DismissPolicy.ClickedAwayBeforeShow(true, "Shell_TrayWnd", false));
        Assert.Null(DismissPolicy.ClickedAwayBeforeShow(true, "Microsoft.UI.Content.PopupWindowSiteBridge", true));
    }

    [Fact]
    public void ExplorersTrayClickedAnythingElseInFrontCameAfterIt()
    {
        // Explorer's taskbar or overflow under the click as the open began: that click gave it the
        // foreground, so anything else in front was clicked after it. Closes whether the foreground
        // changed since the open began (a click during the open) or not (one before the open began,
        // #183's 35 ms try), and for a click back into the folder behind the overflow.
        Assert.Equal("clicked-away fg=Notepad", DismissPolicy.ClickedAwayBeforeShow(false, "Notepad", false, "Shell_TrayWnd"));
        Assert.Equal("clicked-away fg=Progman", DismissPolicy.ClickedAwayBeforeShow(true, "Progman", false, "Shell_TrayWnd"));
        Assert.Equal("clicked-away fg=CabinetWClass", DismissPolicy.ClickedAwayBeforeShow(true, "CabinetWClass", false, "TopLevelWindowForOverflowXamlIsland"));
        Assert.Equal("clicked-away fg=Notepad", DismissPolicy.ClickedAwayBeforeShow(false, "Notepad", false, "NotifyIconOverflowWindow"));
        // The taskbar, the overflow, the panel and its popups (ours) in front never count.
        Assert.Null(DismissPolicy.ClickedAwayBeforeShow(false, "Shell_TrayWnd", false, "Shell_TrayWnd"));
        Assert.Null(DismissPolicy.ClickedAwayBeforeShow(true, "TopLevelWindowForOverflowXamlIsland", false, "Shell_TrayWnd"));
        Assert.Null(DismissPolicy.ClickedAwayBeforeShow(true, "Shell_TrayWnd", false, "TopLevelWindowForOverflowXamlIsland"));
        Assert.Null(DismissPolicy.ClickedAwayBeforeShow(false, "Notepad", true, "Shell_TrayWnd"));
    }

    [Fact]
    public void AnotherShellsTrayOrNoneFoundIsJudgedAsIn183()
    {
        // Another shell's tray may never take the foreground: only a change since the open began closes.
        Assert.Null(DismissPolicy.ClickedAwayBeforeShow(false, "RetroBar.Taskbar", false, "RetroBar.Taskbar"));
        Assert.Null(DismissPolicy.ClickedAwayBeforeShow(false, "Notepad", false, "RetroBar.Taskbar"));
        Assert.Equal("foreground-changed fg=Notepad", DismissPolicy.ClickedAwayBeforeShow(true, "Notepad", false, "RetroBar.Taskbar"));
        Assert.Equal("foreground-changed fg=RetroBar.Taskbar", DismissPolicy.ClickedAwayBeforeShow(true, "RetroBar.Taskbar", false, "SeelenUI.Popup"));
        // Nothing found under the click: the same.
        Assert.Null(DismissPolicy.ClickedAwayBeforeShow(false, "Notepad", false, null));
        Assert.Equal("foreground-changed fg=Notepad", DismissPolicy.ClickedAwayBeforeShow(true, "Notepad", false, null));
        // The panel and its popups (ours), the taskbar and the overflow in front still never count.
        Assert.Null(DismissPolicy.ClickedAwayBeforeShow(true, "Shell_TrayWnd", false, "RetroBar.Taskbar"));
        Assert.Null(DismissPolicy.ClickedAwayBeforeShow(true, "Notepad", true, null));
    }

    [Fact]
    public void APressBackInTheWindowThatKeptTheForegroundCloses()
    {
        // The panel shows with that program in front (a refused start, or an open that takes no foreground),
        // not opened by a click in it: any press there is the user going back.
        Assert.Equal("foreground-app-pressed fg=Notepad", DismissPolicy.HideReason(DismissSignal.ForegroundAppPressed, "Notepad", 50, false));
        Assert.Equal("foreground-app-pressed fg=Notepad", DismissPolicy.HideReason(DismissSignal.ForegroundAppPressed, "Notepad", 600, false));
        Assert.Null(DismissPolicy.HideReason(DismissSignal.ForegroundAppPressed, "Shell_TrayWnd", 100, false));
    }

    [Fact]
    public void OverflowOpensGetALongerGrace()
    {
        Assert.Null(DismissPolicy.HideReason(DismissSignal.ForegroundChanged, "Shell_TrayWnd", 700, false, openedFromOverflow: true));
        Assert.NotNull(DismissPolicy.HideReason(DismissSignal.ForegroundChanged, "Shell_TrayWnd", 700, false));
        Assert.NotNull(DismissPolicy.HideReason(DismissSignal.ForegroundChanged, "Shell_TrayWnd", 1200, false, openedFromOverflow: true));
    }

    [Fact]
    public void OwnPopupsNeverClose()
    {
        Assert.Null(DismissPolicy.HideReason(DismissSignal.Deactivated, "Xaml_WindowedPopupClass", 5000, ownTransient: true));
    }
}

public class MenuSourceTrackerTests
{
    [Fact]
    public void RightClickThenKeyboardMenuRightAwayIsStillKeyboard()
    {
        var t = new MenuSourceTracker();
        t.OnRightButton(10_000);
        t.OnRightButton(10_080);
        Assert.False(t.TakeIsKeyboard(10_090)); // the right-click menu
        Assert.True(t.TakeIsKeyboard(10_400));  // Esc, then the menu key within a second
    }

    [Fact]
    public void AButtonUpDuringTheMenuIsForgottenWhenItCloses()
    {
        var t = new MenuSourceTracker();
        t.OnRightButton(10_000);
        Assert.False(t.TakeIsKeyboard(10_050));
        t.OnRightButton(10_100); // delivered while the menu was up
        t.Clear();               // menu closed
        Assert.True(t.TakeIsKeyboard(10_300));
    }

    [Fact]
    public void KeyboardMenuWithoutAnyRightClick()
    {
        Assert.True(new MenuSourceTracker().TakeIsKeyboard(10_000));
        var t = new MenuSourceTracker();
        t.OnRightButton(10_000);
        Assert.True(t.TakeIsKeyboard(10_000 + MenuSourceTracker.RightClickMenuMs + 1)); // stale press
    }
}

public class TrayPressTrackerTests
{
    [Fact]
    public void APressOnTheIconCountsForItsOwnSelectOnly()
    {
        var t = new TrayPressTracker();
        t.OnPress(10_000, cursorOnIcon: true);
        Assert.True(t.TakeOnIcon(10_150));  // handled late, wherever the pointer is by now
        Assert.False(t.TakeOnIcon(10_400)); // Enter right after the click, without a press of its own
    }

    [Fact]
    public void AClickHeldDownStillCountsAndAnOldPressDoesNot()
    {
        var t = new TrayPressTracker();
        t.OnPress(10_000, cursorOnIcon: true);
        Assert.True(t.TakeOnIcon(10_000 + TrayPressTracker.SelectAfterPressMs));
        t.OnPress(20_000, cursorOnIcon: true); // no select followed: the icon was dragged
        Assert.False(t.TakeOnIcon(20_000 + TrayPressTracker.SelectAfterPressMs + 1));
    }

    [Theory]
    [InlineData(false)] // Enter on Windows 11: a press with the pointer elsewhere
    [InlineData(null)]  // the panel open, or the icon's place unknown
    public void ALaterPressReplacesTheRecord(bool? cursorOnIcon)
    {
        var t = new TrayPressTracker();
        t.OnPress(10_000, cursorOnIcon: true);
        t.OnPress(10_300, cursorOnIcon);
        Assert.False(t.TakeOnIcon(10_301));
    }

    [Fact]
    public void WithoutAPressThereIsNoRecord()
    {
        Assert.False(new TrayPressTracker().TakeOnIcon(10_000));
    }
}

public class TrayRetryTests
{
    [Fact]
    public void BacksOffToFifteenSeconds()
    {
        Assert.Equal(new[] { 500, 1000, 2000, 4000, 8000, 15000, 15000 },
            new[] { 1, 2, 3, 4, 5, 6, 40 }.Select(n => (int)TrayRetry.Delay(n).TotalMilliseconds).ToArray());
    }
}

public class LaunchOptionsTests
{
    [Fact]
    public void OnlyTheSlowMotionFixtureStretchesTimeAndItUsesSyntheticData()
    {
        Assert.Equal(1, LaunchOptions.Parse([]).PanelMotionTimeScale);
        Assert.Equal(1, LaunchOptions.Parse(["--fake-backend"]).PanelMotionTimeScale);
        var capture = LaunchOptions.Parse(["--test-slow-panel-motion"]);
        Assert.True(capture.FakeBackend);
        Assert.Equal(6, capture.PanelMotionTimeScale);
    }

    [Fact]
    public void TheDemoClockStaysFixedUnlessCiSetsARate()
    {
        Assert.Equal(0, LaunchOptions.Parse([]).ClockRate);
        Assert.Equal(4, LaunchOptions.Parse(["--test-clock-rate=4"]).ClockRate);
        Assert.Equal(0, LaunchOptions.Parse(["--test-clock-rate=-4"]).ClockRate);
    }

    [Fact]
    public void OnlyTheCiFixtureMovesTheScreensTop()
    {
        Assert.Equal(0, LaunchOptions.Parse([]).ScreenTopDip);
        Assert.Equal(356, LaunchOptions.Parse(["--test-screen-top=356"]).ScreenTopDip);
        Assert.Equal(0, LaunchOptions.Parse(["--test-screen-top=-8"]).ScreenTopDip);
    }

    [Fact]
    public void TheRealBackendUnlessAskedForTheFakeOne()
    {
        Assert.False(LaunchOptions.Parse([]).FakeBackend);
        Assert.True(LaunchOptions.Parse(["--fake-backend"]).FakeBackend);
        var demo = LaunchOptions.Parse(["--test-demo=single"]);
        Assert.True(demo.FakeBackend);
        Assert.Equal(DemoScenario.Single, demo.Demo);
    }

    [Fact]
    public void TestDataDirKeepsTheBackendAwayFromTheUsersFolders()
    {
        Assert.Equal(("R", "L"), LaunchOptions.Parse([]).DataFolders("R", "L"));
        var (roaming, local) = LaunchOptions.Parse(["--test-data-dir=/tmp/vu"]).DataFolders("R", "L");
        Assert.Equal((System.IO.Path.Combine("/tmp/vu", "roaming"), System.IO.Path.Combine("/tmp/vu", "local")), (roaming, local));
    }

    [Fact]
    public void PlainStartIsAUserStart()
    {
        var o = LaunchOptions.Parse([]);
        Assert.False(o.Autostart);
        Assert.Equal(DemoScenario.Subscriptions, o.Demo);
        Assert.Null(o.LogDir);
    }

    [Fact]
    public void TheTrayDelaysAreForTheFakeBackendOnly()
    {
        var real = LaunchOptions.Parse(["--test-tray-select-delay=150", "--test-tray-press-delay=120"]);
        Assert.Equal((0, 0), (real.TraySelectDelayMs, real.TrayPressDelayMs));
        var fake = LaunchOptions.Parse(["--test-tray-select-delay=150", "--test-tray-press-delay=120", "--fake-backend"]);
        Assert.Equal((150, 120), (fake.TraySelectDelayMs, fake.TrayPressDelayMs));
    }

    [Fact]
    public void ReadsTheSignInSwitchAndTestSwitches()
    {
        var o = LaunchOptions.Parse(["--autostart", "--test-log-dir=C:\\logs", "--test-pin", "--test-expand", "--test-scroll-end",
            "--test-demo=single", "--test-rect-file=r.txt", "--test-icon-file=i.txt", "--test-tray-add-failures=2", "--test-tray-select-delay=150", "--unknown"]);
        Assert.True(o.Autostart);
        Assert.Equal("C:\\logs", o.LogDir);
        Assert.True(o.Pin && o.Expand && o.ScrollEnd);
        Assert.Equal(DemoScenario.Single, o.Demo);
        Assert.Equal(("r.txt", "i.txt", 2, 150), (o.RectFile, o.IconFile, o.TrayAddFailures, o.TraySelectDelayMs));
    }
}
