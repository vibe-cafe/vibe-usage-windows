using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using VibeUsage.App.Shell;
using VibeUsage.Display;
using Windows.Foundation;

namespace VibeUsage.App.Panel;

/// <summary>
/// The 订阅配额 card (Mac <c>ModernQuotaCard.swift</c>, <c>ModernQuotaRows.swift</c>):
/// one row per enabled subscription in the order Settings keeps, the first
/// three and 「› 其余 N 个」 from five on, the empty state and 「刷新额度」.
/// A row is its icon (with a corner badge when it needs a look), its name and
/// its 5h and 7d bars; pointing at a row hangs its popover below the icon,
/// a click filters 近期消耗 to it. Every word, number and rule comes from
/// <see cref="QuotaPanelDisplay"/>; this file lays it out at the Mac's sizes.
/// Hover and the open fold are view state.
/// </summary>
internal sealed partial class PanelWindow
{
    private const double RowNameLine = 15, RowBarLine = 13, RowHeight = RowNameLine + RowBarLine;
    private const double TileSize = 26, TileGlyph = 19, BadgeDot = 9;
    private const double NameWidth = 116, MeterGap = 25;
    private static double CardContentWidth => Theme.PanelWidth - 2 * Theme.CardInset - 2 * Theme.CardPadding;

    /// <summary>The row under the pointer or the keyboard (its light band).</summary>
    private Provider? hoveredQuotaRow;
    /// <summary>Whose popover is up: a row, or the first folded row for the 「其余 N 个」 popover.</summary>
    private Provider? quotaFloat;
    /// <summary>
    /// Which popover that is: 「其余 N 个」's summary (true) or the row's own (false). Said
    /// outright by whoever hangs it, since while the box opens or closes the first folded
    /// row is laid out in the card and its owner alone no longer tells; null (a CI scene's
    /// preset) decides by whether the owner is a row of the card.
    /// </summary>
    private bool? quotaSummary;
    private bool quotaFoldOpen;
    private QuotaPanelDisplay? shownQuota;
    private readonly Canvas overlay = new() { IsHitTestVisible = false };
    private readonly Dictionary<Provider, (FrameworkElement Row, FrameworkElement Tile, Canvas Layer)> quotaRows = [];
    private FrameworkElement? quotaFoldAnchor, quotaFoldRow;
    /// <summary>The lit row or popover follows the keyboard, not the pointer.</summary>
    private bool quotaHoverByKeyboard;
    private FrameworkElement? tooltipBlock;
    private Canvas? quotaUnderlay;
    private Border? hoverBand, selectBand;

    /// <summary>A popover is up (rebuilds and scrolling put it back on its row).</summary>
    private Provider? tooltip => quotaFloat;

    // -- card -----------------------------------------------------------------------------------

    private UIElement QuotaCard(QuotaPanelDisplay quota)
    {
        shownQuota = quota;
        shownQuotaShape = QuotaClock.Shape(quota, model.QuotasBusy, quotaFoldOpen || foldMoving);
        shownQuotaStructure = QuotaClock.Structure(quota, quotaFoldOpen || foldMoving);
        quotaClockRows.Clear();
        quotaRefreshButton = null;
        quotaFoldButton = null;
        quotaRows.Clear();
        quotaFoldAnchor = quotaFoldRow = null;
        hoverBand = selectBand = null;
        quotaUnderlay = new Canvas { IsHitTestVisible = false };
        if (quota.Overview.Remainder == null) quotaFoldOpen = foldMoving = false;
        UIElement body = quota.IsEmpty ? QuotaEmpty() : QuotaRows(quota);
        return CardFrame("订阅配额", body, quota.IsEmpty ? null : RefreshButton(quota), quotaUnderlay);
    }

    /// <summary>
    /// Before the old tree comes down: events the old rows raise while they go
    /// (pointer, focus) then find no live row and change nothing.
    /// </summary>
    private void DetachQuotaRows()
    {
        quotaClockRows.Clear();
        quotaRows.Clear();
        quotaFoldAnchor = quotaFoldRow = null;
    }

    /// <summary>「显示订阅配额」 is off: no card, so no rows to light, focus or hang a popover on.</summary>
    private void ForgetQuotaCard()
    {
        shownQuota = null;
        DetachQuotaRows();
        hoveredQuotaRow = null;
        HideTooltip();
    }

    /// <summary>「刷新额度」 reads every enabled subscription; it spins while any of them reads and waits for the backend to be idle.</summary>
    private Button RefreshButton(QuotaPanelDisplay quota)
    {
        var box = new Grid { Width = 14, Height = 14, Background = Theme.Transparent };
        // The icon lights under the pointer; the spinner does not.
        var b = Bare(box, "refresh", "刷新额度", () => model.RefreshQuotas(null),
            Lights(Theme.Secondary, brush => { if (quotaRefreshIcon != null) QuotaIcons.Paint(quotaRefreshIcon, brush); }), "刷新额度");
        b.HorizontalAlignment = HorizontalAlignment.Right;
        quotaRefreshButton = b;
        quotaRefreshBox = box;
        quotaRefreshSpinning = null;
        ShapeRefreshButton(quota);
        return b;
    }

    /// <summary>「刷新额度」 as drawn, which a reading starting or ending turns in place (#163).</summary>
    private Button? quotaRefreshButton;
    private Grid? quotaRefreshBox;
    private Canvas? quotaRefreshIcon;
    private bool? quotaRefreshSpinning;

    /// <summary>The spinner while any subscription reads, the icon otherwise; waiting while the backend reads.</summary>
    private void ShapeRefreshButton(QuotaPanelDisplay quota)
    {
        if (quotaRefreshButton is not { } b || quotaRefreshBox is not { } box) return;
        if (quotaRefreshSpinning != quota.IsRefreshing)
        {
            box.Children.Clear();
            quotaRefreshIcon = quota.IsRefreshing ? null : QuotaIcons.Refresh(Theme.Secondary);
            box.Children.Add(quotaRefreshIcon ?? (UIElement)Icons.Spinner(13));
            quotaRefreshSpinning = quota.IsRefreshing;
        }
        AutomationProperties.SetItemStatus(b, quota.IsRefreshing ? "正在读取" : "");
        SetWaiting(b, model.QuotasBusy);
        b.Opacity = b.IsEnabled ? 1 : 0.5;
    }

    // -- empty (06) -----------------------------------------------------------------------------

    /// <summary>The title and the way to Settings, nothing else (Mac <c>ModernQuotaEmptyState</c>).</summary>
    private UIElement QuotaEmpty()
    {
        var stack = new StackPanel { Margin = new Thickness(0, -4, 0, 2) };
        var title = new Grid { Height = 18 };
        title.Children.Add(Theme.AtBaseline(Theme.T("还没有要看的订阅", 13, Face.Text, Wt.Medium, Theme.Text), Theme.BaselineIn(18, (13, Face.Text))));
        stack.Children.Add(title);
        var label = Theme.T("去设置", 13, Face.Text, Wt.Regular, Theme.Text);
        // The text's line box, rounded to whole DIPs like the rest of the card.
        double line = Math.Round(Theme.LineHeight(13, Face.Text));
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 + QuotaIcons.ChevronBearing, Height = line };
        content.Children.Add(Sized(Theme.AtBaseline(label, Theme.Ascent(13, Face.Text)), line));
        content.Children.Add(QuotaIcons.ChevronRight(Theme.Solid(Theme.TextC(0.7))));
        var go = Bare(content, "empty-settings", "去设置", () => SettingsRequested?.Invoke(new Settings.SettingsDestination.Quotas()));
        go.Margin = new Thickness(0, 12, 0, 0);
        stack.Children.Add(go);
        return stack;
    }

    // -- rows (01–05, 07) -----------------------------------------------------------------------

    private UIElement QuotaRows(QuotaPanelDisplay quota)
    {
        var overview = quota.Overview;
        var stack = new StackPanel();
        double gap = overview.Gap;
        for (int i = 0; i < overview.Rows.Count; i++)
        {
            if (i > 0) stack.Children.Add(new Grid { Height = gap });
            stack.Children.Add(QuotaRow(overview.Rows[i], quota, gap, quotaUnderlay!));
        }
        if (overview.Remainder is { } fold)
        {
            stack.Children.Add(new Grid { Height = gap });
            stack.Children.Add(FoldRow(fold, gap));
            foldBox = null;
            if (quotaFoldOpen || foldMoving)
            {
                // The folded rows in a box sunk into the card, reaching 8 DIP past the rows on both sides.
                // Opening or closing, the box takes the height on screen and clips its rows.
                // Closing, it takes no pointer: a row shrinking away hangs no popover.
                var box = new Grid { Margin = new Thickness(-8, 4, -8, 0), IsHitTestVisible = quotaFoldOpen };
                var layer = new Canvas { IsHitTestVisible = false };
                var rows = new StackPanel { Margin = new Thickness(8, 6, 8, 6) };
                for (int i = 0; i < fold.HiddenRows.Count; i++)
                {
                    if (i > 0) rows.Children.Add(new Grid { Height = gap });
                    rows.Children.Add(QuotaRow(fold.HiddenRows[i], quota, gap, layer));
                }
                box.Children.Add(Disclosure.InsetWell());
                box.Children.Add(layer);
                box.Children.Add(rows);
                box.SizeChanged += (_, e) => box.Clip = foldMoving ? new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) } : null;
                stack.Children.Add(box);
                foldBox = box;
                foldProviders = fold.Providers;
                ShapeFoldBox();
            }
        }
        else
        {
            // Mac pads 1.5 pt; 2 keeps the card a whole number of DIPs, so the panel's
            // edges and the header's buttons land on whole pixels at 150 %.
            stack.Padding = new Thickness(0, 0, 0, 2);
        }
        return stack;
    }

    /// <summary>
    /// One subscription: the 26 DIP tile with its mark and badge, the name in
    /// a 116 DIP column, then the bars 25 DIP apart filling the rest. Its
    /// target reaches half the gap above and below, so the gaps click too.
    /// With a choice of subscriptions it is a button (a click picks it, again
    /// shows everything); alone it is a row Narrator reads. Pointing at it,
    /// or the keyboard on it, lights it and hangs its popover.
    /// </summary>
    private FrameworkElement QuotaRow(QuotaSubscriptionDisplay row, QuotaPanelDisplay quota, double gap, Canvas layer)
    {
        var provider = row.Provider;
        double reach = (gap - 1) / 2;
        var g = new Grid { Width = CardContentWidth, Height = RowHeight + 2 * reach, Background = Theme.Transparent };
        g.Children.Add(RowInside(row, reach, out var tile, out var paces));

        string spoken = row.AccessibilityLabel(TimeZoneInfo.Local);
        bool selected = quota.Selected == provider;
        Control target;
        if (quota.Selectable)
        {
            var b = Bare(g, "row-" + provider, spoken, () => model.ToggleSubscription(provider));
            if (selected) AutomationProperties.SetItemStatus(b, "已选中");
            target = b;
        }
        else
        {
            var info = new InfoRow { Content = g, IsTabStop = true, UseSystemFocusVisuals = true };
            AutomationProperties.SetName(info, spoken);
            Focusable(info, "row-" + provider);
            target = info;
        }
        quotaRows[provider] = (g, tile, layer);
        // Pointing anywhere on the row, its way out included, keeps the popover up. The
        // target reaches into half of each gap; layout keeps the row's own height.
        var holder = new Grid { Background = Theme.Transparent, Margin = new Thickness(0, -reach, 0, -reach) };
        holder.Children.Add(target);
        HookRowHover(holder, target, g, provider, quota.Selectable);
        if (selected || hoveredQuotaRow == provider) LightWhenPlaced(g, provider);

        var fix = FixButton(row, reach);
        if (fix != null) holder.Children.Add(fix);
        quotaClockRows.Add(new(provider, target, g, holder, reach) { Paces = paces, Fix = fix, Content = QuotaClock.RowContent(row, model.QuotasBusy) });
        return holder;
    }

    /// <summary>
    /// A row's inside: the 26 DIP tile with its mark and badge, the name, the
    /// bars (each with its triangle in <paramref name="paces"/>) or the sentence
    /// in their place. Nothing in it takes a click, so a reading can draw it
    /// again inside the row's own control (#163).
    /// </summary>
    private Grid RowInside(QuotaSubscriptionDisplay row, double reach, out Grid tile, out (Path Pace, double Width)?[] paces)
    {
        var content = new Grid { Height = RowHeight, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, reach, 0, 0) };
        tile = Tile(row);
        content.Children.Add(Theme.At(tile, 0, (RowHeight - TileSize) / 2));
        var name = Theme.T(row.RowName, 13, Face.Text, Wt.Medium, Theme.Text);
        content.Children.Add(Theme.At(Theme.AtBaseline(name, Theme.BaselineIn(RowHeight, (13, Face.Text))), TileSize + 9, 0));

        var meters = MeterContents(row);
        double room = CardContentWidth - NameWidth;
        double width = (room - MeterGap * (meters.Count - 1)) / meters.Count;
        string? fix = row.RecoveryLabel;
        double fixWidth = fix == null ? 0 : Theme.ApproximateWidth(fix, 13) + 6 + QuotaIcons.ChevronBearing + 4 + 12;
        var bars = new List<(Path Pace, double Width)?>();
        for (int i = 0; i < meters.Count; i++)
        {
            var meter = Meter(meters[i], row, width, fixWidth, out var pace);
            if (row.KeepsStateBesideMeters) meter.Opacity = 0.4;
            content.Children.Add(Theme.At(meter, NameWidth + i * (width + MeterGap), 0));
            if (meters[i] is MeterContent.Bar) bars.Add(pace is null ? null : (pace, width));
        }
        paces = bars.ToArray();
        return content;
    }

    /// <summary>「去登录 ›」「重试 ›」「去设置 ›」 at the right of the name line, over the row; null without a way out.</summary>
    private Button? FixButton(QuotaSubscriptionDisplay row, double reach)
    {
        if (row.RecoveryLabel is not { } fix) return null;
        var provider = row.Provider;
        var label = Theme.T(fix, 13, Face.Text, Wt.Regular, Theme.Strong);
        var chevron = QuotaIcons.ChevronRight(Theme.Strong);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 + QuotaIcons.ChevronBearing, Height = RowNameLine };
        line.Children.Add(Sized(Theme.AtBaseline(label, Theme.BaselineIn(RowNameLine, (13, Face.Text))), RowNameLine));
        line.Children.Add(chevron);
        var button = Bare(line, "fix-" + provider, $"{provider.DisplayName()}，{fix}", () => Fix(row),
            Lights(Theme.Strong, brush => label.Foreground = brush, brush => QuotaIcons.Paint(chevron, brush)));
        button.HorizontalAlignment = HorizontalAlignment.Right;
        button.VerticalAlignment = VerticalAlignment.Top;
        button.Margin = new Thickness(0, reach, 0, 0);
        if (row.Recovery == QuotaRecovery.Retry && model.QuotasBusy)
        {
            button.IsEnabled = false;
            button.Opacity = 0.5;
        }
        return button;
    }

    /// <summary>
    /// A row's way out: 「重试」 reads this subscription again (only offered when
    /// the reading allows it); 「去登录」 opens Cursor's own sign-in in Settings;
    /// 「去设置」 opens the product's line there (ZCode's key, a sign-in that is
    /// not a subscription).
    /// </summary>
    private void Fix(QuotaSubscriptionDisplay row)
    {
        switch (row.Recovery)
        {
            case QuotaRecovery.Retry:
                model.RefreshQuotas(row.Provider);
                break;
            case QuotaRecovery.Login or QuotaRecovery.Settings:
                SettingsRequested?.Invoke(new Settings.SettingsDestination.Quotas(VibeUsage.App.State.DisplayMapping.Backend(row.Provider),
                    SignIn: row.Recovery == QuotaRecovery.Login && row.Provider == Provider.Cursor));
                break;
        }
    }

    /// <summary>
    /// Lights a row and hangs its popover while the pointer is on it or the
    /// keyboard is. A rebuild (a click, a backend event, the card changing shape on the panel's clock)
    /// replaces the row; events from the replaced one are ignored, and the
    /// state carries over to the new row.
    /// </summary>
    private void HookRowHover(FrameworkElement area, Control target, FrameworkElement row, Provider provider, bool selectable)
    {
        bool Live() => quotaRows.TryGetValue(provider, out var entry) && ReferenceEquals(entry.Row, row);
        void Enter(bool keyboard)
        {
            if (!Live()) return;
            quotaHoverByKeyboard = keyboard;
            hoveredQuotaRow = provider;
            quotaFloat = provider;
            quotaSummary = false;
            Note("hover row-" + provider, "");
            HideBand(ref hoverBand);
            // The selected row keeps its own, brighter band.
            if (selectable && shownQuota?.Selected != provider) ShowRowBand(provider, ref hoverBand, 0.06);
            PlaceTooltip();
        }
        void Leave()
        {
            if (!Live() || hoveredQuotaRow != provider) return;
            hoveredQuotaRow = null;
            HideBand(ref hoverBand);
            HideTooltip();
        }
        area.PointerEntered += (_, _) => Enter(false);
        area.PointerExited += (_, _) => { if (target.FocusState != FocusState.Keyboard) Leave(); };
        area.PointerCanceled += (_, _) => Leave();
        target.GotFocus += (_, _) => { if (target.FocusState == FocusState.Keyboard && !HoldsLentFocus(target)) Enter(true); };
        target.LostFocus += (_, _) => { if (quotaHoverByKeyboard) Leave(); };
    }

    /// <summary>
    /// A pointer move anywhere on the panel: a row or 「其余 N 个」 rebuilt
    /// under a still pointer never saw it come in, so it gets no exit either;
    /// once the pointer is off it, put the light and the popover away.
    /// </summary>
    private void TrackQuotaHover(Point p)
    {
        if (quotaHoverByKeyboard) return;
        FrameworkElement? area = hoveredQuotaRow is { } lit && quotaRows.TryGetValue(lit, out var entry) ? entry.Row
            : quotaFloat is { } owner && IsSummary(owner) ? quotaFoldRow : null;
        if (area == null || area.XamlRoot == null || area.ActualWidth <= 0) return;
        Rect r;
        try
        {
            r = area.TransformToVisual(root).TransformBounds(new Rect(0, 0, area.ActualWidth, area.ActualHeight));
        }
        catch (ArgumentException)
        {
            return;
        }
        if (r.Contains(p)) return;
        ClearQuotaHover();
    }

    /// <summary>The pointer is off the lit row: put its light and the popover away, unless the keyboard holds them.</summary>
    private void ClearQuotaHover()
    {
        if (quotaHoverByKeyboard) return;
        hoveredQuotaRow = null;
        HideBand(ref hoverBand);
        HideTooltip();
    }

    /// <summary>
    /// The pointer left the panel window. Its last position may still be
    /// inside a row (leaving reports no new one), and a row rebuilt by a click
    /// or a backend event may not be laid out yet, so no position test: clear.
    /// </summary>
    private void QuotaPointerLeftPanel()
    {
        if (quotaHoverByKeyboard || (hoveredQuotaRow == null && quotaFloat == null)) return;
        ShellLog.Write("quota hover cleared: pointer left the panel");
        ClearQuotaHover();
    }

    /// <summary>The selected row's band, and a hovered row's, once the row has its place (a rebuild, a CI scene).</summary>
    private void LightWhenPlaced(FrameworkElement row, Provider provider)
    {
        void Place(object? sender, object e)
        {
            if (shownQuota is not { Selectable: true } quota) return;
            if (quota.Selected == provider) ShowRowBand(provider, ref selectBand, 0.1);
            if (hoveredQuotaRow == provider && quota.Selected != provider) ShowRowBand(provider, ref hoverBand, 0.06);
        }
        row.SizeChanged += (s, e) => Place(s, e);
    }

    // -- the tile and its badge -----------------------------------------------------------------

    /// <summary>Mac <c>ModernQuotaAppTile</c>: the mark on a 7 %-text rounded square, the badge on its top right corner.</summary>
    private static Grid Tile(QuotaSubscriptionDisplay row)
    {
        var tile = new Grid { Width = TileSize, Height = TileSize };
        tile.Children.Add(new Border { CornerRadius = new CornerRadius(7), Background = Theme.Solid(Theme.TextC(0.07)) });
        var glyph = QuotaIcons.Glyph(row.Provider, TileGlyph, Theme.Strong);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        tile.Children.Add(glyph);
        if (row.TileAttention is { } attention)
        {
            // The badge's top right on the tile's, moved out by 0.41 of the dot each way.
            var badge = CornerBadge(attention, Theme.BadgeRing);
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            badge.VerticalAlignment = VerticalAlignment.Top;
            double shift = BadgeDot * 0.41;
            badge.Margin = new Thickness(0, -shift, -shift, 0);
            tile.Children.Add(badge);
        }
        return tile;
    }

    /// <summary>
    /// Mac <c>ModernCornerBadge</c>: a pale yellow dot with a dark 「!」 when an
    /// allowance needs a look; grey with a pause mark when reading is paused,
    /// grey with 「!」 when the numbers are an older reading. A ring of the
    /// card's tone cuts it out of the tile.
    /// </summary>
    private static Grid CornerBadge(QuotaAttention attention, Brush ring)
    {
        double outer = BadgeDot + 3, c = outer / 2;
        var g = new Grid { Width = outer, Height = outer, IsHitTestVisible = false };
        g.Children.Add(new Ellipse { Width = outer, Height = outer, Fill = ring });
        g.Children.Add(new Ellipse
        {
            Width = BadgeDot, Height = BadgeDot,
            Fill = attention == QuotaAttention.Alert ? Theme.Attention : Theme.BadgeMuted,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        var mark = new Canvas { Width = outer, Height = outer };
        if (attention == QuotaAttention.Paused)
        {
            foreach (double x in new[] { c - 1.55, c + 0.45 })
                mark.Children.Add(new Path { Data = new RectangleGeometry { Rect = new Rect(x, c - 1.6, 1.1, 3.2) }, Fill = Theme.BadgeMark });
        }
        else
        {
            mark.Children.Add(Geo.Stroke(Geo.Geometry(Geo.Poly(false, c, c - 2.3, c, c + 0.5)), Theme.BadgeMark, 1.35));
            var dot = new Ellipse { Width = 1.5, Height = 1.5, Fill = Theme.BadgeMark };
            Canvas.SetLeft(dot, c - 0.75);
            Canvas.SetTop(dot, c + 1.45);
            mark.Children.Add(dot);
        }
        g.Children.Add(mark);
        return g;
    }

    // -- bars -----------------------------------------------------------------------------------

    private abstract record MeterContent
    {
        public sealed record Bar(QuotaPanelMeter Meter) : MeterContent;
        /// <summary>The whole subscription has no numbers: one sentence in the label's place, a dim bar under it.</summary>
        public sealed record Message(string Text, Brush Brush) : MeterContent;
        public sealed record Skeleton : MeterContent;
    }

    private static List<MeterContent> MeterContents(QuotaSubscriptionDisplay row)
    {
        if (row.ShowsSkeleton) return [new MeterContent.Skeleton()];
        if (row.RowWindows.Count == 0)
            return [new MeterContent.Message(row.EmptyRowMessage ?? "", row.StrongMessage ? Theme.Strong : Theme.Secondary)];
        return row.RowWindows.Select(m => (MeterContent)new MeterContent.Bar(m)).ToList();
    }

    /// <summary>
    /// Mac <c>ModernQuotaMeter</c>: a 15 DIP line with the label at the left
    /// and 「88%」 at the right, then the bar on the 13 DIP line under it, 2 DIP
    /// above its bottom.
    /// </summary>
    private static Grid Meter(MeterContent content, QuotaSubscriptionDisplay row, double width, double fixWidth, out Path? pace)
    {
        pace = null;
        var g = new Grid { Width = width, Height = RowHeight };
        const double barTop = RowNameLine + RowBarLine - 2 - Gauges.BarHeight;
        switch (content)
        {
            case MeterContent.Bar(var meter):
            {
                double baseline = Theme.BaselineIn(RowNameLine, (11, Face.Mono), (13, Face.Mono));
                g.Children.Add(Theme.AtBaseline(Theme.T(meter.Label, 11, Face.Mono, Wt.Regular, Theme.Secondary), baseline));
                if (meter.Percent(row.Mode) is double percent)
                {
                    var chip = Theme.Block(
                        Theme.R(QuotaFormat.Percent(percent, row.Mode), 13, Face.Mono, Wt.Medium, Theme.Text, -0.26),
                        Theme.R("%", 13, Face.Mono, Wt.Regular, Theme.Tertiary));
                    g.Children.Add(Theme.AtBaseline(chip, baseline, HorizontalAlignment.Right));
                }
                g.Children.Add(Theme.At(Gauges.Bar(Gauge.Of(meter, row.Mode), width, out pace), 0, barTop));
                break;
            }
            case MeterContent.Message(var text, var brush):
            {
                var said = Theme.T(text, 11, Face.Text, Wt.Regular, brush);
                said.TextTrimming = TextTrimming.CharacterEllipsis;
                said.MaxWidth = Math.Max(0, width - fixWidth);
                g.Children.Add(Theme.AtBaseline(said, Theme.BaselineIn(RowNameLine, (11, Face.Text), (13, Face.Mono))));
                g.Children.Add(Theme.At(Gauges.Bar(null, width), 0, barTop));
                break;
            }
            default:
            {
                // A block where the label will be and a flat bar (46).
                double baseline = Theme.BaselineFor(RowNameLine, Theme.Ascent(13, Face.Mono), Theme.Descent(13, Face.Mono));
                g.Children.Add(Theme.At(new Border { Width = 50, Height = 9, CornerRadius = new CornerRadius(3), Background = Theme.Placeholder }, 0, baseline - 9));
                g.Children.Add(Theme.At(new Border { Width = width, Height = 5, CornerRadius = new CornerRadius(3), Background = Theme.Placeholder }, 0, RowHeight - 2 - 5));
                break;
            }
        }
        return g;
    }

    // -- 「其余 N 个」 (04, 07, 49, 50) ---------------------------------------------------------

    /// <summary>
    /// Mac <c>ModernQuotaRemainder</c>: the chevron, 「其余 N 个」 and, folded,
    /// the badge any of them needs (an alert first) in the name column, then
    /// the folded subscriptions' marks. A click opens the box under it;
    /// pointing at it while folded shows what is inside.
    /// </summary>
    private Button FoldRow(QuotaRemainder fold, double gap)
    {
        bool open = quotaFoldOpen;
        var g = new Grid { Width = CardContentWidth, Height = Disclosure.RowHeight, Background = Theme.Transparent };
        var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Width = NameWidth, Height = Disclosure.RowHeight, HorizontalAlignment = HorizontalAlignment.Left };
        var chevron = Disclosure.Chevron(open, Theme.Secondary);
        if (foldMoving) Disclosure.Turn(chevron, foldOpacity);
        foldChevron = chevron;
        foldClosedParts.Clear();
        name.Children.Add(chevron);
        var count = Theme.Block(
            Theme.R("其余 ", 13, Face.Text, Wt.Medium),
            Theme.R(fold.HiddenRows.Count.ToString(CultureInfo.InvariantCulture), 13, Face.Mono, Wt.Medium),
            Theme.R(" 个", 13, Face.Text, Wt.Medium));
        count.Foreground = Theme.Secondary;
        name.Children.Add(Sized(Theme.AtBaseline(count, Theme.BaselineIn(Disclosure.RowHeight, (13, Face.Text), (13, Face.Mono))), Disclosure.RowHeight));
        // Folded, the badge and the marks; they fade out as the box opens and back in as it closes.
        bool closedParts = !open || foldMoving;
        if (closedParts && fold.BadgeAttention is { } attention)
        {
            var badge = CornerBadge(attention, Theme.Transparent);
            badge.VerticalAlignment = VerticalAlignment.Center;
            name.Children.Add(badge);
            foldClosedParts.Add(badge);
        }
        g.Children.Add(name);
        if (closedParts)
        {
            var marks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(NameWidth, 0, 0, 0) };
            foreach (var p in fold.Providers) marks.Children.Add(QuotaIcons.Glyph(p, 14, Theme.Tertiary));
            g.Children.Add(marks);
            foldClosedParts.Add(marks);
        }
        foreach (var part in foldClosedParts) part.Opacity = foldMoving ? 1 - foldOpacity : 1;
        quotaFoldAnchor = name;
        quotaFoldRow = g;
        var first = fold.Providers[0];
        bool Live() => ReferenceEquals(quotaFoldRow, g);
        bool Showing() => quotaFloat == first && IsSummary(first);
        void Show(bool keyboard)
        {
            if (!Live() || quotaFoldOpen) return;
            quotaHoverByKeyboard = keyboard;
            hoveredQuotaRow = null;
            HideBand(ref hoverBand);
            quotaFloat = first;
            quotaSummary = true;
            Note("hover fold", "");
            PlaceTooltip();
        }
        var b = Bare(g, "fold", fold.AccessibilityLabel, () =>
        {
            // Put the summary away first: once the rows are rebuilt, the first folded one is a row
            // of the card and the summary's owner would hang that row's popover instead.
            if (Showing()) HideTooltip();
            ToggleFold(fold, gap);
        }, on =>
        {
            // A plain button on the Mac: the words keep their colour; pointing shows what is folded.
            if (on) Show(false);
            else if (Live() && Showing() && !quotaHoverByKeyboard) HideTooltip();
        });
        AutomationProperties.SetItemStatus(b, open ? "已展开" : "已收起");
        quotaFoldButton = b;
        b.GotFocus += (_, _) => { if (b.FocusState == FocusState.Keyboard) Show(true); };
        b.LostFocus += (_, _) => { if (Live() && Showing() && quotaHoverByKeyboard) HideTooltip(); };
        return b;
    }

    // -- opening and closing 「其余 N 个」 (Mac ModernDisclosureBox on ModernPanelMotion.disclosure) -------

    /// <summary>The box opens or closes on the disclosure spring; its height (with its 4 DIP margin) on screen.</summary>
    private bool foldMoving;
    private double foldFrom, foldTo, foldNow, foldNatural, foldOpacity = 1;
    private Grid? foldBox;
    private Canvas? foldChevron;
    private readonly List<FrameworkElement> foldClosedParts = [];
    private IReadOnlyList<Provider> foldProviders = [];

    /// <summary>The open box's height with its 4 DIP margin: every row is 28 DIP, so it needs no measuring.</summary>
    private static double FoldExtent(QuotaRemainder fold, double gap) =>
        4 + 6 + 6 + fold.HiddenRows.Count * RowHeight + (fold.HiddenRows.Count - 1) * gap;

    /// <summary>
    /// A click on 「其余 N 个」: the box grows from (or shrinks to) nothing while
    /// the panel's far edge moves the same way (<c>FlyoutController</c>),
    /// so the rows above it move with the panel's top and the rest stays put;
    /// it fades in as it opens. A second click while moving turns back from
    /// where it is.
    /// </summary>
    private void ToggleFold(QuotaRemainder fold, double gap)
    {
        bool expand = !quotaFoldOpen;
        BeginDisclosure(DisclosureKind.Fold);
        foldNatural = FoldExtent(fold, gap);
        foldFrom = foldMoving ? foldNow : (quotaFoldOpen ? foldNatural : 0);
        if (!foldMoving) foldOpacity = expand ? 0 : 1;
        foldTo = expand ? foldNatural : 0;
        foldNow = foldFrom;
        foldMoving = true;
        quotaFoldOpen = expand;
        ShellLog.Write($"quota fold {(expand ? "opened" : "closed")}");
        Render();
        DetailsToggled?.Invoke(DisclosureKind.Fold, expand);
    }

    /// <summary>The box at the height and opacity on screen: its margin opens with it, so nothing moves by a step.</summary>
    private void ShapeFoldBox()
    {
        if (foldBox is not { } box) return;
        if (!foldMoving)
        {
            box.Height = double.NaN;
            box.Margin = new Thickness(-8, 4, -8, 0);
            box.Opacity = 1;
            return;
        }
        double share = foldNatural > 0 ? Math.Clamp(foldNow / foldNatural, 0, 1) : 0;
        double margin = 4 * share;
        box.Margin = new Thickness(-8, margin, -8, 0);
        box.Height = Math.Max(0, foldNow - margin);
        box.Opacity = foldOpacity;
    }

    /// <summary>A frame: the box's height on the spring's way, its opacity, the chevron's turn, the folded marks fading the other way.</summary>
    private void PaintFold(double opacity, double progress)
    {
        foldNow = Math.Max(0, foldFrom + (foldTo - foldFrom) * progress);
        foldOpacity = opacity;
        ShapeFoldBox();
        Disclosure.Turn(foldChevron, opacity);
        foreach (var part in foldClosedParts) part.Opacity = 1 - opacity;
    }

    /// <summary>Settled: open, the box takes its own height again; closed, it leaves the card, and its rows with it.</summary>
    private void FinishFold()
    {
        if (!foldMoving) return;
        foldMoving = false;
        foldOpacity = 1;
        Disclosure.Turn(foldChevron, quotaFoldOpen ? 1 : 0);
        if (quotaFoldOpen)
        {
            // Open, the row has no badge or marks (as a redraw would build it).
            foreach (var part in foldClosedParts) (part.Parent as Microsoft.UI.Xaml.Controls.Panel)?.Children.Remove(part);
            foldClosedParts.Clear();
            if (foldBox != null) foldBox.Clip = null;
            ShapeFoldBox();
            return;
        }
        foreach (var part in foldClosedParts) part.Opacity = 1;
        (foldBox?.Parent as Microsoft.UI.Xaml.Controls.Panel)?.Children.Remove(foldBox);
        foldBox = null;
        // The light under a row that left with the box goes with it; one of the rows above keeps its own.
        if (hoveredQuotaRow is { } lit && foldProviders.Contains(lit))
        {
            hoveredQuotaRow = null;
            HideBand(ref hoverBand);
        }
        foreach (var p in foldProviders) quotaRows.Remove(p);
        // The card as drawn now holds the folded rows no more: the next reading or tick compares with that.
        quotaClockRows.RemoveAll(r => foldProviders.Contains(r.Provider));
        if (shownQuota is { } shown)
        {
            shownQuotaStructure = QuotaClock.Structure(shown, foldOpen: false);
            shownQuotaShape = QuotaClock.Shape(shown, model.QuotasBusy, foldOpen: false);
        }
        // The summary (the first folded subscription's) stays, hung under 「其余」 again; a popover
        // of another row that left with the box goes with it.
        if (quotaFloat is { } owner && foldProviders.Contains(owner))
        {
            if (IsSummary(owner)) PlaceTooltip();
            else HideTooltip();
        }
    }

    /// <summary>
    /// A row of the card that stays: closing, the folded rows are still laid out while the
    /// box shrinks away, but they are leaving. The first folded subscription owns
    /// 「其余 N 个」's summary, so while it leaves its popover is the summary, not its row's.
    /// </summary>
    private bool InCard(Provider provider) =>
        quotaRows.ContainsKey(provider) && !(foldMoving && !quotaFoldOpen && foldProviders.Contains(provider));

    /// <summary>The popover owned by <paramref name="owner"/> is 「其余 N 个」's summary (<see cref="quotaSummary"/>).</summary>
    private bool IsSummary(Provider owner) => quotaSummary ?? !InCard(owner);

    /// <summary>
    /// What the box will still add (or take away) by the end of its motion, for the panel's
    /// target height; right after a measure, from the height it was laid out at (its margin
    /// included), so the target does not flicker by a rounded pixel from frame to frame.
    /// </summary>
    private double FoldPendingHeight => !foldMoving ? 0 : foldTo - (foldBox is { Parent: not null } box ? box.DesiredSize.Height : foldNow);

    /// <summary>A real open: the box is closed and still.</summary>
    private void ResetFold()
    {
        quotaFoldOpen = false;
        foldMoving = false;
        foldNow = 0;
        foldOpacity = 1;
    }

    // -- the band under a hovered or selected row ------------------------------------------------

    /// <summary>
    /// The light band under a row, reaching 8 DIP past it on both sides and
    /// half the gap above and below (Mac: the row's background with negative
    /// padding). It lies on a layer behind the card interior, or behind the
    /// folded box's rows, placed from the row, so nothing clips it to the row.
    /// </summary>
    private void ShowRowBand(Provider provider, ref Border? band, double alpha)
    {
        if (!quotaRows.TryGetValue(provider, out var entry) || entry.Row.ActualWidth <= 0) return;
        Point at;
        try
        {
            at = entry.Row.TransformToVisual(entry.Layer).TransformPoint(new Point(0, 0));
        }
        catch (ArgumentException)
        {
            return;
        }
        if (band?.Parent is Canvas old && old != entry.Layer) old.Children.Remove(band);
        band ??= new Border { CornerRadius = new CornerRadius(7) };
        band.Width = entry.Row.ActualWidth + 16;
        band.Height = entry.Row.ActualHeight;
        band.Background = Theme.Solid(Theme.TextC(alpha));
        Canvas.SetLeft(band, at.X - 8);
        Canvas.SetTop(band, at.Y);
        if (band.Parent == null) entry.Layer.Children.Add(band);
    }

    private static void HideBand(ref Border? band)
    {
        if (band?.Parent is Canvas layer) layer.Children.Remove(band);
    }

    // -- the popover (09, 10, 36–48, 49, 50) ----------------------------------------------------

    private void HideTooltip()
    {
        quotaFloat = null;
        quotaSummary = null;
        RemoveTooltipBlock();
    }

    private void RemoveTooltipBlock()
    {
        if (tooltipBlock != null) overlay.Children.Remove(tooltipBlock);
        tooltipBlock = null;
    }

    /// <summary>
    /// Hangs the popover 6 DIP under the row's icon (or under 「其余 N 个」),
    /// its left edge 10 DIP left of the icon but no further than 8 DIP past
    /// the card's text edge (Mac <c>ModernQuotaPopover</c>); above the icon
    /// when the panel's bottom is too close. Which one is <see cref="quotaSummary"/>'s:
    /// a row's own, only while it is a row of the card that stays (not folded, not
    /// leaving with a closing box); 「其余 N 个」's summary, only while the box is
    /// closed or closing. Otherwise nothing hangs.
    /// </summary>
    private void PlaceTooltip()
    {
        if (Popover() is not { } popover)
        {
            RemoveTooltipBlock();
            return;
        }
        var (anchor, block, kind) = popover;
        if (anchor.ActualWidth <= 0)
        {
            PlaceTooltipWhenSized(anchor);
            return;
        }
        RemoveTooltipBlock();
        if (anchor.XamlRoot == null) return;
        Rect r;
        try
        {
            r = anchor.TransformToVisual(root).TransformBounds(new Rect(0, 0, anchor.ActualWidth, anchor.ActualHeight));
        }
        catch (ArgumentException)
        {
            return;
        }
        block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = block.DesiredSize.Width, h = block.DesiredSize.Height, inset = 8;
        double x = Math.Max(r.Left - 10, Theme.TextInset - 8);
        x = Math.Max(inset, Math.Min(x, root.ActualWidth - w - inset));
        double below = r.Bottom + 6, above = r.Top - 6 - h;
        double y = below + h + inset <= root.ActualHeight || above < inset ? below : above;
        Canvas.SetLeft(block, Math.Round(x));
        Canvas.SetTop(block, Math.Round(y));
        overlay.Children.Add(block);
        tooltipBlock = block;
        Note(kind, "");
    }

    /// <summary>
    /// A new icon (a row's inside drawn again, a row given the keyboard as its
    /// way out went) has no size until layout places it: the popover hangs once
    /// it has, unless it was put away meanwhile; one already up stays until then.
    /// </summary>
    private void PlaceTooltipWhenSized(FrameworkElement anchor)
    {
        if (ReferenceEquals(sizingAnchor, anchor)) return;
        sizingAnchor = anchor;
        void Sized(object sender, SizeChangedEventArgs args)
        {
            anchor.SizeChanged -= Sized;
            if (ReferenceEquals(sizingAnchor, anchor)) sizingAnchor = null;
            if (tooltip != null) PlaceTooltip();
        }
        anchor.SizeChanged += Sized;
    }

    /// <summary>The icon a popover waits on to be laid out (<see cref="PlaceTooltipWhenSized"/>).</summary>
    private FrameworkElement? sizingAnchor;

    /// <summary>The popover <see cref="quotaFloat"/> owns as the card stands, its anchor and its kind for the log; null for none.</summary>
    private (FrameworkElement Anchor, FrameworkElement Block, string Kind)? Popover()
    {
        if (quotaFloat is not { } owner || shownQuota is not { } quota) return null;
        var row = quota.Subscriptions.FirstOrDefault(s => s.Provider == owner);
        bool summary = IsSummary(owner);
        if (!summary && row != null && InCard(owner) && quotaRows.TryGetValue(owner, out var entry))
            return (entry.Tile, RowPopover(row), "popover row-" + owner);
        if (summary && quota.Overview.Remainder is { } fold && owner == fold.Providers[0] && quotaFoldAnchor != null && !quotaFoldOpen)
            return (quotaFoldAnchor, FoldPopover(fold), "popover fold");
        return null;
    }

    // -- the panel's clock (Mac ModernQuotaCardBody: TimelineView every 30 s) ------------------------

    /// <summary>
    /// A drawn row's parts that change in place (#161, #163): its control (what
    /// Narrator reads), the row and its holder, each bar's triangle, its way
    /// out and its inside as drawn (<see cref="QuotaClock.RowContent"/>).
    /// </summary>
    private sealed class QuotaRowParts(Provider provider, Control target, Grid row, Grid holder, double reach)
    {
        public Provider Provider { get; } = provider;
        public Control Target { get; } = target;
        public Grid Row { get; } = row;
        public Grid Holder { get; } = holder;
        public double Reach { get; } = reach;
        public (Path Pace, double Width)?[] Paces { get; set; } = [];
        public Button? Fix { get; set; }
        public string Content { get; set; } = "";
    }
    private readonly List<QuotaRowParts> quotaClockRows = [];
    /// <summary>「其余 N 个」 as drawn.</summary>
    private Button? quotaFoldButton;
    /// <summary><see cref="QuotaClock.Shape"/> and <see cref="QuotaClock.Structure"/> of the card as drawn.</summary>
    private string? shownQuotaShape, shownQuotaStructure;

    /// <summary>
    /// A tick of the panel's clock on 订阅配额: the display worked out for
    /// <paramref name="now"/>; with the same shape, each bar's triangle moves,
    /// each row's spoken text follows its reset times and a popover that is up
    /// takes the new lines, with no control replaced. False when the shape
    /// changed (a window passed its reset, a pace alert came or went): the card
    /// takes the change as for a new reading (<see cref="RefreshQuotaCard"/>).
    /// </summary>
    private bool QuotaClockTick(DateTimeOffset now)
    {
        if (shownQuota is null || shownQuotaShape is null) return true;
        var next = model.QuotaDisplay(now);
        if (QuotaClock.Shape(next, model.QuotasBusy, quotaFoldOpen || foldMoving) != shownQuotaShape) return false;
        var zone = TimeZoneInfo.Local;
        foreach (var drawn in quotaClockRows)
        {
            if (next.Subscriptions.FirstOrDefault(s => s.Provider == drawn.Provider) is not { } row) return false;
            MovePaces(drawn, row);
            Speak(drawn, row, zone);
        }
        shownQuota = next;
        RefreshPopover();
        return true;
    }

    private static void MovePaces(QuotaRowParts drawn, QuotaSubscriptionDisplay row)
    {
        var paces = QuotaClock.Paces(row);
        for (int i = 0; i < drawn.Paces.Length && i < paces.Length; i++)
        {
            if (drawn.Paces[i] is { } bar && paces[i] is double expected) Gauges.MovePace(bar.Pace, expected, bar.Width);
        }
    }

    private static void Speak(QuotaRowParts drawn, QuotaSubscriptionDisplay row, TimeZoneInfo zone)
    {
        string spoken = row.AccessibilityLabel(zone);
        if (AutomationProperties.GetName(drawn.Target) != spoken) AutomationProperties.SetName(drawn.Target, spoken);
    }

    /// <summary>
    /// The popover takes the new lines only when they changed: an unchanged one
    /// stays as it is. Under a row drawn again it hangs once the new icon is laid
    /// out (<see cref="PlaceTooltipWhenSized"/>).
    /// </summary>
    private void RefreshPopover()
    {
        if (tooltipBlock != null && Popover() is { } popover && Texts(popover.Block) != Texts(tooltipBlock)) PlaceTooltip();
    }

    /// <summary>
    /// A change reached 订阅配额 (a reading, a read starting or ending, how the
    /// subscriptions read; #163, Mac <c>ModernQuotaCard</c>, which only this
    /// change redraws). With the same frame (<see cref="QuotaClock.Structure"/>)
    /// a row whose reading changed draws its inside again and its way out, the
    /// others only take the time, and 「刷新额度」 turns its spinner on or off:
    /// no row, 「其余 N 个」, box or button is replaced, so the keyboard, Narrator,
    /// a pointer on a row and its popover stay. A new frame (subscriptions
    /// enabled or reordered, a pick, the fold's badge) draws the card again.
    /// </summary>
    private void RefreshQuotaCard()
    {
        // 「显示订阅配额」 off: no card to change (turning it on or off is a settings change that draws the panel).
        if (!model.ShowQuotaSection)
        {
            if (shownQuota != null) Render();
            return;
        }
        if (model.Classic || shownQuota is null || shownQuotaStructure is null)
        {
            RenderQuotaCard();
            return;
        }
        var next = model.QuotaDisplay(model.Now);
        bool foldOpen = quotaFoldOpen || foldMoving, busy = model.QuotasBusy;
        if (QuotaClock.Structure(next, foldOpen) != shownQuotaStructure)
        {
            ShellLog.Write("quota card: new frame, drawing it again");
            RenderQuotaCard();
            return;
        }
        var zone = TimeZoneInfo.Local;
        buildingFixedControls = true;
        foreach (var drawn in quotaClockRows)
        {
            if (next.Subscriptions.FirstOrDefault(s => s.Provider == drawn.Provider) is not { } row) continue;
            string content = QuotaClock.RowContent(row, busy);
            if (content != drawn.Content) RedrawRowInside(drawn, row, content);
            else MovePaces(drawn, row);
            Speak(drawn, row, zone);
        }
        buildingFixedControls = false;
        ShapeRefreshButton(next);
        // 「其余 N 个」 reads what its rows say (a paused read among them, a stale one) on the same button.
        if (quotaFoldButton is { } foldButton && next.Overview.Remainder is { } fold)
            AutomationProperties.SetName(foldButton, fold.AccessibilityLabel);
        shownQuota = next;
        shownQuotaShape = QuotaClock.Shape(next, busy, foldOpen);
        RefreshPopover();
    }

    /// <summary>A row's inside and its way out drawn again for its new reading, inside the row's own control.</summary>
    private void RedrawRowInside(QuotaRowParts drawn, QuotaSubscriptionDisplay row, string content)
    {
        var inside = RowInside(row, drawn.Reach, out var tile, out var paces);
        drawn.Row.Children.RemoveAt(0);
        drawn.Row.Children.Insert(0, inside);
        if (quotaRows.TryGetValue(drawn.Provider, out var entry)) quotaRows[drawn.Provider] = (entry.Row, tile, entry.Layer);
        // A way out that had the keyboard hands it to the new one (or to the row, when the way out went).
        var focus = drawn.Fix?.FocusState ?? FocusState.Unfocused;
        if (drawn.Fix != null) drawn.Holder.Children.Remove(drawn.Fix);
        drawn.Fix = FixButton(row, drawn.Reach);
        if (drawn.Fix != null) drawn.Holder.Children.Add(drawn.Fix);
        // 「重试」 waits while quotas read: the keyboard goes to the row meanwhile, not to a disabled button.
        if (focus != FocusState.Unfocused) (drawn.Fix is { IsEnabled: true } fix ? fix : drawn.Target).Focus(focus);
        drawn.Paces = paces;
        drawn.Content = content;
    }

    /// <summary>A built block's words, in order, to tell whether a popover changed.</summary>
    private static string Texts(UIElement element)
    {
        var words = new System.Text.StringBuilder();
        void Walk(object? e)
        {
            switch (e)
            {
                case TextBlock t:
                    words.Append(t.Text).Append('\n');
                    break;
                case Microsoft.UI.Xaml.Controls.Panel p:
                    foreach (var child in p.Children) Walk(child);
                    break;
                case Border b:
                    Walk(b.Child);
                    break;
                case ContentControl c:
                    Walk(c.Content);
                    break;
            }
        }
        Walk(element);
        return words.ToString();
    }

    /// <summary>The raised block every popover sits on (RecentUsageBlockBackground, 8 DIP corners).</summary>
    private static FrameworkElement PopoverBlock(UIElement content)
    {
        const double radius = 8;
        var g = new Grid { IsHitTestVisible = false };
        var shadowHost = new Grid();
        var bg = new Rectangle { RadiusX = radius, RadiusY = radius, Fill = Theme.VerticalGradient(Theme.BlockTop, Theme.BlockBottom) };
        g.Children.Add(shadowHost);
        g.Children.Add(bg);
        g.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1),
            BorderBrush = Theme.AbsoluteVerticalGradient(Theme.BlockHighlight, Theme.Clear(Theme.BlockHighlight), 0, radius),
        });
        g.Children.Add(new Border { CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1), BorderBrush = Theme.Solid(Theme.BlockRim) });
        g.Children.Add(new Border { Padding = new Thickness(11, 8, 11, 9), Child = content });
        Gauges.DropShadow(shadowHost, bg, 22, 8, 0.5f);
        return g;
    }

    /// <summary>A text placed by its baseline in a line of its own height.</summary>
    private static Grid PopoverLine(TextBlock tb, double height, double baseline, HorizontalAlignment align = HorizontalAlignment.Left)
    {
        var g = new Grid { Height = height, HorizontalAlignment = align, VerticalAlignment = VerticalAlignment.Top };
        g.Children.Add(Theme.AtBaseline(tb, baseline, align));
        return g;
    }

    private static double TextLine(double size) => Theme.LineHeight(size, Face.Text);

    private static Grid PopoverText(string text, double size, Wt weight, Brush brush) =>
        PopoverLine(Theme.T(text, size, Face.Text, weight, brush), TextLine(size), Theme.Ascent(size, Face.Text));

    /// <summary>「88%」 in the popover: number 12 medium, the sign dimmer.</summary>
    private static TextBlock PopoverPercent(string text) => Theme.Block(
        Theme.R(text, 12, Face.Mono, Wt.Medium, Theme.Text),
        Theme.R("%", 12, Face.Mono, Wt.Regular, Theme.Tertiary));

    /// <summary>The alerts: a title line and a when line each, 9 DIP apart (Mac <c>ModernQuotaPopoverAlerts</c>).</summary>
    private static StackPanel PopoverAlerts(IReadOnlyList<QuotaPopoverItem> items)
    {
        var stack = new StackPanel { Spacing = 9 };
        foreach (var item in items)
        {
            var one = new StackPanel { Spacing = 3 };
            one.Children.Add(PopoverText(item.Title, 12, Wt.Medium, Theme.Text));
            if (item.Detail != null) one.Children.Add(PopoverText(item.Detail, 11, Wt.Regular, Theme.Secondary));
            stack.Children.Add(one);
        }
        return stack;
    }

    private static Rectangle PopoverRule() => new() { Height = 1, Fill = Theme.Hairline, Margin = new Thickness(0, 8, 0, 8) };

    /// <summary>
    /// Mac <c>ModernQuotaRowPopoverContent</c>: product and plan (重置券 at the
    /// right), the alerts, then every allowance with its use and reset (a
    /// split indented under it), and where kept numbers came from.
    /// </summary>
    private static FrameworkElement RowPopover(QuotaSubscriptionDisplay row)
    {
        var zone = TimeZoneInfo.Local;
        var stack = new StackPanel();
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = Theme.Block(Theme.R(row.Provider.DisplayName(), 11));
        if (row.PlanLabel is { } p)
        {
            name.Inlines.Add(Theme.Gap(5));
            name.Inlines.Add(Theme.R(p, 11));
        }
        name.Foreground = Theme.Secondary;
        header.Children.Add(PopoverLine(name, TextLine(11), Theme.Ascent(11, Face.Text)));
        if (row.ResetCreditsCount is int credits and > 0)
        {
            // The Mac row's spacer (14 at least) between two 5 pt gaps.
            header.ColumnDefinitions[1].MinWidth = 5 + 14 + 5;
            var c = PopoverText($"重置券 {credits} 张", 11, Wt.Regular, Theme.Secondary);
            Grid.SetColumn(c, 2);
            header.Children.Add(c);
        }
        stack.Children.Add(header);
        var alerts = row.PopoverAlerts(zone);
        if (alerts.Count > 0)
        {
            var a = PopoverAlerts(alerts);
            a.Margin = new Thickness(0, 7, 0, 0);
            stack.Children.Add(a);
        }
        if (row.Rows.Count > 0)
        {
            stack.Children.Add(PopoverRule());
            stack.Children.Add(AllowanceTable(row, zone));
        }
        var note = row.SourceNote;
        var recordTime = row.RecordTimeText(zone, CultureInfo.GetCultureInfo("zh-CN"));
        foreach (var line in new[] { note, recordTime }.OfType<string>())
        {
            var t = PopoverText(line, 11, Wt.Regular, Theme.Secondary);
            t.Margin = new Thickness(0, line == note ? 8 : 0, 0, 0);
            stack.Children.Add(t);
        }
        return PopoverBlock(stack);
    }

    /// <summary>The allowances: label, use (right-aligned), reset; 14 DIP between columns, 6 between rows.</summary>
    private static Grid AllowanceTable(QuotaSubscriptionDisplay row, TimeZoneInfo zone)
    {
        var grid = new Grid { ColumnSpacing = 14, RowSpacing = 6 };
        for (int i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        double height = Math.Max(Theme.LineHeight(12, Face.Mono), TextLine(11));
        double baseline = Theme.BaselineIn(height, (11, Face.Mono), (12, Face.Mono), (11, Face.Text));
        int r = 0;
        void Add(FrameworkElement e, int column, int span = 1)
        {
            Grid.SetRow(e, r);
            Grid.SetColumn(e, column);
            Grid.SetColumnSpan(e, span);
            grid.Children.Add(e);
        }
        foreach (var m in row.Rows)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Add(PopoverLine(Theme.T(m.Label, 11, Face.Mono, Wt.Regular, Theme.Secondary), height, baseline), 0);
            if (m.Percent(row.Mode) is double percent)
                Add(PopoverLine(PopoverPercent(QuotaFormat.Percent(percent, row.Mode)), height, baseline, HorizontalAlignment.Right), 1);
            else
                Add(PopoverLine(Theme.T(m.Message ?? "—", 11, Face.Text, Wt.Regular, Theme.Secondary), height, baseline), 1);
            if (QuotaFormat.ResetText(m, m.Remaining == 0, zone) is { } reset)
                Add(PopoverLine(Theme.T(reset, 11, Face.Text, Wt.Regular, Theme.Secondary), height, baseline), 2);
            r++;
            var breakdown = QuotaFormat.BreakdownLines(m);
            if (breakdown.Count == 0) continue;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var lines = new StackPanel { Spacing = 3, Margin = new Thickness(10, 0, 0, 0) };
            foreach (var line in breakdown) lines.Children.Add(PopoverText(line, 11, Wt.Regular, Theme.Secondary));
            Add(lines, 0, 3);
            r++;
        }
        return grid;
    }

    /// <summary>
    /// Mac <c>ModernQuotaRemainderPopoverContent</c>: the folded rows' alerts
    /// with their names, then one line each: name and its bars' numbers, or
    /// its state. Claude's source goes directly under its numbers.
    /// </summary>
    private static FrameworkElement FoldPopover(QuotaRemainder fold)
    {
        var zone = TimeZoneInfo.Local;
        var stack = new StackPanel();
        var alerts = fold.PopoverAlerts(zone);
        if (alerts.Count > 0)
        {
            stack.Children.Add(PopoverAlerts(alerts));
            stack.Children.Add(PopoverRule());
        }
        int slots = fold.SlotCount;
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
        for (int i = 0; i <= slots; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        double height = Math.Max(Theme.LineHeight(12, Face.Mono), TextLine(12));
        double baseline = Theme.BaselineIn(height, (12, Face.Text), (12, Face.Mono), (11, Face.Mono));
        var culture = CultureInfo.GetCultureInfo("zh-CN");
        foreach (var row in fold.HiddenRows)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            void Add(FrameworkElement e, int column)
            {
                Grid.SetRow(e, grid.RowDefinitions.Count - 1);
                Grid.SetColumn(e, column);
                grid.Children.Add(e);
            }
            Add(PopoverLine(Theme.T(row.Provider.DisplayName(), 12, Face.Text, Wt.Medium, Theme.Text), height, baseline), 0);
            var windows = row.RowWindows;
            for (int slot = 0; slot < slots; slot++)
            {
                if (slot < windows.Count && windows[slot].Percent(row.Mode) is double percent)
                {
                    var cell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
                    cell.Children.Add(PopoverLine(Theme.T(windows[slot].Label, 11, Face.Mono, Wt.Regular, Theme.Secondary), height, baseline));
                    cell.Children.Add(PopoverLine(PopoverPercent(QuotaFormat.Percent(percent, row.Mode)), height, baseline));
                    Add(cell, slot + 1);
                }
                else if (slot == 0)
                {
                    Add(PopoverLine(Theme.T(row.Comment ?? row.StateTitle ?? "", 11, Face.Text, Wt.Regular, Theme.Secondary), height, baseline), 1);
                }
            }
            if (row.FoldSource(zone, culture) is { } source)
            {
                var lines = new StackPanel();
                lines.Children.Add(PopoverText(source.Title, 11, Wt.Regular, Theme.Secondary));
                if (source.Detail is { } time) lines.Children.Add(PopoverText(time, 11, Wt.Regular, Theme.Secondary));
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumnSpan(lines, slots + 1);
                Add(lines, 0);
            }
        }
        stack.Children.Add(grid);
        return PopoverBlock(stack);
    }
}

/// <summary>
/// A row that only reports (the one subscription, nothing to pick): a
/// keyboard stop Narrator reads as text, not a button, since a click does nothing.
/// </summary>
internal sealed partial class InfoRow : UserControl
{
    protected override Microsoft.UI.Xaml.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed partial class Peer(InfoRow owner) : Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer(owner)
    {
        protected override Microsoft.UI.Xaml.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() =>
            Microsoft.UI.Xaml.Automation.Peers.AutomationControlType.Text;

        protected override string GetClassNameCore() => "QuotaRow";

        protected override bool IsKeyboardFocusableCore() => true;
    }
}

/// <summary>The card's small marks, after the Mac's SF Symbols at the same sizes.</summary>
internal static class QuotaIcons
{
    private static Canvas Box(double w, double h, params UIElement[] children)
    {
        var c = new Canvas { Width = w, Height = h, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        foreach (var ch in children) c.Children.Add(ch);
        return c;
    }

    /// <summary>The blank the Mac symbol carries before its ink; <see cref="ChevronRight"/> has none, so a gap after words adds it.</summary>
    public const double ChevronBearing = 2;

    /// <summary>SF "chevron.right" at 8 pt semibold.</summary>
    public static Canvas ChevronRight(Brush brush)
    {
        const double h = 7, w = 3.85;
        return Box(w, h, Geo.Stroke(Geo.Geometry(Geo.Poly(false, 0.4, 0.6, w - 0.4, h / 2, 0.4, h - 0.6)), brush, 1.25));
    }

    /// <summary>
    /// SF "arrow.2.circlepath" at 10.5 pt medium in a 14 × 14 frame: two
    /// arcs chasing round, each ending in a solid head (measured on the
    /// symbol drawn at 10×).
    /// </summary>
    public static Canvas Refresh(Brush brush)
    {
        const double cx = 7, cy = 7.1, r = 4.55, w = 1.1;
        var c = Box(14, 14,
            Geo.Stroke(Geo.Arc(cx, cy, r, 311, 440), brush, w),
            Geo.Stroke(Geo.Arc(cx, cy, r, 131, 260), brush, w),
            Head(cx, cy, r, 80, brush),
            Head(cx, cy, r, 260, brush));
        return c;
    }

    /// <summary>A solid arrowhead whose base sits across the circle at <paramref name="deg"/>, pointing clockwise.</summary>
    private static Path Head(double cx, double cy, double r, double deg, Brush brush)
    {
        double a = deg * Math.PI / 180;
        var b = Geo.Polar(cx, cy, r, deg);
        double tx = Math.Cos(a), ty = Math.Sin(a), nx = Math.Sin(a), ny = -Math.Cos(a);
        const double half = 1.6, length = 2.1;
        return new Path
        {
            Data = Geo.Geometry(Geo.Poly(true, b.X + nx * half, b.Y + ny * half, b.X + tx * length, b.Y + ty * length, b.X - nx * half, b.Y - ny * half)),
            Fill = brush,
        };
    }

    /// <summary>Recolours a drawn icon (hover).</summary>
    public static void Paint(Canvas icon, Brush brush)
    {
        foreach (var p in icon.Children.OfType<Path>())
        {
            if (p.Fill != null) p.Fill = brush;
            if (p.Stroke != null) p.Stroke = brush;
        }
    }

    /// <summary>
    /// A provider mark as the new panel draws it (Mac <c>ProviderGlyph</c>):
    /// <paramref name="size"/> × the mark's fill ratio, centred in a
    /// size × size box. (The classic card's icon is a further 18/22 smaller.)
    /// </summary>
    public static FrameworkElement Glyph(Provider provider, double size, Brush brush)
    {
        double drawn = size * ProviderMarks.DrawnSize(provider, 22) / 18;
        var holder = new Grid { Width = size, Height = size, IsHitTestVisible = false };
        var inner = new Canvas { Width = 24, Height = 24 };
        inner.Children.Add(new Path { Data = Geo.FromMarkup(ProviderMarks.Markup(provider)), Fill = brush });
        holder.Children.Add(new Viewbox
        {
            Width = drawn, Height = drawn, Child = inner,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        return holder;
    }
}
