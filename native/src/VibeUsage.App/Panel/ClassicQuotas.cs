using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VibeUsage.App.Settings;
using VibeUsage.App.Shell;
using VibeUsage.App.State;
using VibeUsage.Display;
using Windows.ApplicationModel.DataTransfer;
using B = VibeUsage.Backend;

namespace VibeUsage.App.Panel;

internal sealed partial class PanelWindow
{
    private const double QuotaStep = 248;
    private readonly HashSet<B.Provider> classicExpanded = [];
    private B.Provider? draggingClassicTab;
    private ScrollViewer? quotaStrip;

    /// <summary>What the classic quotas draw from: every subscription in its order, the ones on, the ones reading, the front tab, the cards shown.</summary>
    private sealed record ClassicQuotaView(B.QuotaProduct[] Catalog, B.Provider[] Enabled, IReadOnlySet<B.Provider>? Reading,
        B.Provider[] Order, B.Provider? Active, B.Provider[] Visible);

    private ClassicQuotaView ClassicView()
    {
        var catalog = model.Products;
        var enabled = model.Settings?.SelectedQuotaProductIds ?? Array.Empty<B.Provider>();
        var order = (model.Settings?.QuotaProductOrder ?? Array.Empty<B.Provider>()).Concat(catalog.Select(p => p.Provider))
            .Distinct().Where(p => catalog.Any(product => product.Provider == p)).OrderByDescending(enabled.Contains).ToArray();
        var active = model.Settings?.QuotaSelectedTabId;
        var visible = order.Where(enabled.Contains).ToArray();
        if (active == null || !visible.Contains(active.Value)) active = visible.Length > 0 ? visible[0] : null;
        return new(catalog, enabled, QuotaRefresh.Reading(model.Quotas, enabled), order, active, visible);
    }

    /// <summary>
    /// The classic quotas' frame: the tabs in their order, the cards shown, the display mode, the
    /// error line. Equal across a reading, tabs and cards change in place or one at a time
    /// (<see cref="RefreshClassicQuotasInPlace"/>); different, the quotas are drawn again. A new
    /// front tab only moves the highlight (Mac and the frozen Tauri panel: the strip is not drawn again).
    /// </summary>
    private string ClassicSectionShape(ClassicQuotaView view) =>
        $"{string.Join(",", view.Order)}|{string.Join(",", view.Visible)}|{model.QuotaMode}|{model.ClassicQuotaError}";

    /// <summary>A tab's words (its name, then 未启用, 读取已暂停 or 数据异常) and whether it shows the warning dot.</summary>
    private (string Tip, bool On, bool Warning) ClassicTabState(ClassicQuotaView view, B.Provider p)
    {
        var product = view.Catalog.First(item => item.Provider == p);
        var q = model.Quotas?.Snapshots.FirstOrDefault(s => s.Provider == p);
        var on = view.Enabled.Contains(p);
        bool paused = q?.LiveFailure?.Code is "proxyNotDetected" or "proxyUnsupported" or "proxyUnresolved"
            or "egressRegionUnsupported" or "egressUnconfirmed";
        bool warning = on && view.Reading?.Contains(p) != true && q != null && (q.Status.Kind != "ok" || paused);
        return (product.DisplayName + (!on ? " · 未启用" : warning ? (paused ? " · 读取已暂停" : " · 数据异常") : ""), on, warning);
    }

    private void ClassicDropOn(UIElement target, B.Provider? before, ClassicQuotaView view)
    {
        var (order, enabled) = (view.Order, view.Enabled);
        target.AllowDrop = true;
        target.DragOver += (_, e) => { if (draggingClassicTab != null) e.AcceptedOperation = DataPackageOperation.Move; };
        target.Drop += (_, e) => {
            if (draggingClassicTab is not { } p || before == p) return;
            var group = order.Where(id => enabled.Contains(id) == enabled.Contains(p)).ToArray();
            if (SubscriptionOrder.Move(order, group, p, before) is { } moved)
                model.SaveClassicQuotaView(B.SettingChange.QuotaProductOrder(moved.OrderByDescending(enabled.Contains).ToArray()));
            e.Handled = true;
        };
    }

    private Button ClassicTab(ClassicQuotaView view, B.Provider p, (string Tip, bool On, bool Warning) state)
    {
        var (tip, on, warning) = state;
        var mark = new Grid { Width = 30, Height = 30, Opacity = on ? 1 : .45 };
        mark.Children.Add(Icons.Mark(DisplayMapping.Provider(p), 20, ClassicBrush(Classic.ProviderIcon)));
        if (warning) mark.Children.Add(new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
            Background = ClassicBrush(Classic.TabWarning), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top });
        var tab = Bare(ClassicBox(mark, new Thickness(0), p == view.Active ? Classic.SelectedTab : Classic.Panel, 7,
            p == view.Active ? Classic.SelectedTabBorder : Classic.Panel), "classic-tab-" + p, tip, () => {
            if (!on) { SettingsRequested?.Invoke(new SettingsDestination.Quotas(p)); return; }
            if (quotaStrip is { } strip) ScrollClassicStrip(strip, Array.IndexOf(view.Visible, p));
            PersistLeadingTab(p);
        }, tooltip: tip);
        tab.CanDrag = true;
        tab.DragStarting += (_, e) => { draggingClassicTab = p; e.AllowedOperations = DataPackageOperation.Move; };
        tab.DropCompleted += (_, _) => draggingClassicTab = null;
        ClassicDropOn(tab, p, view);
        return tab;
    }

    private FrameworkElement ClassicQuotas()
    {
        var view = ClassicView();
        var (order, visible, reading) = (view.Order, view.Visible, view.Reading);
        var tabs = Across(6);
        foreach (var drawn in classicCards) FocusKeys.Forget(focusables, drawn.Focus);
        classicTabs.Clear();
        classicCards.Clear();
        classicSectionShape = ClassicSectionShape(view);
        classicFront = view.Active;
        classicCodeScroll = null;
        classicTabRow = tabs;
        classicCardRow = null;
        foreach (var p in order)
        {
            var state = ClassicTabState(view, p);
            var tab = ClassicTab(view, p, state);
            classicTabs.Add(new(state.Tip, tab, (Border)tab.Content));
            tabs.Children.Add(tab);
        }
        var space = new Grid { Background = Theme.Transparent };
        ClassicDropOn(space, null, view);
        var gear = Bare(Icons.Fluent(Icons.Gear, 13, ClassicBrush(Classic.QuotaSettingsIcon)), "gear", "打开订阅配额设置",
            () => SettingsRequested?.Invoke(new SettingsDestination.Quotas()), tooltip: "打开订阅配额设置");
        gear.Width = gear.Height = 30;
        var top = Split(space, gear);
        top.Children.Add(tabs);
        tabs.HorizontalAlignment = HorizontalAlignment.Left;
        var section = Vertical(8, top);
        quotaStrip = null;
        if (visible.Length == 0) return section;
        var row = Across(8);
        classicCardRow = row;
        foreach (var p in visible)
        {
            var card = ClassicProvider(ClassicRaw(p), view.Catalog.First(item => item.Provider == p).DisplayName, reading?.Contains(p) == true);
            classicCards.Add(card);
            row.Children.Add(card.Card);
        }
        var scroll = new ScrollViewer { Content = row, HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        quotaStrip = scroll;
        var initial = Array.IndexOf(visible, view.Active!.Value);
        scroll.Loaded += (_, _) => ScrollClassicStrip(scroll, initial);
        // Mac picks the front tab after the user's own scroll only (AppKit's didLiveScroll): a
        // scroll this code asked for (a tab clicked, the strip drawn) keeps the tab it was for.
        scroll.ViewChanged += (_, e) => {
            if (quotaStrip != scroll) return;
            if (e.IsIntermediate)
            {
                classicCodeScroll = null; // a touchpad or touch pan is the user's
                return;
            }
            if (scroll.ScrollableWidth == 0 || classicPan != null) return;
            // Until a scroll this code asked for gets there, a view change on the way (the last step of
            // a drag the snap took over) is not the user's either.
            if (classicCodeScroll is double asked)
            {
                if (Math.Abs(scroll.HorizontalOffset - Math.Min(asked, scroll.ScrollableWidth)) < 0.5) classicCodeScroll = null;
                return;
            }
            PersistLeadingTab(visible[ClassicClock.FrontCard(scroll.HorizontalOffset, scroll.ScrollableWidth, visible.Length, QuotaStep)]);
        };
        scroll.PointerWheelChanged += (_, e) => {
            classicCodeScroll = null;
            var delta = e.GetCurrentPoint(scroll).Properties.MouseWheelDelta;
            double next = Math.Clamp(scroll.HorizontalOffset - Math.Sign(delta) * QuotaStep, 0, scroll.ScrollableWidth);
            if (next == scroll.HorizontalOffset) return;
            scroll.ChangeView(next, null, null, true);
            e.Handled = true;
        };
        // Dragging the strip with the mouse (the frozen Tauri panel's finishCardsDrag; a touchpad, touch and
        // the wheel are the ScrollViewer's own). The press, move and release are taken even when something
        // marked them handled (handledEventsToo, as the panel's root does): a button in a card marks its press
        // handled, and a drag's release never reached the drag's end (#179). A press on a button in a card
        // (重试, 另有 N 项, a sign-in card) is the button's alone: it takes the keyboard and the pointer at
        // once, and the strip could not take them back, so a drag from it would scroll and click. Elsewhere
        // on a card, past 4 DIP the strip takes the pointer; it scrolls only once it has it.
        scroll.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) => {
            if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse) return;
            if (scroll.ScrollableWidth <= 0 || !e.GetCurrentPoint(scroll).Properties.IsLeftButtonPressed) return;
            if (InButton(e.OriginalSource as DependencyObject, scroll)) return;
            classicCodeScroll = null;
            classicPan = (e.GetCurrentPoint(scroll).Position.X, scroll.HorizontalOffset, false, scroll.HorizontalOffset);
        }), true);
        scroll.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) => {
            if (classicPan is not { } pan) return;
            var point = e.GetCurrentPoint(scroll);
            if (!point.Properties.IsLeftButtonPressed) { classicPan = null; return; }
            // Where the user has dragged the strip to, as far as it scrolls (its offset follows a step behind).
            double to = Math.Clamp(pan.Offset + pan.X - point.Position.X, 0, scroll.ScrollableWidth);
            if (!pan.Moved)
            {
                if (Math.Abs(point.Position.X - pan.X) < 4) return;
                classicPan = (pan.X, pan.Offset, true, to);
                if (!scroll.CapturePointer(e.Pointer))
                {
                    classicPan = null; // another control holds the pointer: not a drag of the strip
                    return;
                }
            }
            else classicPan = (pan.X, pan.Offset, true, to);
            scroll.ChangeView(to, null, null, true);
        }), true);
        // The drag ends on the release, or on the strip losing the pointer it took, whichever comes first
        // (#179: the release never reached the drag's end, so a drag scrolled but neither snapped nor
        // changed the front tab). A press that never dragged (a click, a tap, a move under 4 DIP) changes
        // nothing, as on Mac (didLiveScroll only) and in the frozen panel (finishCardsDrag acts on drag.moved).
        void EndDrag()
        {
            if (classicPan is not { } pan) return;
            classicPan = null;
            if (!pan.Moved) return;
            // The front card is where the user let go, as Mac judges the user's own scroll; the snap to the
            // nearest card is this code's scroll. A drag against the strip's end moved nothing: nothing changes.
            ScrollClassicStrip(scroll, ClassicClock.SnapCard(pan.Last, visible.Length, QuotaStep));
            if (ClassicClock.FrontAfterDrag(pan.Offset, pan.Last, scroll.ScrollableWidth, visible.Length, QuotaStep) is int front)
                PersistLeadingTab(visible[front]);
        }
        scroll.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) => {
            bool held = classicPan?.Moved == true;
            EndDrag();
            if (held) scroll.ReleasePointerCapture(e.Pointer);
        }), true);
        // Only the strip's own capture ending ends a drag: a button losing the pointer to the strip bubbles up here too.
        scroll.PointerCaptureLost += (_, e) => { if (ReferenceEquals(e.OriginalSource, scroll)) EndDrag(); };
        section.Children.Add(scroll);
        if (model.ClassicQuotaError is { } error) section.Children.Add(ClassicText(error, 11, Classic.QuotaError));
        return section;
    }

    /// <summary>A press on the strip: where it started, the strip's offset then, whether it has dragged past 4 DIP, and where it has dragged the strip to.</summary>
    private (double X, double Offset, bool Moved, double Last)? classicPan;

    /// <summary>The element pressed is a button, or inside one, below <paramref name="strip"/>.</summary>
    private static bool InButton(DependencyObject? pressed, DependencyObject strip)
    {
        for (var node = pressed; node != null && !ReferenceEquals(node, strip); node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
            if (node is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) return true;
        return false;
    }

    /// <summary>Where a scroll this code asked for is going (before the strip's end clamps it), until the strip gets there.</summary>
    private double? classicCodeScroll;

    /// <summary>Brings card <paramref name="index"/> to the strip's leading edge, or as far as the strip scrolls.</summary>
    private void ScrollClassicStrip(ScrollViewer scroll, int index)
    {
        double target = Math.Max(0, index) * QuotaStep;
        // Laid out, a scroll that would not move raises nothing to wait for.
        if (scroll.ScrollableWidth == 0 ? target > 0 : Math.Abs(Math.Min(target, scroll.ScrollableWidth) - scroll.HorizontalOffset) >= 0.5)
            classicCodeScroll = target;
        scroll.ChangeView(target, null, null, true);
    }

    private void PersistLeadingTab(B.Provider p)
    {
        if (model.Settings?.QuotaSelectedTabId != p)
            model.SaveClassicQuotaView(B.SettingChange.QuotaSelectedTabId(p));
    }

    private B.Quota ClassicRaw(B.Provider p) => model.Quotas?.Snapshots.FirstOrDefault(s => s.Provider == p) ?? new B.Quota(p, new("noData"));

    /// <summary>The card's words when it is not ok (null when it is), as <see cref="ClassicProvider"/> shows them.</summary>
    private string? ClassicStatusText(B.Quota raw, QuotaSnapshot q, string name, bool reading) =>
        q.Status == QuotaStatus.Ok ? null : ClassicQuota.Status(q, name, reading, model.Detected?.Contains(q.Provider) == true,
            DisplayMapping.Region(model.Settings?.ZCodeQuotaRegion ?? B.ZCodeRegion.BigModel), raw.Status.Message);

    private static bool ClassicSignIn(QuotaSnapshot q, bool reading) => q.Status == QuotaStatus.NoData && q.SignIn != null && !reading;

    /// <summary>What the card draws that only drawing it again changes (<see cref="ClassicClock.CardShape"/>).</summary>
    private string ClassicCardShape(B.Quota raw, string name, bool reading)
    {
        var q = DisplayMapping.Quota(raw);
        return ClassicClock.CardShape(q, name, ClassicSignIn(q, reading), classicExpanded.Contains(raw.Provider),
            ClassicQuota.FiveHourPlaceholder(q, raw.FiveHourNotEnforced), ClassicStatusText(raw, q, name, reading), model.Now);
    }

    private ClassicCardDrawn ClassicProvider(B.Quota raw, string name, bool reading)
    {
        var focusBefore = new Dictionary<string, Control>(focusables);
        var q = DisplayMapping.Quota(raw);
        var title = Across(6, Icons.Mark(q.Provider, 18, ClassicBrush(Classic.ProviderIcon)), ClassicText(name, 13, Classic.Text, true));
        if (q.ResetCreditsCount > 0) title.Children.Add(ClassicText($"重置券 ×{q.ResetCreditsCount}", 9, Classic.ResetCredit));
        var badges = Across(3);
        var spinner = reading ? Icons.Spinner(12, Classic.Spinner) : null;
        if (spinner != null) badges.Children.Add(spinner);
        var meterParts = new List<ClassicMeterDrawn>();
        TextBlock? recordTime = null;
        if (q.PlanLabel is { } plan)
        {
            var pill = ClassicBox(ClassicName(plan, 10, Classic.PlanLabel), new Thickness(7, 2, 7, 2), Classic.PlanFill, 10, stroke: 0);
            pill.MaxWidth = 120;
            ToolTipService.SetToolTip(pill, plan);
            badges.Children.Add(pill);
        }
        var stack = Vertical(10, Split(title, badges));
        bool signIn = ClassicSignIn(q, reading);
        if (q.Status == QuotaStatus.Ok)
        {
            var meters = ClassicQuota.Meters(q).ToArray();
            var rows = Vertical(6);
            if (ClassicQuota.FiveHourPlaceholder(q, raw.FiveHourNotEnforced) is string info)
                rows.Children.Add(Across(6, ClassicMono("5h", 11, Classic.EmptyWindowLabel), ClassicText(info, 11, Classic.EmptyWindowMessage)));
            bool expanded = classicExpanded.Contains(raw.Provider);
            foreach (var m in meters.Take(expanded ? meters.Length : 3)) rows.Children.Add(ClassicMeter(m, ClassicQuota.AccountNote(q), raw.Provider, meterParts));
            if (rows.Children.Count == 0) rows.Children.Add(ClassicText("暂无订阅配额数据", 11, Classic.Hint));
            stack.Children.Add(rows);
            if (meters.Length > 3) stack.Children.Add(ClassicButton(expanded ? "收起" : $"另有 {meters.Length - 3} 项",
                "quota-fold-" + raw.Provider, () => { if (!classicExpanded.Remove(raw.Provider)) classicExpanded.Add(raw.Provider); Render(); },
                Classic.MeterDisclosure));
        }
        else
        {
            var text = ClassicText(ClassicStatusText(raw, q, name, reading)!, 11, Classic.SecondaryText);
            text.TextWrapping = TextWrapping.Wrap;
            stack.Children.Add(q.Status is QuotaStatus.NoData ? text : Split(text, ClassicButton("重试", "retry-" + raw.Provider,
                () => model.RefreshQuotas(q.Provider == Provider.Codex ? q.Provider : null), Classic.RetryLabel, Classic.RetryFill, radius: 12)));
        }
        if (ClassicQuota.Source(q) is string note)
        {
            var text = ClassicText(note, 10, Classic.SourceNote);
            text.TextWrapping = TextWrapping.Wrap;
            stack.Children.Add(text);
        }
        if (q.Status == QuotaStatus.Ok && q.Source == QuotaSource.DesktopRecord && q.DataAsOf is { } at)
            stack.Children.Add(recordTime = ClassicText(RecordTimeText(at), 10, Classic.DataAsOf));
        var face = ClassicBox(stack, new Thickness(12, 11, 12, 11));
        FrameworkElement card = signIn ? Bare(face, "cursor-signin", q.SignIn == CursorSignIn.Required ? "需要登录 Cursor" : "Cursor 登录已失效",
            () => SettingsRequested?.Invoke(new SettingsDestination.Quotas(B.Provider.Cursor, SignIn: true))) : face;
        card.Width = QuotaStep - 8;
        return new(ClassicCardShape(raw, name, reading), card, badges, recordTime, meterParts.ToArray(), FocusKeys.Added(focusBefore, focusables))
            { Spinner = spinner };
    }

    private static string RecordTimeText(DateTimeOffset at) => "记录时间 " + at.LocalDateTime.ToString("G");

    /// <summary>
    /// A drawn meter's parts that move with the panel's clock or a reading: its bar and figure,
    /// the elapsed bar (track and fill), the hover lines; the meter, its account line and colour they show now.
    /// </summary>
    private sealed class ClassicMeterDrawn(QuotaMeter meter, string? account, QuotaDisplayMode mode, uint color, (Border Track, Border Fill) bar, TextBlock figure,
        (Border Track, Border Fill)? elapsed, ToolTip tip)
    {
        public QuotaMeter Meter { get; set; } = meter;
        public string? Account { get; set; } = account;
        public QuotaDisplayMode Mode { get; } = mode;
        public uint Color { get; set; } = color;
        public (Border Track, Border Fill) Bar { get; } = bar;
        public TextBlock Figure { get; } = figure;
        public (Border Track, Border Fill)? Elapsed { get; } = elapsed;
        public ToolTip Tip { get; } = tip;
    }
    private readonly List<ClassicMeterDrawn> classicClockMeters = [];

    /// <summary>A drawn card: its shape (<see cref="ClassicCardShape"/>), the element, its badges and reading spinner, its record time, its meters.</summary>
    private sealed record ClassicCardDrawn(string Shape, FrameworkElement Card, StackPanel Badges, TextBlock? RecordTime, ClassicMeterDrawn[] Meters,
        KeyValuePair<string, Control>[] Focus)
    {
        public FrameworkElement? Spinner { get; set; }
    }

    /// <summary>A drawn tab: its words, which carry its state (<see cref="ClassicTabState"/>), the button and its box (the front tab's highlight).</summary>
    private sealed record ClassicTabDrawn(string Shape, Button Tab, Border Box);

    /// <summary>The classic quotas as drawn, for a reading to change in place: the frame, the tab row and its tabs, the card row and its cards.</summary>
    private string? classicSectionShape;
    /// <summary>The tab drawn as the front one.</summary>
    private B.Provider? classicFront;
    private StackPanel? classicTabRow, classicCardRow;
    private readonly List<ClassicTabDrawn> classicTabs = [];
    private readonly List<ClassicCardDrawn> classicCards = [];

    /// <summary>A bar's fill as wide as <paramref name="pct"/> of its track, kept in its Tag so the clock can move it.</summary>
    private static void FillTo(Border track, Border fill, double pct)
    {
        fill.Tag = pct;
        if (track.ActualWidth > 0) fill.Width = track.ActualWidth * Math.Clamp(pct, 0, 100) / 100;
    }

    private Grid ClassicMeter(QuotaMeter meter, string? account, B.Provider provider, List<ClassicMeterDrawn> drawn)
    {
        var w = meter.Window;
        var mode = model.QuotaMode;
        var now = model.Now;
        var quotaText = ClassicQuota.PercentText(w.Utilization, mode);
        uint color = Classic.QuotaColor(w.Utilization);
        (Border Track, Border Fill) Bar(double pct, double height, uint fill, uint trackFill)
        {
            var inner = new Border { Background = ClassicBrush(fill), Height = height, CornerRadius = new CornerRadius(height),
                HorizontalAlignment = HorizontalAlignment.Left, Tag = pct };
            var track = ClassicBox(inner, new Thickness(0), trackFill, height, stroke: 0);
            track.SizeChanged += (_, _) => inner.Width = track.ActualWidth * Math.Clamp((double)inner.Tag, 0, 100) / 100;
            return (track, inner);
        }
        var bar = Bar(mode.Percent(w.Utilization), 6, color, Classic.QuotaTrack);
        var bars = Vertical(2, bar.Track);
        bars.VerticalAlignment = VerticalAlignment.Center;
        (Border Track, Border Fill)? elapsedBar = null;
        if (ClassicClock.Elapsed(w, now) is double elapsed)
        {
            elapsedBar = Bar(mode.Percent(elapsed), 3, Classic.Elapsed, Classic.ElapsedTrack);
            bars.Children.Add(elapsedBar.Value.Track);
        }
        var figure = ClassicMono(quotaText, 12, color, 500);
        var row = Split(bars, figure);
        var label = ClassicMono(meter.Label, 11, Classic.WindowLabel, 500);
        label.Width = 40;
        row.ColumnDefinitions.Insert(0, new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(bars, 1);
        Grid.SetColumn((FrameworkElement)row.Children[1], 2);
        row.Children.Add(label);
        row.Height = 16;
        // Under the row, as Mac's classic tooltip hangs below it, rather than over the card's title and the tabs
        // (WinUI flips it above when it does not fit below). Across, WinUI centres a pointer's tooltip on the
        // pointer and takes no placement of ours (a placement rectangle moved it down only, #179); Mac starts
        // it at the row's left.
        var tip = new ToolTip { Content = ClassicClock.Tip(meter, mode, now, account), Placement = Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Bottom };
        // The first meter hover line up and the first to close in each open, for the CI's hover
        // checks: kinds of their own, so a tab's tooltip (one comes up when a tab takes the keyboard)
        // does not take the panel's first 「tooltip」 line; keyed by the card and the meter's place
        // on it, not by the reading's own label.
        string key = $"classic-meter-{provider}-{drawn.Count}";
        tip.Opened += (_, _) => Note("meter-tooltip", key);
        tip.Closed += (_, _) => Note("meter-tooltip-closed", key);
        ToolTipService.SetToolTip(row, tip);
        var parts = new ClassicMeterDrawn(meter, account, mode, color, bar, figure, elapsedBar, tip);
        classicClockMeters.Add(parts);
        drawn.Add(parts);
        return row;
    }

    /// <summary>
    /// A drawn meter shows <paramref name="meter"/> at <paramref name="now"/>, in place: its bar,
    /// figure and colour, the elapsed bar, the hover lines (an open one keeps showing, with the new lines).
    /// </summary>
    private void SetClassicMeter(ClassicMeterDrawn drawn, QuotaMeter meter, string? account, DateTimeOffset now)
    {
        var w = meter.Window;
        drawn.Meter = meter;
        drawn.Account = account;
        uint color = Classic.QuotaColor(w.Utilization);
        if (color != drawn.Color)
        {
            drawn.Color = color;
            drawn.Bar.Fill.Background = ClassicBrush(color);
            drawn.Figure.Foreground = ClassicBrush(color);
        }
        FillTo(drawn.Bar.Track, drawn.Bar.Fill, drawn.Mode.Percent(w.Utilization));
        var figure = ClassicQuota.PercentText(w.Utilization, drawn.Mode);
        if (drawn.Figure.Text != figure) drawn.Figure.Text = figure;
        if (drawn.Elapsed is { } bar && ClassicClock.Elapsed(w, now) is double elapsed)
            FillTo(bar.Track, bar.Fill, drawn.Mode.Percent(elapsed));
        var lines = ClassicClock.Tip(meter, drawn.Mode, now, account);
        if (!Equals(drawn.Tip.Content, lines)) drawn.Tip.Content = lines;
    }

    /// <summary>A tick of the panel's clock on the classic quotas: each elapsed bar widens and the hover lines take the new time, in place.</summary>
    private void ClassicMetersClockTick(DateTimeOffset now)
    {
        foreach (var drawn in classicClockMeters) SetClassicMeter(drawn, drawn.Meter, drawn.Account, now);
    }

    /// <summary>
    /// A reading on the classic quotas, in place where it can be (#164 drew them all again, closing
    /// a hover line; Mac's classic panel, like the frozen Tauri one, changes only what differs).
    /// With the same frame (<see cref="ClassicSectionShape"/>), a card whose shape held takes the new
    /// figures, bars, hover lines, spinner and record time on its own controls; a tab whose words
    /// changed, or a card whose shape changed, is drawn again alone. Null when the frame changed (the
    /// quotas are drawn again); otherwise how many tabs and cards were drawn again.
    /// </summary>
    private int? RefreshClassicQuotasInPlace(string? previousKey, bool previousKeyboard)
    {
        if (classicSectionShape == null || classicTabRow is not { } tabRow) return null;
        var view = ClassicView();
        if (ClassicSectionShape(view) != classicSectionShape || classicTabs.Count != view.Order.Length || classicCards.Count != view.Visible.Length
            || (view.Visible.Length > 0) != (classicCardRow != null)) return null;
        var redrawn = new List<string>();
        bool hadFocus = false;
        if (view.Active != classicFront)
        {
            // A new front tab (clicked, or the strip scrolled): the highlight moves, nothing is drawn again.
            classicFront = view.Active;
            for (int i = 0; i < view.Order.Length; i++)
            {
                bool front = view.Order[i] == view.Active;
                classicTabs[i].Box.Background = ClassicBrush(front ? Classic.SelectedTab : Classic.Panel);
                classicTabs[i].Box.BorderBrush = ClassicBrush(front ? Classic.SelectedTabBorder : Classic.Panel);
            }
            ShellLog.Write($"classic quotas: front {view.Active}");
        }
        for (int i = 0; i < view.Order.Length; i++)
        {
            var p = view.Order[i];
            var state = ClassicTabState(view, p);
            if (state.Tip == classicTabs[i].Shape) continue;
            hadFocus |= HasFocusWithin(classicTabs[i].Tab);
            var tab = ClassicTab(view, p, state);
            tabRow.Children.RemoveAt(i);
            tabRow.Children.Insert(i, tab);
            classicTabs[i] = new(state.Tip, tab, (Border)tab.Content);
            redrawn.Add("tab " + p);
        }
        var now = model.Now;
        for (int i = 0; i < view.Visible.Length; i++)
        {
            var p = view.Visible[i];
            var raw = ClassicRaw(p);
            string name = view.Catalog.First(item => item.Provider == p).DisplayName;
            bool reading = view.Reading?.Contains(p) == true;
            var drawn = classicCards[i];
            if (ClassicCardShape(raw, name, reading) == drawn.Shape)
            {
                UpdateClassicCard(drawn, raw, reading, now);
                continue;
            }
            hadFocus |= HasFocusWithin(drawn.Card);
            foreach (var meter in drawn.Meters) classicClockMeters.Remove(meter);
            // Its buttons leave with it: a key the new card does not register again is not found later.
            FocusKeys.Forget(focusables, drawn.Focus);
            var card = ClassicProvider(raw, name, reading);
            classicCardRow!.Children.RemoveAt(i);
            classicCardRow.Children.Insert(i, card.Card);
            classicCards[i] = card;
            redrawn.Add("card " + p);
        }
        if (redrawn.Count > 0) ShellLog.Write($"classic quotas: drawn again alone {string.Join(", ", redrawn)}");
        if (hadFocus) RestoreFocus(previousKey, previousKeyboard);
        return redrawn.Count;
    }

    /// <summary>A card whose shape held takes a reading on its own controls: the spinner on or off, the meters, the record time.</summary>
    private void UpdateClassicCard(ClassicCardDrawn drawn, B.Quota raw, bool reading, DateTimeOffset now)
    {
        if (reading && drawn.Spinner == null)
        {
            drawn.Spinner = Icons.Spinner(12, Classic.Spinner);
            drawn.Badges.Children.Insert(0, drawn.Spinner);
        }
        else if (!reading && drawn.Spinner is { } spinner)
        {
            drawn.Badges.Children.Remove(spinner);
            drawn.Spinner = null;
        }
        var q = DisplayMapping.Quota(raw);
        // The same shape lists the same meters in the same order.
        var meters = q.Status == QuotaStatus.Ok ? ClassicQuota.Meters(q).ToArray() : Array.Empty<QuotaMeter>();
        for (int i = 0; i < drawn.Meters.Length && i < meters.Length; i++) SetClassicMeter(drawn.Meters[i], meters[i], ClassicQuota.AccountNote(q), now);
        if (drawn.RecordTime is { } text && q.DataAsOf is { } at && text.Text != RecordTimeText(at)) text.Text = RecordTimeText(at);
    }
}
