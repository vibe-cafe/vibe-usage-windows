using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VibeUsage.App.Settings;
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

    private FrameworkElement ClassicQuotas()
    {
        var catalog = model.Products;
        var enabled = model.Settings?.SelectedQuotaProductIds ?? Array.Empty<B.Provider>();
        var reading = QuotaRefresh.Reading(model.Quotas, enabled);
        var order = (model.Settings?.QuotaProductOrder ?? Array.Empty<B.Provider>()).Concat(catalog.Select(p => p.Provider))
            .Distinct().Where(p => catalog.Any(product => product.Provider == p)).OrderByDescending(enabled.Contains).ToArray();
        var active = model.Settings?.QuotaSelectedTabId;
        var visible = order.Where(enabled.Contains).ToArray();
        if (active == null || !visible.Contains(active.Value)) active = visible.Length > 0 ? visible[0] : null;
        var tabs = Across(6);
        void DropOn(UIElement target, B.Provider? before)
        {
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
        foreach (var p in order)
        {
            var product = catalog.First(item => item.Provider == p);
            var q = model.Quotas?.Snapshots.FirstOrDefault(s => s.Provider == p);
            var on = enabled.Contains(p);
            bool paused = q?.LiveFailure?.Code is "proxyNotDetected" or "proxyUnsupported" or "egressRegionUnsupported" or "egressUnconfirmed";
            bool warning = on && reading?.Contains(p) != true && q != null && (q.Status.Kind != "ok" || paused);
            var tip = product.DisplayName + (!on ? " · 未启用" : warning ? (paused ? " · 读取已暂停" : " · 数据异常") : "");
            var mark = new Grid { Width = 30, Height = 30, Opacity = on ? 1 : .45 };
            mark.Children.Add(Icons.Mark(DisplayMapping.Provider(p), 20, ClassicBrush(Classic.ProviderIcon)));
            if (warning) mark.Children.Add(new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
                Background = ClassicBrush(Classic.TabWarning), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top });
            var tab = Bare(ClassicBox(mark, new Thickness(0), p == active ? Classic.SelectedTab : Classic.Panel, 7,
                p == active ? Classic.SelectedTabBorder : Classic.Panel), "classic-tab-" + p, tip, () => {
                if (!on) { SettingsRequested?.Invoke(new SettingsDestination.Quotas(p)); return; }
                quotaStrip?.ChangeView(Array.IndexOf(visible, p) * QuotaStep, null, null, true);
                PersistLeadingTab(p);
            }, tooltip: tip);
            tab.CanDrag = true;
            tab.DragStarting += (_, e) => { draggingClassicTab = p; e.AllowedOperations = DataPackageOperation.Move; };
            tab.DropCompleted += (_, _) => draggingClassicTab = null;
            DropOn(tab, p);
            tabs.Children.Add(tab);
        }
        var space = new Grid { Background = Theme.Transparent };
        DropOn(space, null);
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
        foreach (var p in visible)
        {
            var q = model.Quotas?.Snapshots.FirstOrDefault(s => s.Provider == p) ?? new B.Quota(p, new("noData"));
            var card = ClassicProvider(q, catalog.First(item => item.Provider == p).DisplayName, reading?.Contains(p) == true);
            card.Width = QuotaStep - 8;
            row.Children.Add(card);
        }
        var scroll = new ScrollViewer { Content = row, HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        quotaStrip = scroll;
        var initial = Array.IndexOf(visible, active!.Value);
        scroll.Loaded += (_, _) => scroll.ChangeView(initial * QuotaStep, null, null, true);
        scroll.ViewChanged += (_, e) => {
            if (quotaStrip != scroll || e.IsIntermediate || scroll.ScrollableWidth == 0 || classicPan != null) return;
            var index = Math.Clamp((int)Math.Round(scroll.HorizontalOffset / QuotaStep), 0, visible.Length - 1);
            PersistLeadingTab(visible[index]);
        };
        scroll.PointerWheelChanged += (_, e) => {
            var delta = e.GetCurrentPoint(scroll).Properties.MouseWheelDelta;
            double next = Math.Clamp(scroll.HorizontalOffset - Math.Sign(delta) * QuotaStep, 0, scroll.ScrollableWidth);
            if (next == scroll.HorizontalOffset) return;
            scroll.ChangeView(next, null, null, true);
            e.Handled = true;
        };
        scroll.PointerPressed += (_, e) => {
            if (scroll.ScrollableWidth <= 0 || !e.GetCurrentPoint(scroll).Properties.IsLeftButtonPressed) return;
            classicPan = (e.GetCurrentPoint(scroll).Position.X, scroll.HorizontalOffset);
        };
        scroll.PointerMoved += (_, e) => {
            if (classicPan is not { } pan) return;
            var point = e.GetCurrentPoint(scroll);
            if (!point.Properties.IsLeftButtonPressed) { classicPan = null; return; }
            if (Math.Abs(point.Position.X - pan.X) < 4) return;
            scroll.CapturePointer(e.Pointer);
            scroll.ChangeView(pan.Offset + pan.X - point.Position.X, null, null, true);
        };
        scroll.PointerReleased += (_, e) => {
            if (classicPan == null) return;
            classicPan = null;
            scroll.ReleasePointerCapture(e.Pointer);
            var index = Math.Clamp((int)Math.Round(scroll.HorizontalOffset / QuotaStep), 0, visible.Length - 1);
            scroll.ChangeView(index * QuotaStep, null, null, true);
            PersistLeadingTab(visible[index]);
        };
        scroll.PointerCaptureLost += (_, _) => classicPan = null;
        section.Children.Add(scroll);
        if (model.ClassicQuotaError is { } error) section.Children.Add(ClassicText(error, 11, Classic.QuotaError));
        return section;
    }

    private (double X, double Offset)? classicPan;
    private void PersistLeadingTab(B.Provider p)
    {
        if (model.Settings?.QuotaSelectedTabId != p)
            model.SaveClassicQuotaView(B.SettingChange.QuotaSelectedTabId(p));
    }

    private FrameworkElement ClassicProvider(B.Quota raw, string name, bool reading)
    {
        var q = DisplayMapping.Quota(raw);
        var title = Across(6, Icons.Mark(q.Provider, 18, ClassicBrush(Classic.ProviderIcon)), ClassicText(name, 13, Classic.Text, true));
        if (q.ResetCreditsCount > 0) title.Children.Add(ClassicText($"重置券 ×{q.ResetCreditsCount}", 9, Classic.ResetCredit));
        var badges = Across(3);
        if (reading) badges.Children.Add(Icons.Spinner(12, Classic.Spinner));
        if (q.PlanLabel is { } plan)
        {
            var pill = ClassicBox(ClassicName(plan, 10, Classic.PlanLabel), new Thickness(7, 2, 7, 2), Classic.PlanFill, 10, stroke: 0);
            pill.MaxWidth = 120;
            ToolTipService.SetToolTip(pill, plan);
            badges.Children.Add(pill);
        }
        var stack = Vertical(10, Split(title, badges));
        bool signIn = q.Status == QuotaStatus.NoData && q.SignIn != null && !reading;
        if (q.Status == QuotaStatus.Ok)
        {
            var meters = ClassicQuota.Meters(q).ToArray();
            var rows = Vertical(6);
            if (ClassicQuota.FiveHourPlaceholder(q, raw.FiveHourNotEnforced) is string info)
                rows.Children.Add(Across(6, ClassicMono("5h", 11, Classic.EmptyWindowLabel), ClassicText(info, 11, Classic.EmptyWindowMessage)));
            bool expanded = classicExpanded.Contains(raw.Provider);
            foreach (var m in meters.Take(expanded ? meters.Length : 3)) rows.Children.Add(ClassicMeter(m));
            if (rows.Children.Count == 0) rows.Children.Add(ClassicText("暂无订阅配额数据", 11, Classic.Hint));
            stack.Children.Add(rows);
            if (meters.Length > 3) stack.Children.Add(ClassicButton(expanded ? "收起" : $"另有 {meters.Length - 3} 项",
                "quota-fold-" + raw.Provider, () => { if (!classicExpanded.Remove(raw.Provider)) classicExpanded.Add(raw.Provider); Render(); },
                Classic.MeterDisclosure));
        }
        else
        {
            string message = ClassicQuota.Status(q, name, reading, model.Detected?.Contains(q.Provider) == true,
                DisplayMapping.Region(model.Settings?.ZCodeQuotaRegion ?? B.ZCodeRegion.BigModel), raw.Status.Message);
            var text = ClassicText(message, 11, Classic.SecondaryText);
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
        if (q.Status == QuotaStatus.Ok && q.SourceLabel != null && q.DataAsOf is { } at)
            stack.Children.Add(ClassicText("记录时间 " + at.LocalDateTime.ToString("G"), 10, Classic.DataAsOf));
        var face = ClassicBox(stack, new Thickness(12, 11, 12, 11));
        return signIn ? Bare(face, "cursor-signin", q.SignIn == CursorSignIn.Required ? "需要登录 Cursor" : "Cursor 登录已失效",
            () => SettingsRequested?.Invoke(new SettingsDestination.Quotas(B.Provider.Cursor, SignIn: true))) : face;
    }

    /// <summary>A drawn meter's parts that move with the panel's clock: the elapsed bar (its track and fill) and the hover lines.</summary>
    private sealed record ClassicMeterClock(QuotaMeter Meter, QuotaDisplayMode Mode, (Border Track, Border Fill)? Elapsed, ToolTip Tip);
    private readonly List<ClassicMeterClock> classicClockMeters = [];

    /// <summary>A bar's fill as wide as <paramref name="pct"/> of its track, kept in its Tag so the clock can move it.</summary>
    private static void FillTo(Border track, Border fill, double pct)
    {
        fill.Tag = pct;
        if (track.ActualWidth > 0) fill.Width = track.ActualWidth * Math.Clamp(pct, 0, 100) / 100;
    }

    private Grid ClassicMeter(QuotaMeter meter)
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
        var bars = Vertical(2, Bar(mode.Percent(w.Utilization), 6, color, Classic.QuotaTrack).Track);
        bars.VerticalAlignment = VerticalAlignment.Center;
        (Border Track, Border Fill)? elapsedBar = null;
        if (ClassicClock.Elapsed(w, now) is double elapsed)
        {
            elapsedBar = Bar(mode.Percent(elapsed), 3, Classic.Elapsed, Classic.ElapsedTrack);
            bars.Children.Add(elapsedBar.Value.Track);
        }
        var row = Split(bars, ClassicMono(quotaText, 12, color, 500));
        var label = ClassicMono(meter.Label, 11, Classic.WindowLabel, 500);
        label.Width = 40;
        row.ColumnDefinitions.Insert(0, new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(bars, 1);
        Grid.SetColumn((FrameworkElement)row.Children[1], 2);
        row.Children.Add(label);
        row.Height = 16;
        var tip = new ToolTip { Content = ClassicClock.Tip(meter, mode, now) };
        ToolTipService.SetToolTip(row, tip);
        classicClockMeters.Add(new(meter, mode, elapsedBar, tip));
        return row;
    }

    /// <summary>A tick of the panel's clock on the classic quotas: each elapsed bar widens and the hover lines take the new time, in place.</summary>
    private void ClassicMetersClockTick(DateTimeOffset now)
    {
        foreach (var drawn in classicClockMeters)
        {
            if (drawn.Elapsed is { } bar && ClassicClock.Elapsed(drawn.Meter.Window, now) is double elapsed)
                FillTo(bar.Track, bar.Fill, drawn.Mode.Percent(elapsed));
            var lines = ClassicClock.Tip(drawn.Meter, drawn.Mode, now);
            if (!Equals(drawn.Tip.Content, lines)) drawn.Tip.Content = lines;
        }
    }
}
