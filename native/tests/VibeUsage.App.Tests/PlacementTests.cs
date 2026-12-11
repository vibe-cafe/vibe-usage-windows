using VibeUsage.App.Shell;
using Xunit;

namespace VibeUsage.App.Tests;

// Cases carried over from the sample (poc/winui3-panel), which matched the Tauri prototype.
public class PlacementTests
{
    private static readonly Box M = new(0, 0, 1920, 1080);

    [Fact]
    public void BottomTaskbarOpensAboveTheIconInTheCorner()
    {
        var work = M with { H = 1032 };
        var icon = new Box(1820, 1040, 32, 40);
        var p = PanelPlacement.Place(M, work, icon, 380, 620, 1);
        Assert.Equal((TaskbarEdge.Bottom, false), (p.Edge, p.EdgeInferred));
        Assert.Equal(1032 - 6 - 620, p.Y);
        Assert.Equal(1920 - 8 - 380, p.X); // centred on the icon, clamped to the right margin
    }

    [Fact]
    public void UltrawideAtTwoHundredPercentMeasuresTheVisibleFrameInPhysicalPixels()
    {
        var monitor = new Box(0, 0, 5120, 2160);
        var work = monitor with { H = 2064 };
        var visible = PanelPlacement.Place(monitor, work, new Box(5056, 2072, 48, 64), 1040, 1100, 2);
        Assert.Equal(12, work.Bottom - (visible.Y + 1100));
        Assert.Equal(16, work.Right - (visible.X + 1040));
        Assert.Equal(2036, PanelPlacement.Height(1500, 2, 0, work.H, visible.Edge));
    }

    [Fact]
    public void IconNearTheMiddleCentresThePanelOnIt()
    {
        var work = M with { H = 1032 };
        var icon = new Box(900, 1040, 32, 40);
        var p = PanelPlacement.Place(M, work, icon, 380, 620, 1);
        Assert.Equal(916 - 190, p.X);
    }

    [Fact]
    public void OverflowFlyoutIconDoesNotPushThePanelUp()
    {
        var work = M with { H = 1032 };
        var iconInFlyout = new Box(1600, 900, 32, 32);
        var p = PanelPlacement.Place(M, work, iconInFlyout, 380, 620, 1);
        Assert.Equal(TaskbarEdge.Bottom, p.Edge);
        Assert.Equal(1032 - 6 - 620, p.Y);
    }

    [Fact]
    public void TopLeftAndRightTaskbars()
    {
        var top = M with { Y = 48, H = 1032 };
        var p = PanelPlacement.Place(M, top, new Box(1700, 4, 32, 40), 380, 620, 1);
        Assert.Equal((TaskbarEdge.Top, 54.0), (p.Edge, p.Y));

        var left = M with { X = 60, W = 1860 };
        p = PanelPlacement.Place(M, left, new Box(10, 900, 40, 32), 380, 620, 1);
        Assert.Equal((TaskbarEdge.Left, 66.0), (p.Edge, p.X));
        Assert.Equal(1080 - 8 - 620, p.Y);

        var right = M with { W = 1860 };
        p = PanelPlacement.Place(M, right, new Box(1870, 300, 40, 32), 380, 620, 1);
        Assert.Equal((TaskbarEdge.Right, 1860.0 - 6 - 380), (p.Edge, p.X));
        Assert.Equal(8, p.Y);
    }

    [Fact]
    public void AutoHideTaskbarKeepsClearOfTheIcon()
    {
        var icon = new Box(1700, 1032, 32, 48);
        var p = PanelPlacement.Place(M, M, icon, 380, 620, 1);
        Assert.Equal((TaskbarEdge.Bottom, true), (p.Edge, p.EdgeInferred));
        Assert.Equal(1032 - 6 - 620, p.Y);
    }

    [Fact]
    public void UnknownIconGoesToTheNotificationCorner()
    {
        var work = M with { H = 1032 };
        var p = PanelPlacement.Place(M, work, null, 380, 620, 1);
        Assert.Equal(TaskbarEdge.Bottom, p.Edge);
        Assert.Equal((1920.0 - 8 - 380, 1032.0 - 6 - 620), (p.X, p.Y));
    }

    [Fact]
    public void SecondaryMonitorWithNegativeCoordinatesAndScaling()
    {
        var mon = new Box(-2880, 0, 2880, 1620); // 150% monitor left of the primary, physical px
        var work = mon with { H = 1548 };
        var p = PanelPlacement.Place(mon, work, new Box(-300, 1560, 48, 60), 570, 930, 1.5);
        Assert.True(p.X >= mon.X + 12 && p.X + 570 <= mon.Right - 12);
        Assert.Equal(1548 - 9 - 930, p.Y);
    }

    [Fact]
    public void GrowingKeepsTheEdgeAgainstTheTaskbar()
    {
        // 展开详情: the bottom (taskbar side) stays, the panel grows upwards.
        var work = M with { H = 1032 };
        var icon = new Box(1820, 1040, 32, 40);
        var collapsed = PanelPlacement.Place(M, work, icon, 536, 556, 1);
        var expanded = PanelPlacement.Place(M, work, icon, 536, 1008, 1);
        Assert.Equal(collapsed.Y + 556, expanded.Y + 1008);

        // Top taskbar: the top edge stays and the panel grows downwards.
        var top = M with { Y = 48, H = 1032 };
        var topIcon = new Box(1820, 4, 32, 40);
        Assert.Equal(PanelPlacement.Place(M, top, topIcon, 536, 556, 1).Y, PanelPlacement.Place(M, top, topIcon, 536, 900, 1).Y);
    }

    [Fact]
    public void HeightFollowsContentUpToTheWorkArea()
    {
        // 548 DIP collapsed at 150 %, plus a 1 px frame above and below.
        Assert.Equal(824, PanelPlacement.Height(548, 1.5, 2, 1548, TaskbarEdge.Bottom));
        // 1068 DIP expanded does not fit a 1032 px work area at 100 %: capped, the middle scrolls.
        Assert.Equal(1018, PanelPlacement.Height(1068, 1, 2, 1032, TaskbarEdge.Bottom));
    }

    [Fact]
    public void PanelLargerThanWorkAreaSticksToTheTopLeft()
    {
        var small = new Box(0, 0, 300, 500);
        var p = PanelPlacement.Place(small, small, null, 380, 620, 1);
        Assert.Equal((8.0, 8.0), (p.X, p.Y));
    }
}

public class TrayToggleGateTests
{
    [Fact]
    public void ClosedPanelOpensOnClick()
    {
        var g = new TrayToggleGate();
        Assert.Equal(TrayToggleGate.Decision.Open, g.OnSelect(10_000, panelVisible: false, keyboard: false));
    }

    [Fact]
    public void OpenPanelClosesOnClickWhenTheTaskbarDidNotStealActivation()
    {
        var g = new TrayToggleGate();
        Assert.Equal(TrayToggleGate.Decision.Close, g.OnSelect(10_000, panelVisible: true, keyboard: false));
    }

    [Fact]
    public void ClickThatClosedThePanelOnMouseDownDoesNotReopenIt()
    {
        var g = new TrayToggleGate();
        g.OnAutoClose(10_000, cursorOnIcon: true, fromTaskbar: true);
        Assert.Equal(TrayToggleGate.Decision.Swallow, g.OnSelect(10_120, false, false)); // mouse-up
        Assert.Equal(TrayToggleGate.Decision.Open, g.OnSelect(11_000, false, false));    // next click opens
    }

    [Fact]
    public void SlowPressAndHoldOnTheIconIsStillTreatedAsClose()
    {
        var g = new TrayToggleGate();
        g.OnAutoClose(10_000, cursorOnIcon: true, fromTaskbar: true);
        Assert.Equal(TrayToggleGate.Decision.Swallow, g.OnSelect(11_200, false, false));
    }

    [Fact]
    public void ButtonDownRightAfterAnAutoCloseMarksTheClickAsClose()
    {
        var g = new TrayToggleGate();
        g.OnAutoClose(10_000, cursorOnIcon: null, fromTaskbar: true); // icon rect unknown
        g.OnButtonDown(10_050, panelVisible: false, cursorOnIcon: null);
        Assert.Equal(TrayToggleGate.Decision.Swallow, g.OnSelect(10_900, false, false));
    }

    [Fact]
    public void ClickingElsewhereThenTheIconDuringTheCloseOpens()
    {
        var g = new TrayToggleGate();
        g.OnAutoClose(10_000, cursorOnIcon: false, fromTaskbar: false); // clicked the desktop
        g.OnButtonDown(10_030, panelVisible: false, cursorOnIcon: true);
        Assert.Equal(TrayToggleGate.Decision.Open, g.OnSelect(10_070, false, false));
    }

    [Fact]
    public void TaskbarTouchCanCloseWhileTheMousePointerIsElsewhere()
    {
        var g = new TrayToggleGate();
        g.OnAutoClose(10_000, cursorOnIcon: false, fromTaskbar: true);
        Assert.Equal(TrayToggleGate.Decision.Swallow, g.OnSelect(10_090, false, false));
        Assert.Equal(TrayToggleGate.Decision.Open, g.OnSelect(10_180, false, false));
    }

    [Fact]
    public void MovingFromTheEmptyTaskbarToPressTheIconIsANewClick()
    {
        var g = new TrayToggleGate();
        g.OnAutoClose(10_000, cursorOnIcon: false, fromTaskbar: true);
        g.OnButtonDown(10_080, panelVisible: false, cursorOnIcon: true);
        Assert.Equal(TrayToggleGate.Decision.Open, g.OnSelect(10_120, false, false));
    }

    [Fact]
    public void VeryFastClickAfterAnUnlocatedAutoCloseIsSwallowed()
    {
        var g = new TrayToggleGate();
        g.OnAutoClose(10_000, cursorOnIcon: null, fromTaskbar: true);
        Assert.Equal(TrayToggleGate.Decision.Swallow, g.OnSelect(10_200, false, false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TrayPressAndHoldWithAStaleCursorConsumesOnlyItsOwnRelease(bool downFirst)
    {
        var g = new TrayToggleGate();
        if (downFirst) g.OnButtonDown(10_000, panelVisible: true, cursorOnIcon: null);
        g.OnAutoClose(10_010, cursorOnIcon: false, fromTaskbar: true);
        if (!downFirst) g.OnButtonDown(10_020, panelVisible: false, cursorOnIcon: false);
        Assert.Equal(TrayToggleGate.Decision.Swallow, g.OnSelect(10_900, false, false));
        Assert.Equal(TrayToggleGate.Decision.Open, g.OnSelect(10_990, false, false));
    }

    [Fact]
    public void StaleSwallowExpires()
    {
        var g = new TrayToggleGate();
        g.OnAutoClose(10_000, cursorOnIcon: true, fromTaskbar: true); // icon dragged, no click followed
        Assert.Equal(TrayToggleGate.Decision.Open, g.OnSelect(10_000 + TrayToggleGate.SwallowExpiryMs + 1, false, false));
    }

    [Fact]
    public void ResetAfterContextMenuForgetsPendingSwallow()
    {
        var g = new TrayToggleGate();
        g.OnAutoClose(10_000, cursorOnIcon: true, fromTaskbar: true); // right mouse-down closed the panel
        g.Reset();                                  // context menu shown
        Assert.Equal(TrayToggleGate.Decision.Open, g.OnSelect(10_500, false, false));
    }

    [Fact]
    public void DuplicateKeySelectIsIgnored()
    {
        var g = new TrayToggleGate();
        Assert.Equal(TrayToggleGate.Decision.Open, g.OnSelect(10_000, false, keyboard: true));
        Assert.Equal(TrayToggleGate.Decision.IgnoreRepeat, g.OnSelect(10_050, true, keyboard: true));
        Assert.Equal(TrayToggleGate.Decision.Close, g.OnSelect(10_600, true, keyboard: true));
    }

    [Fact]
    public void SixClicksOneSecondApartAlternateAndEndClosed()
    {
        // Checklist step C9, with the taskbar stealing activation on every mouse-down while open.
        var g = new TrayToggleGate();
        bool visible = false;
        for (int i = 0; i < 6; i++)
        {
            long down = 10_000 + i * 1000;
            if (visible)
            {
                visible = false;
                g.OnAutoClose(down, cursorOnIcon: true, fromTaskbar: true);
            }
            g.OnButtonDown(down + 5, visible, cursorOnIcon: true);
            var d = g.OnSelect(down + 90, visible, false);
            if (d == TrayToggleGate.Decision.Open) visible = true;
            if (d == TrayToggleGate.Decision.Close) visible = false;
            Assert.Equal(i % 2 == 0, visible);
        }
        Assert.False(visible);
    }

    // -- double-click: the panel ends open (dd, 2026-12-11: 「新版之后任务栏图标没办法双击打开界面了」) --

    private const TrayToggleGate.Decision Open = TrayToggleGate.Decision.Open;
    private const TrayToggleGate.Decision Close = TrayToggleGate.Decision.Close;
    private const TrayToggleGate.Decision Swallow = TrayToggleGate.Decision.Swallow;
    private const TrayToggleGate.Decision KeepOpen = TrayToggleGate.Decision.KeepOpen;

    /// <summary>A click on the closed panel: press at 10 000, its NIN_SELECT at 10 080 (with the press on Server 2025, the release elsewhere).</summary>
    private static TrayToggleGate Opened(long doubleClickMs = 500)
    {
        var g = new TrayToggleGate(() => doubleClickMs);
        g.OnButtonDown(10_000, panelVisible: false, cursorOnIcon: true);
        Assert.Equal(Open, g.OnSelect(10_080, panelVisible: false, keyboard: false));
        return g;
    }

    private static void Apply(TrayToggleGate.Decision d, ref bool visible)
    {
        if (d == Open) visible = true;
        else if (d == Close) visible = false;
    }

    /// <summary>
    /// After <see cref="Opened"/>, a second click from 10 600, events in
    /// <paramref name="order"/>: 'c' the taskbar's capture or focus for the press (the controller
    /// closes the panel unless <see cref="TrayToggleGate.HoldsOpen"/>), 'C' the same with the pointer
    /// reported off the icon (a touch), 'd' WM_LBUTTONDBLCLK, 's' the second click's NIN_SELECT.
    /// Returns whether the panel ends open.
    /// </summary>
    private static bool SecondPress(string order, long doubleClickMs)
    {
        var g = Opened(doubleClickMs);
        bool visible = true;
        long t = 10_600;
        foreach (char e in order)
        {
            t += 10;
            switch (e)
            {
                case 'c' or 'C':
                    bool? onIcon = e == 'c';
                    if (visible && !g.HoldsOpen(t, onIcon))
                    {
                        visible = false;
                        g.OnAutoClose(t, onIcon, fromTaskbar: true);
                    }
                    break;
                case 'd':
                    Apply(g.OnDoubleClick(t, visible), ref visible);
                    break;
                case 's':
                    Apply(g.OnSelect(t, visible, keyboard: false), ref visible);
                    break;
            }
        }
        return visible;
    }

    [Fact]
    public void DoubleClickLeavesThePanelOpen()
    {
        var g = Opened();
        Assert.Equal(KeepOpen, g.OnDoubleClick(10_200, panelVisible: true));
        Assert.Equal(KeepOpen, g.OnSelect(10_280, panelVisible: true, keyboard: false));
    }

    [Theory]
    // Every order of the taskbar's close (c), the double-click (d) and its NIN_SELECT (s). The close
    // is an accessibility event, queued: it can come after the others (dsc, sdc). At 500 ms the
    // second press is past the double-click time from the first (Windows still reported a
    // double-click); at 900 ms (a slow setting) it comes after DismissPolicy's opening grace.
    [InlineData("cds", 500)]
    [InlineData("csd", 500)]
    [InlineData("dcs", 500)]
    [InlineData("dsc", 500)]
    [InlineData("scd", 500)]
    [InlineData("sdc", 500)]
    [InlineData("cds", 900)]
    [InlineData("csd", 900)]
    [InlineData("dcs", 900)]
    [InlineData("dsc", 900)]
    [InlineData("scd", 900)]
    [InlineData("sdc", 900)]
    [InlineData("ds", 500)]
    [InlineData("d", 500)]   // no NIN_SELECT for the second click
    [InlineData("dc", 500)]
    [InlineData("Cds", 900)] // the close got through (pointer off the icon): the double-click reopens
    [InlineData("dCs", 900)]
    [InlineData("Csd", 900)]
    public void DoubleClickEndsOpenWhateverTheOrder(string order, long doubleClickMs)
    {
        Assert.True(SecondPress(order, doubleClickMs));
    }

    [Theory]
    [InlineData("cs", 900)] // a quick second click Windows reported as no double-click (moved too far)
    [InlineData("cs", 500)]
    [InlineData("Cs", 900)]
    public void QuickSecondClickThatIsNoDoubleClickStillCloses(string order, long doubleClickMs)
    {
        Assert.False(SecondPress(order, doubleClickMs));
    }

    [Fact]
    public void DoubleClickOnAnOpenPanelLeavesItOpen()
    {
        // The first press closes it and its NIN_SELECT is swallowed; the second press opens it again.
        var g = new TrayToggleGate();
        g.OnButtonDown(10_000, panelVisible: true, cursorOnIcon: null);
        g.OnAutoClose(10_010, cursorOnIcon: true, fromTaskbar: true);
        Assert.Equal(Swallow, g.OnSelect(10_080, false, false));
        Assert.Equal(Open, g.OnDoubleClick(10_200, panelVisible: false));
        Assert.Equal(KeepOpen, g.OnSelect(10_280, true, false));
    }

    [Theory]
    [InlineData(500)]
    [InlineData(900)]
    public void AfterADoubleClickTheEmptyTaskbarStillCloses(long doubleClickMs)
    {
        var g = Opened(doubleClickMs);
        g.OnDoubleClick(10_200, true);
        g.OnSelect(10_280, true, false);
        Assert.True(g.HoldsOpen(10_320, cursorOnIcon: true));   // its own press, reported late
        Assert.False(g.HoldsOpen(10_900, cursorOnIcon: false)); // a click on the empty taskbar
    }

    [Fact]
    public void AfterADoubleClickTheNextClickOnTheIconClosesEvenWithinTheHold()
    {
        var g = Opened();
        g.OnDoubleClick(10_200, true);
        g.OnSelect(10_280, true, false);
        // A new click 0.7 s later: its press ends the hold, the taskbar's close goes through and its NIN_SELECT is swallowed.
        g.OnButtonDown(10_900, panelVisible: true, cursorOnIcon: null);
        Assert.False(g.HoldsOpen(10_905, cursorOnIcon: true));
        g.OnAutoClose(10_905, cursorOnIcon: true, fromTaskbar: true);
        Assert.Equal(Swallow, g.OnSelect(10_980, false, false));
    }

    [Fact]
    public void AfterADoubleClickAClickWhoseCloseComesBeforeItsPressStillCloses()
    {
        var g = Opened();
        g.OnDoubleClick(10_200, true);
        g.OnSelect(10_280, true, false);
        Assert.True(g.HoldsOpen(10_900, cursorOnIcon: true)); // the new click's close, before its press: held
        g.OnButtonDown(10_905, panelVisible: true, cursorOnIcon: null);
        Assert.Equal(Close, g.OnSelect(10_980, true, false)); // its NIN_SELECT closes
    }

    [Fact]
    public void NextClickAfterADoubleClickClosesAgain()
    {
        var g = Opened();
        g.OnDoubleClick(10_200, true);
        g.OnSelect(10_280, true, false);
        g.OnButtonDown(11_500, panelVisible: true, cursorOnIcon: null);
        Assert.Equal(Close, g.OnSelect(11_580, true, false));
    }

    [Fact]
    public void NextClickClosesWhenTheDoubleClickHadNoSecondSelect()
    {
        var g = Opened();
        g.OnDoubleClick(10_200, true);
        g.OnButtonDown(11_000, panelVisible: true, cursorOnIcon: null); // a new click, within the mark's expiry
        Assert.Equal(Close, g.OnSelect(11_080, true, false));
    }

    [Fact]
    public void StaleDoubleClickMarkExpires()
    {
        var g = Opened();
        g.OnDoubleClick(10_200, true);
        Assert.Equal(Close, g.OnSelect(10_200 + TrayToggleGate.SwallowExpiryMs + 1, true, false));
    }

    [Fact]
    public void ClicksSlowerThanTheDoubleClickTimeStillToggle()
    {
        var g = Opened(doubleClickMs: 500);
        Assert.False(g.HoldsOpen(10_600, cursorOnIcon: true));
        g.OnButtonDown(10_600, panelVisible: true, cursorOnIcon: null);
        Assert.Equal(Close, g.OnSelect(10_680, true, false));
    }

    [Fact]
    public void HoldFollowsTheSystemDoubleClickTime()
    {
        long doubleClickMs = 500;
        var g = new TrayToggleGate(() => doubleClickMs);
        g.OnButtonDown(10_000, false, true);
        g.OnSelect(10_080, false, false);
        Assert.False(g.HoldsOpen(10_700, cursorOnIcon: true));
        doubleClickMs = 900; // changed in Settings while running
        Assert.True(g.HoldsOpen(10_700, cursorOnIcon: true));
    }

    [Fact]
    public void OnlyAPressOnTheIconIsHeld()
    {
        var g = Opened();
        Assert.True(g.HoldsOpen(10_200, cursorOnIcon: true));
        Assert.True(g.HoldsOpen(10_200, cursorOnIcon: null)); // icon rectangle unknown
        Assert.False(g.HoldsOpen(10_200, cursorOnIcon: false)); // the empty taskbar
    }

    [Fact]
    public void KeyboardOpensAreNeverHeldAndIgnoreADoubleClick()
    {
        var g = new TrayToggleGate();
        Assert.Equal(Open, g.OnSelect(10_000, false, keyboard: true));
        Assert.False(g.HoldsOpen(10_100, cursorOnIcon: true));

        var m = Opened();
        m.OnDoubleClick(10_200, true);
        Assert.Equal(Close, m.OnSelect(10_300, true, keyboard: true));
    }
}
