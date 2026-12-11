using System;
using System.Collections.Generic;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using VibeUsage.App.Shell;
using VibeUsage.App.State;
using VirtualKey = Windows.System.VirtualKey;
using WinRT.Interop;

namespace VibeUsage.App.Panel;

/// <summary>
/// The tray panel window: the Mac new panel's container (<c>ModernPanelView</c>):
/// the header on top and the footer stay put, the cards between them
/// take their natural height and scroll when the screen is too short; 520 DIP
/// wide; light or dark as Settings → 外观 says, in either style. Window
/// behaviour (where, when it opens and closes) is in
/// <see cref="FlyoutController"/>; this class only draws and reports.
/// No title bar, not resizable, not in the taskbar or Alt+Tab, always on top
/// while shown, with rounded corners and the Mac panel's faint edge.
/// </summary>
internal sealed partial class PanelWindow : Window
{
    public const double WidthDip = Theme.PanelWidth;

    private readonly AppModel model;
    private readonly LaunchOptions options;
    private readonly Grid root;
    private readonly Grid headerHost = new();
    private readonly Grid rowHost = new();
    private readonly Grid footerHost = new();
    private readonly ScrollViewer scroller;
    private readonly StackPanel cards;
    private readonly HashSet<string> notedThisOpen = [];
    private DispatcherQueueTimer? clock;
    private bool firstOpen = true;

    public IntPtr Hwnd { get; }

    /// <summary>Set before quitting so the Alt+F4 handling doesn't veto the real close.</summary>
    public bool AllowClose { get; set; }

    public event Action? ContentHeightChanged;
    public event Action<DisclosureKind, bool>? DetailsToggled;
    public event Action<Settings.SettingsDestination>? SettingsRequested;

    public PanelWindow(AppModel model, LaunchOptions options)
    {
        this.model = model;
        this.options = options;
        frameClip = new(shape => windowRegion.Place(Hwnd, shape));
        Title = AppIdentity.Product;

        root = new Grid
        {
            RequestedTheme = Theme.ElementTheme,
            Background = new SolidColorBrush(Theme.Panel),
            CornerRadius = new CornerRadius(PanelRegion.CornerRadius),
            Language = "zh-CN",
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cards = new StackPanel { Padding = new Thickness(Theme.CardInset, 0, Theme.CardInset, 0), Spacing = Theme.CardSpacing };
        // The scroll bar overlays the cards, so they stay put whether or not the middle scrolls (Mac: scrollIndicators(.never)).
        scroller = new ScrollViewer
        {
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = cards,
        };
        AutomationProperties.SetName(scroller, "Vibe Usage");
        Grid.SetRow(headerHost, 0);
        Grid.SetRow(rowHost, 1);
        Grid.SetRow(scroller, 2);
        Grid.SetRow(footerHost, 3);
        root.Children.Add(headerHost);
        root.Children.Add(rowHost);
        root.Children.Add(scroller);
        root.Children.Add(footerHost);
        // Above every card and the scroller: the quota popover and the usage hover blocks.
        Grid.SetRowSpan(overlay, 4);
        root.Children.Add(overlay);
        // The filter menu and the details' 「其余 N 个」 list, which take clicks.
        Grid.SetRowSpan(popups, 4);
        popups.Children.Add(remainderLayer);
        popups.Children.Add(menuLayer);
        root.Children.Add(popups);
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) => DismissRemainder(e.GetCurrentPoint(root).Position)), true);
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) => DismissClassicFilter(e.OriginalSource as DependencyObject)), true);
        root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) => TrackQuotaHover(e.GetCurrentPoint(root).Position)), true);
        // Leaving the window straight from a row (after a click or a backend event rebuilt it) puts its light and
        // popover away: the root's own exit, or any exit reported outside the root, is the window's; another
        // child's exit, bubbled up from inside, is checked against the lit row.
        root.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, e) =>
        {
            var p = e.GetCurrentPoint(root).Position;
            bool outside = p.X < 0 || p.Y < 0 || p.X >= root.ActualWidth || p.Y >= root.ActualHeight;
            if (outside || ReferenceEquals(e.OriginalSource, root)) QuotaPointerLeftPanel();
            else TrackQuotaHover(p);
        }), true);
        Content = CreateSurface();

        root.PreviewKeyDown += (_, _) => SetFocusVisuals(true);
        root.KeyDown += OnKeyDown;
        root.Loaded += (_, _) => ShellLog.Write("panel content loaded");
        foreach (var part in new FrameworkElement[] { cards, rowHost, footerHost, headerHost })
            part.SizeChanged += (_, _) => ContentHeightChanged?.Invoke();
        scroller.ViewChanged += (_, e) =>
        {
            if (tooltip != null) PlaceTooltip();
            if (openRemainder != null) RenderRemainder();
            HideUsageFloat();
            if (!e.IsIntermediate && scroller.VerticalOffset > 0) Note("scroll", $"offset={scroller.VerticalOffset:0}");
        };
        root.SizeChanged += (_, _) => { if (tooltip != null) PlaceTooltip(); };
        root.LayoutUpdated += (_, _) => FollowUsageFloat();

        Hwnd = WindowNative.GetWindowHandle(this);
        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(false, false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        AppWindow.Closing += (_, e) =>
        {
            if (AllowClose) return;
            e.Cancel = true;
            CloseRequested?.Invoke("alt-f4");
        };
        SystemBackdrop = new WinUIEx.TransparentTintBackdrop();
        Win32.ConfigurePanelHost(Hwnd);
        Closed += (_, _) => StopPop();

        ApplyUsageScene();
        model.PanelChanged += Refresh;
        Render();
    }

    // -- window behaviour ---------------------------------------------------------------------

    /// <summary>
    /// Natural height of the whole panel at the fixed width, in DIPs. The classic dashboard is
    /// 620; signed out, the classic panel is as tall as its content (<see cref="ClassicSizing"/>).
    /// </summary>
    public double MeasureDesiredHeightDip()
    {
        if (model.Classic) return ClassicSizing.HeightDip(model.IsConfigured, MeasureRootDip);
        double height = MeasureRootDip();
        // The box folding away still sits in 近期消耗 until the animation ends (its margin included).
        if (retainDetails && !model.Panel.DetailsExpanded && detailParent != null)
            height -= detailHost.DesiredSize.Height;
        // 「其余 N 个」 opening or closing: the box's height at the end, not the one on screen.
        height += FoldPendingHeight;
        return Math.Ceiling(height);
    }

    /// <summary>The root's height with no limit, at the fixed width (the header, the cards' whole height and the footer).</summary>
    private double MeasureRootDip()
    {
        root.Measure(new Windows.Foundation.Size(WidthDip, double.PositiveInfinity));
        return root.DesiredSize.Height;
    }

    // Render creates a new header and the main cards. Their hosts keep the
    // previous open's size, so check the current children after arrangement.
    // A usage-only redraw replaces the 近期消耗 card (the first after the
    // fixed ones), so it identifies the version of the tree that passed this
    // layout check; a reading changes that card in place (#163), which this
    // check does not see (at worst the frame is a reading late). With
    // 「显示订阅配额」 off there may be no card before it. A full classic
    // redraw rebuilds every card: its second (or only) card.
    public UIElement? ArrangedOpeningCard
    {
        get
        {
            int index = model.Classic ? Math.Min(1, cards.Children.Count - 1) : fixedCards;
            if (headerHost.Children[0].ActualSize.Y <= 0 || index < 0 || index >= cards.Children.Count) return null;
            for (int i = 0; i <= index; i++)
                if (cards.Children[i].ActualSize.Y <= 0) return null;
            return cards.Children[index];
        }
    }

    /// <summary>What <see cref="ArrangedOpeningCard"/> looks at, for the log when an open falls back.</summary>
    public string OpeningCardState()
    {
        int index = model.Classic ? Math.Min(1, cards.Children.Count - 1) : fixedCards;
        var heights = new List<string>();
        for (int i = 0; i < cards.Children.Count && i <= index; i++) heights.Add(cards.Children[i].ActualSize.Y.ToString("0"));
        string header = headerHost.Children.Count > 0 ? headerHost.Children[0].ActualSize.Y.ToString("0") : "none";
        return $"arranged={ArrangedOpeningCard != null} header={header} index={index} cards={cards.Children.Count} heights=[{string.Join(",", heights)}] " +
               $"root={root.ActualSize.Y:0} loaded={root.IsLoaded}";
    }

    /// <summary>
    /// Called on every real open, after the model reset the navigation. The
    /// CI switches (--test-expand, --test-scroll-end) apply to the first open only.
    /// </summary>
    public void PrepareForOpen()
    {
        notedThisOpen.Clear();
        CloseMenu(redraw: false);
        focusKey = null;
        hoveredQuotaRow = null;
        quotaFloat = null;
        quotaSummary = null;
        quotaHoverByKeyboard = false;
        ResetFold();
        hoveredFigure = null;
        hoveredSlot = null;
        bool scrollEnd = false;
        if (firstOpen)
        {
            firstOpen = false;
            if (options.Expand) model.Panel.DetailsExpanded = true;
            scrollEnd = options.ScrollEnd;
            // CI screenshots on the fake backend: the scene's selection, hover and fold, which a pointer would set.
            if (options.FakeBackend && DemoScenes.Find(options.Demo) is { } scene)
            {
                model.Panel.SelectedSubscription = scene.Selected;
                hoveredQuotaRow = scene.HoveredRow;
                quotaFloat = scene.HoveredBadge;
                quotaFoldOpen = scene.FoldOpen;
                model.Panel.Hero = scene.Hero;
                hoveredSlot = scene.HoveredSlot;
                hoveredFigure = scene.ActivityHovered ? VibeUsage.Display.Hero.ActiveTime : scene.HeroHovered ? scene.Hero : (VibeUsage.Display.Hero?)null;
                if (scene.DetailsExpanded) model.Panel.DetailsExpanded = true;
                model.Panel.DistributionMetric = scene.DistributionMetric;
                openRemainder = scene.OpenRemainder;
                if (scene.MenuOpen)
                {
                    model.Panel.FilterMenuOpen = true;
                    submenu = scene.Submenu;
                    if (scene.Submenu == "time" && model.Panel.Range.Period != VibeUsage.Display.Period.Custom) customDraft = null;
                    foreach (var family in scene.ExpandedFamilies) expandedFamilies.Add(family);
                }
                pendingSwitch = scene.SwitchTo;
                scrollEnd |= scene.DetailsExpanded;
            }
        }
        Render();
        scroller.ChangeView(null, 0, null, true);
        if (scrollEnd)
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => scroller.ChangeView(null, scroller.ScrollableHeight, null, true));
        StartClock();
    }

    /// <summary>The panel was hidden.</summary>
    public void OnHidden()
    {
        CloseMenu(redraw: false);
        StopPop();
        CompositionTarget.Rendered -= OnDetailRendered;
        frameClip.Reset();
        clock?.Stop();
        HideTooltip();
    }

    /// <summary>
    /// 「N 分钟前同步」 and the quota pace move on while the panel is up, every
    /// 30 s from the open (Mac: TimelineView every 30 s on the sync line and on
    /// 订阅配额); past midnight the model reads the selected period again once.
    /// </summary>
    private void StartClock()
    {
        if (clock == null)
        {
            clock = DispatcherQueue.CreateTimer();
            clock.Interval = TimeSpan.FromSeconds(30);
            clock.Tick += (_, _) =>
            {
                model.PanelClockTick();
                MoveWithClock();
            };
        }
        clock.Start();
    }

    /// <summary>
    /// A tick of the panel's clock. The modern panel changes words and the bars'
    /// triangles in place and replaces no control, so the keyboard, Narrator, a
    /// pointer on a row, its popover and a moving disclosure carry on (#161);
    /// 近期消耗 is not on the clock, as on the Mac. When 订阅配额's shape changed
    /// (a window passed its reset, a pace alert came or went) the card takes the
    /// change as for a new reading (<see cref="RefreshQuotaCard"/>: rows change
    /// in place, only a new frame draws the card again), but not under an open
    /// filter menu, whose date fields keep what is being typed (the next tick
    /// tries again).
    /// The classic panel changes its words and bars in place the same way
    /// (<see cref="ClassicClockTick"/>); when its usage part moved on to a new hour,
    /// that part alone is drawn again (the header, quotas and footer stay, with a
    /// hover line up on a meter). Past midnight, signed in, the model reads the
    /// selected period again as a new selection (<see cref="AppModel.PanelClockTick"/>),
    /// which draws the whole classic panel.
    /// </summary>
    private void MoveWithClock()
    {
        var now = model.Now;
        if (model.Classic)
        {
            // Keep date controls mounted while the user is editing them (the next tick tries again).
            if (ClassicClockTick(now) || model.Panel.FilterMenuOpen || editingClassicDates) return;
            ShellLog.Write("panel clock: classic usage moved on, drawing the usage part again");
            RefreshClassicUsage();
            return;
        }
        // A new sync state between ticks, which its own event redraws anyway: the footer takes it in place.
        if (!SyncClockTick(now)) RefreshFooter();
        if (QuotaClockTick(now) || model.Panel.FilterMenuOpen) return;
        ShellLog.Write("panel clock: 订阅配额 changed shape");
        RefreshQuotaCard();
    }

    /// <summary>
    /// The panel was activated (keyboard open, a start of the exe): put the
    /// keyboard on the first control so Tab and Esc work; the focus ring only
    /// for keyboard opens.
    /// </summary>
    public void FocusFirst(bool ring)
    {
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            // The first 订阅配额 row, so Shift+Tab reaches the header's last button; else the header.
            string? row = !model.Classic && shownQuota?.Overview.Rows is { Count: > 0 } rows ? "row-" + rows[0].Provider : null;
            string? key = row != null && focusables.ContainsKey(row) ? row : focusables.ContainsKey("web") ? "web" : null;
            if (key == null) return;
            bool ok = focusables[key].Focus(ring ? FocusState.Keyboard : FocusState.Pointer);
            ShellLog.Write($"focus {key} ring={ring} ok={ok}");
        });
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        // The first Esc closes only the filter menu.
        if (model.Panel.FilterMenuOpen)
        {
            CloseMenu();
            return;
        }
        CloseRequested?.Invoke("esc");
    }

    private VibeUsage.Display.Period? pendingSwitch;

    /// <summary>
    /// CI scenes on the fake backend, before the first open: the period (a
    /// custom one is the fixture's range), the filters and the units, which
    /// last for the session.
    /// </summary>
    private void ApplyUsageScene()
    {
        if (model.Classic || !options.FakeBackend || DemoScenes.Find(options.Demo) is not { } scene || model.Demo is not { } demo) return;
        model.Panel.Range = scene.Period == VibeUsage.Display.Period.Custom
            ? demo.Usage.CustomRange(scene.SingleCustomDay)
            : new VibeUsage.Display.UsageRange(scene.Period);
        model.Panel.Filters = new(scene.FilterSources, scene.FilterModels, scene.FilterHosts);
        if (scene.Cny)
        {
            model.Panel.Hero = VibeUsage.Display.Hero.Cost;
            model.Panel.ToggleHeroUnit();
        }
        if (scene.ChineseTokens)
        {
            model.Panel.Hero = VibeUsage.Display.Hero.Token;
            model.Panel.ToggleHeroUnit();
        }
    }

    /// <summary>134r: once the first period's figures are in, pick the scene's next period (whose read does not answer).</summary>
    private void ApplyPendingSwitch()
    {
        if (pendingSwitch is not { } next || model.Figures(model.Now).State != VibeUsage.Display.FiguresState.Current) return;
        pendingSwitch = null;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => model.SelectPeriod(new VibeUsage.Display.UsageRange(next)));
    }

    /// <summary>Logs the first hover, tooltip and scroll of each open (the CI checks them on the non-activated panel).</summary>
    private void Note(string kind, string detail)
    {
        if (notedThisOpen.Add(kind)) ShellLog.Write($"panel {kind} {detail}");
    }
}
