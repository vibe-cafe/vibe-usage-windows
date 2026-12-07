using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using VibeUsage.App.Shell;
using VibeUsage.App.State;
using VibeUsage.Display;
using Windows.Foundation;
using RectangleF = System.Drawing.RectangleF;

namespace VibeUsage.App.Panel;

/// <summary>
/// 近期消耗 (Mac <c>ModernRecentUsage.swift</c> and <c>RecentUsageStrip.swift</c>,
/// the 12-04 design with #257, #268 and #270): four figures side by side over a
/// curve the card's whole width. What it shows follows the figures rule shared
/// with the details cards (<see cref="UsageFigures"/>): figures, the previous
/// period faded while a new one loads, loading blocks, or 「—」 after a read
/// without figures; 「暂无数据」 when the period has nothing. Numbers, labels,
/// sizes, the curve's points, ticks, the peak label and hover positions all
/// come from the display library; this file draws them.
/// </summary>
internal sealed partial class PanelWindow
{
    private const double CurveHeight = RecentUsageStrip.CurveHeight;
    private const double AxisHeight = RecentUsageStrip.AxisHeight;
    /// <summary>The curve's top under the strip's top.</summary>
    private const double PlotTop = RecentUsageStrip.Height + RecentUsageStrip.CurveGap;
    private int? hoveredSlot;
    /// <summary>The figure under the pointer, kept across redraws (and set by CI scenes).</summary>
    private Hero? hoveredFigure;
    /// <summary>The drawn peak label in the curve's coordinates; empty when none is drawn.</summary>
    private RectangleF peakLabel;
    private FrameworkElement? usageFloat;
    /// <summary>What <see cref="usageFloat"/> hangs from: its anchor and the offset from the anchor's top left.</summary>
    private (FrameworkElement Anchor, double X, double Y)? usageFloatAt;
    private readonly UsageNumberRoll usageRoll = new();

    /// <summary>
    /// Hangs a hover block over the panel (root overlay, above every card and
    /// the scroller, never clipped), at (<paramref name="x"/>, <paramref name="y"/>)
    /// from <paramref name="anchor"/>'s top left.
    /// </summary>
    private void ShowUsageFloat(FrameworkElement anchor, double x, double y, FrameworkElement block)
    {
        HideUsageFloat();
        if (anchor.XamlRoot == null) return;
        Point at;
        try
        {
            at = anchor.TransformToVisual(root).TransformPoint(new Point(0, 0));
        }
        catch (ArgumentException)
        {
            return;
        }
        Canvas.SetLeft(block, Math.Round(at.X + x));
        Canvas.SetTop(block, Math.Round(at.Y + y));
        overlay.Children.Add(block);
        usageFloat = block;
        usageFloatAt = (anchor, x, y);
    }

    private void HideUsageFloat()
    {
        if (usageFloat != null) overlay.Children.Remove(usageFloat);
        usageFloat = null;
        usageFloatAt = null;
    }

    /// <summary>
    /// After a layout pass: the block stays on its anchor when the anchor moves under a
    /// still pointer (「› 其余 N 个」 opening or closing above the curve). Same values set
    /// again change nothing, so this does not lay out again.
    /// </summary>
    private void FollowUsageFloat()
    {
        if (usageFloat is not { } block || usageFloatAt is not { } spot || spot.Anchor.XamlRoot == null) return;
        Point at;
        try
        {
            at = spot.Anchor.TransformToVisual(root).TransformPoint(new Point(0, 0));
        }
        catch (ArgumentException)
        {
            return;
        }
        Canvas.SetLeft(block, Math.Round(at.X + spot.X));
        Canvas.SetTop(block, Math.Round(at.Y + spot.Y));
    }

    private UIElement UsageCard(DateTimeOffset now)
    {
        usageBody = null;
        shownUsageFrame = null;
        if (!model.IsConfigured)
        {
            // No box in a signed-out card: the height measure must not take one off.
            DetachDetails();
            usageRoll.Reset();
            return CardFrame("近期消耗", model.Status == null ? new Grid { Height = Theme.CardBodyHeight } : SignInBody());
        }
        var (plot, input) = UsageParts(now);
        var strip = Strip(input);
        // 209.5 as on the Mac; its 14.5 gap to 「› 详情」 makes the card whole again (a half-DIP
        // card height shifts the bottom-anchored panel's controls off whole pixels at 150 %).
        var body = new Grid { Width = RecentUsageStrip.Width, Height = RecentUsageStrip.BodyHeight, HorizontalAlignment = HorizontalAlignment.Left };
        body.Children.Add(Theme.At(plot, 0, RecentUsageStrip.Top + PlotTop));
        body.Children.Add(Theme.At(strip, 0, RecentUsageStrip.Top));
        usageBody = body;
        shownUsageFrame = UsageFrame();
        var chip = SubscriptionChip();
        double chipRoom = 0;
        if (chip != null)
        {
            chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            chipRoom = chip.DesiredSize.Width + 8;
        }
        var content = new StackPanel();
        content.Children.Add(body);
        content.Children.Add(new Grid { Height = DetailsRowGap });
        content.Children.Add(DetailsToggleRow());
        if (model.Panel.DetailsExpanded || retainDetails)
        {
            // The box survives the redraw that folds it (retainDetails) and fades out in place.
            DetachDetails();
            if (model.Panel.DetailsExpanded)
            {
                detailHost.Children.Clear();
                detailHost.Children.Add(DetailsBox(now));
            }
            detailHost.Margin = new Thickness(-8, 6, -8, 0);
            content.Children.Add(detailHost);
            detailParent = content;
        }
        return CardFrame("近期消耗", content, UsageControls(now, chipRoom), titleAccessory: chip);
    }

    /// <summary>What the strip shows: the figures (null: loading blocks), the curve's figure, the activity, and how each reads.</summary>
    private sealed record StripInput(RecentUsageFigures? Figures, Hero Hero, ActivityState Activity, bool HeroEmpty, bool UsageEmpty, bool Faded);

    /// <summary>
    /// The plot and the strip's input for the figures as they stand (the figures rule,
    /// <see cref="UsageFigures"/>). The plot comes first: it sets <see cref="peakLabel"/>,
    /// which the strip's hover block steps around.
    /// </summary>
    private (FrameworkElement Plot, StripInput Strip) UsageParts(DateTimeOffset now)
    {
        var figures = model.Figures(now);
        usageRoll.Begin(model.Panel, model.Panel.EffectiveFilters(model.Enabled), model.UsageAccountGeneration, figures.State, Win32.AnimationsEnabled);
        // Faded figures keep the active time of their own period (134r).
        var activity = figures.State == FiguresState.Faded ? model.ActivityForShown() : model.Activity();
        var hero = model.Panel.Hero;
        var units = model.Panel;
        peakLabel = RectangleF.Empty;
        switch (figures.State)
        {
            case FiguresState.Loading:
                return (LoadingPlot(showsLabel: true), new(null, hero, activity, HeroEmpty: false, UsageEmpty: false, Faded: false));
            case FiguresState.Unavailable:
                return (LoadingPlot(showsLabel: false),
                    new(new RecentUsageFigures(null, activity.Report?.Summary, units), hero, activity, HeroEmpty: true, UsageEmpty: true, Faded: false));
            default:
            {
                var snapshot = figures.Snapshot!;
                bool faded = figures.State == FiguresState.Faded;
                var chart = new RecentUsageChart(snapshot, hero, units, activity.Report);
                var shown = new RecentUsageFigures(snapshot.Total, activity.Report?.Summary, units);
                bool usageEmpty = RecentUsageStrip.UsageEmpty(snapshot);
                if (chart.IsEmpty && faded)
                {
                    usageRoll.Reset();
                    return (LoadingPlot(showsLabel: true), new(null, hero, activity, HeroEmpty: false, UsageEmpty: false, Faded: false));
                }
                if (chart.IsEmpty) return (EmptyMessage(), new(shown, hero, activity, HeroEmpty: true, UsageEmpty: usageEmpty, Faded: false));
                var plot = hero == Hero.ActiveTime && activity.Report == null && activity.Loading ? LoadingPlot(showsLabel: true) : Plot(chart, faded);
                return (plot, new(shown, hero, activity, HeroEmpty: false, UsageEmpty: usageEmpty, Faded: faded));
            }
        }
    }

    // -- a reading arriving (#163) --------------------------------------------------------------

    /// <summary>The card's body as drawn: the plot (first) and the strip.</summary>
    private Grid? usageBody;
    /// <summary><see cref="UsageFrame"/> of the card as drawn; null: no figures drawn (signed out).</summary>
    private string? shownUsageFrame;

    /// <summary>
    /// What 近期消耗 draws besides its figures: signed in, the period, the filters in
    /// effect and their chips (whose names come with the readings), the subscription
    /// picked in 订阅配额, the curve's figure, the units, the distributions' metric and
    /// whether the box under 「› 详情」 is open. A reading that leaves it as it was
    /// changes the figures in place (<see cref="RefreshUsageCard"/>). A disclosure on its
    /// way is not part of it: it ends without drawing the card, so it would leave the
    /// frame as drawn stale.
    /// </summary>
    private string UsageFrame()
    {
        var panel = model.Panel;
        var chips = panel.Chips(model.Enabled, model.UsageNames);
        return string.Join("|", model.IsConfigured, model.UsageAccountGeneration, panel.Presentation, panel.Range.Period, panel.Range.ChipLabel,
            Filters(panel.EffectiveFilters(model.Enabled)), string.Join(",", chips.Chips.Select(c => c.Dimension + ":" + c.Title)) + "/" + chips.LockedTool,
            panel.SelectedSubscription is { } s && model.Enabled.Count > 1 && model.Enabled.Contains(s) ? s.ToString() : "",
            panel.Hero, panel.UsesCny, panel.UsesChineseTokens, panel.DistributionMetric, panel.DetailsExpanded);
        static string Filters(UsageFilters f) => string.Join(";", Sorted(f.Sources), Sorted(f.Models), Sorted(f.Hostnames));
        static string Sorted(IEnumerable<string>? values) => values == null ? "-" : string.Join(",", values.OrderBy(v => v, StringComparer.Ordinal));
    }

    /// <summary>
    /// A usage or activity reading arrived or failed (Mac <c>ModernRecentUsageBody</c>,
    /// its controls kept): with the same frame, the strip's four buttons stay and take
    /// their new figures, the curve is drawn again in its place (the pointed slot hangs
    /// again), the box's AI 工时 and distributions change in place and an open
    /// 「其余 N 个」 list follows, and so does an open filter menu whose options changed.
    /// The periods, the filter, 「› 详情」 and Token / 费用 are not touched. A new frame
    /// draws the card as before, and so does a reading while a disclosure is on its way
    /// (its motion measured the box as it was).
    /// </summary>
    private void RefreshUsageCard()
    {
        if (usageBody is not { Children.Count: 2 } body || shownUsageFrame is null || usageStrip is null || UsageFrame() != shownUsageFrame)
        {
            ShellLog.Write("usage card: new frame, drawing it again");
            Render(usageOnly: true);
            return;
        }
        if (retainDetails || disclosure != DisclosureKind.None)
        {
            ShellLog.Write("usage card: a disclosure is moving, drawing it again");
            Render(usageOnly: true);
            return;
        }
        var now = model.Now;
        HideUsageFloat();
        var (plot, input) = UsageParts(now);
        body.Children.RemoveAt(0);
        body.Children.Insert(0, Theme.At(plot, 0, RecentUsageStrip.Top + PlotTop));
        RefreshStrip(input);
        if (model.Panel.DetailsExpanded) RefreshDetailsBox(now);
        RefreshMenu();
        // A CI scene's second period waits for the first's figures, which may arrive in place too.
        ApplyPendingSwitch();
    }

    // -- the four figures ------------------------------------------------------------------------

    /// <summary>The names over the figures: weaker than the card title (45 %); the curve's and the pointed one 72 % (Mac <c>RecentUsageStripCell</c>).</summary>
    private static SolidColorBrush NameBrush(bool lit) =>
        Theme.Solid(Theme.TextC(Theme.Palette.IsDark ? (lit ? 0.72 : 0.45) : (lit ? 0.8 : 0.56)));

    /// <summary>
    /// 费用, Token, 缓存 and 活跃 side by side (Mac <c>RecentUsageStrip</c>): the name
    /// on top, the number under it at one shared size, a hairline under the row
    /// and a bright stretch of it under the figure the curve draws. A click picks
    /// the curve; on the curve's own figure it switches the unit. <paramref name="figures"/>
    /// null draws loading blocks. <paramref name="heroEmpty"/>: the curve has nothing (「暂无数据」,
    /// no exact value to hover); each figure's own emptiness dims it (<see cref="RecentUsageStrip.Muted"/>).
    /// </summary>
    private Grid Strip(StripInput input)
    {
        var strip = new Grid
        {
            Width = RecentUsageStrip.Width, Height = RecentUsageStrip.Height,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        strip.Children.Add(new Rectangle { Height = 1, Fill = Theme.Solid(Theme.TextC(0.1)), VerticalAlignment = VerticalAlignment.Bottom });
        usageStrip = strip;
        stripShown = input;
        stripSlots.Clear();
        var (values, size) = StripValues(input);
        if (input.Faded) hoveredFigure = null;
        foreach (var metric in Enum.GetValues<Hero>())
        {
            var slot = new StripSlot();
            stripSlots[metric] = slot;
            var content = FigureContent(slot, metric, values[metric], size, input);
            Button? self = null;
            self = Bare(content, "usage-figure-" + metric, FigureName(metric, values[metric]), () => model.ClickFigure(metric), on =>
            {
                if (ReferenceEquals(stripSlots.GetValueOrDefault(metric)?.Button, self)) FigureHovered(metric, on);
            });
            slot.Button = self;
            self.VerticalAlignment = VerticalAlignment.Top;
            ShapeFigureButton(self, metric, input);
            strip.Children.Add(Theme.At(self, RecentUsageStrip.ColumnX(metric), 0));
        }
        strip.Opacity = input.Faded ? 0.38 : 1;

        // A hover that was on before this redraw (or a CI scene's) shows again once laid out, with
        // the figures the strip shows then (a reading may have changed them in place meanwhile).
        if (hoveredFigure is { } && input.Figures != null && !input.Faded)
        {
            bool shown = false;
            strip.SizeChanged += (_, _) =>
            {
                if (shown) return;
                shown = true;
                if (ReferenceEquals(usageStrip, strip) && hoveredFigure is { } pointed && stripShown is { Figures: { } figures, Faded: false } now)
                    ShowFigureHover(strip, pointed, now.Hero, figures, now.Activity, now.HeroEmpty);
            };
        }
        return strip;
    }

    /// <summary>One of the strip's four buttons, kept across readings: its name over the number, as drawn.</summary>
    private sealed class StripSlot
    {
        public Button Button { get; set; } = null!;
        public TextBlock Name { get; set; } = null!;
    }
    private Grid? usageStrip;
    private StripInput? stripShown;
    private readonly Dictionary<Hero, StripSlot> stripSlots = [];

    /// <summary>Each figure's words (null: a loading block) and the one size they share.</summary>
    private static (Dictionary<Hero, string?> Values, double Size) StripValues(StripInput input)
    {
        string? Value(Hero metric) => input.Figures == null ? null
            : metric == Hero.ActiveTime ? ActivityValue(input.Figures, input.Activity) : input.Figures.Text(metric);
        var values = Enum.GetValues<Hero>().ToDictionary(m => m, Value);
        return (values, RecentUsageStrip.Size(values.Values));
    }

    private static string FigureName(Hero metric, string? value) => $"{RecentUsageFigures.SpokenName(metric)} {value ?? "加载中"}";

    /// <summary>Faded (a new period loading) a figure takes no click; the curve's own reads as selected.</summary>
    private static void ShapeFigureButton(Button button, Hero metric, StripInput input)
    {
        button.IsEnabled = !input.Faded;
        AutomationProperties.SetItemStatus(button, metric == input.Hero ? "已选中" : "");
    }

    /// <summary>The pointer came onto or left a figure: its name lights, the curve's figure and 活跃 show their hover block.</summary>
    private void FigureHovered(Hero metric, bool on)
    {
        if (stripShown is not { } input || input.Faded || usageStrip is not { } strip || !stripSlots.TryGetValue(metric, out var slot)) return;
        slot.Name.Foreground = NameBrush(metric == input.Hero || on);
        if (on == (hoveredFigure == metric)) return;
        hoveredFigure = on ? metric : null;
        if (on && input.Figures != null) ShowFigureHover(strip, metric, input.Hero, input.Figures, input.Activity, input.HeroEmpty);
        else HideUsageFloat();
    }

    /// <summary>
    /// The strip takes a new reading in place (#163): the same four buttons, each with its
    /// new figure drawn inside, its new name for Narrator; a hover block that was up shows
    /// the new value. A roll in progress carries on (<see cref="UsageNumberRoll"/>).
    /// </summary>
    private void RefreshStrip(StripInput input)
    {
        if (usageStrip is not { } strip) return;
        stripShown = input;
        var (values, size) = StripValues(input);
        if (input.Faded) hoveredFigure = null;
        foreach (var (metric, slot) in stripSlots)
        {
            slot.Button.Content = FigureContent(slot, metric, values[metric], size, input);
            string spoken = FigureName(metric, values[metric]);
            if (AutomationProperties.GetName(slot.Button) != spoken) AutomationProperties.SetName(slot.Button, spoken);
            ShapeFigureButton(slot.Button, metric, input);
        }
        strip.Opacity = input.Faded ? 0.38 : 1;
        if (hoveredFigure is { } pointed && input.Figures != null && !input.Faded)
            ShowFigureHover(strip, pointed, input.Hero, input.Figures, input.Activity, input.HeroEmpty);
    }

    /// <summary>A figure as drawn inside its button: its name, the number (or a loading block), the bright stretch under the curve's own.</summary>
    private FrameworkElement FigureContent(StripSlot slot, Hero metric, string? value, double size, StripInput input)
    {
        var figures = input.Figures;
        bool faded = input.Faded, isCurve = metric == input.Hero;
        bool muted = RecentUsageStrip.Muted(metric, input.UsageEmpty, RecentUsageStrip.ActiveEmpty(input.Activity.Report));
        double width = RecentUsageStrip.CellWidth(metric);
        var cell = new Grid { Width = width, Height = RecentUsageStrip.Height, Background = Theme.Transparent };
        var name = Theme.T(RecentUsageFigures.Label(metric), 11, Face.Text, Wt.Regular, NameBrush(isCurve || hoveredFigure == metric));
        slot.Name = name;
        cell.Children.Add(Theme.AtBaseline(name, Theme.BaselineIn(RecentUsageStrip.NameHeight, (11, Face.Text))));
        if (value != null)
        {
            var parts = RecentUsageNumber.Parts(value);
            double ink = RecentUsageStrip.LeadingInk(parts, size);
            // The number's line box is its size, at the bottom of the value area (the baseline about a seventh of it up).
            double baseline = RecentUsageStrip.ValueHeight - size + Theme.BaselineIn(size, (size, Face.Mono));
            var roll = figures == null || faded ? null
                : usageRoll.Read(RecentUsageFigures.Row(metric), value, figures.Amount(metric), Environment.TickCount64);
            var number = RollingNumber.AtBaseline(StripNumber(parts, size, muted), roll, old => StripNumber(RecentUsageNumber.Parts(old), size, muted),
                baseline, width + ink, RecentUsageStrip.ValueHeight + RecentUsageStrip.Bottom);
            cell.Children.Add(Theme.At(number, -ink, RecentUsageStrip.NameHeight));
        }
        else
        {
            cell.Children.Add(Theme.At(new Border { Width = 56, Height = 18, CornerRadius = new CornerRadius(4), Background = Theme.Placeholder },
                0, RecentUsageStrip.NameHeight + RecentUsageStrip.ValueHeight - 3 - 18));
        }
        if (isCurve)
            cell.Children.Add(new Rectangle { Height = 1.5, Fill = Theme.Solid(Theme.InkC(0.92)), VerticalAlignment = VerticalAlignment.Bottom });
        return cell;
    }

    /// <summary>
    /// The hover block under a figure (134p): over 活跃 its exact time and how many
    /// AIs ran in parallel; over the curve's own figure (费用, Token, 缓存) its exact
    /// value and what a click does. It covers the peak's label whole or steps under it.
    /// </summary>
    private void ShowFigureHover(FrameworkElement strip, Hero metric, Hero hero, RecentUsageFigures figures, ActivityState activity, bool heroEmpty)
    {
        string? primary, secondary;
        if (metric == Hero.ActiveTime)
        {
            primary = ActivityValue(figures, activity) == null ? null : figures.ExactActive;
            secondary = activity.Report?.PanelHelp is { Length: > 0 } help ? help : null;
        }
        else if (metric == hero && !heroEmpty)
        {
            primary = figures.ExactText(metric);
            secondary = primary == null ? null : figures.UnitHint(metric);
        }
        else return;
        if ((primary ?? secondary) == null) return;
        var block = HoverBlock(primary, secondary);
        block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var frame = RecentUsageStrip.FigureHover(metric, new((float)block.DesiredSize.Width, (float)block.DesiredSize.Height), peakLabel);
        ShowUsageFloat(strip, frame.X, PlotTop + frame.Y, block);
    }

    /// <summary>A missing active time draws a loading block while it is read; a finished read can show 「—」.</summary>
    private static string? ActivityValue(RecentUsageFigures figures, ActivityState activity) =>
        activity.Report == null && activity.Loading ? null : figures.Text(Hero.ActiveTime);

    /// <summary>
    /// A big number (Mac <c>RecentUsageStripNumber</c>, #257): integer and decimal one
    /// size and colour, JetBrains Mono Light, tracked 6 % tighter, the point 0.1 em
    /// closer on each side; the currency sign and unit six tenths of it, a weight up,
    /// on the same baseline. Nothing in the period: all 30 %; 「—」 steps back.
    /// </summary>
    private static TextBlock StripNumber(IReadOnlyList<NumberPart> parts, double size, bool muted)
    {
        var tb = Theme.Block();
        bool dash = !parts.Any(p => p.Text.Any(char.IsAsciiDigit));
        tb.Foreground = dash ? Theme.Tertiary : muted ? Theme.MutedFigure : Theme.Text;
        var digits = Theme.Figure;
        var unitWeight = Theme.Palette.IsDark ? Wt.Regular : Wt.Medium;
        double unit = RecentUsageStrip.UnitSize(size), k = size / 44, tracking = RecentUsageStrip.FigureTracking * size;
        // Tracking stops at a run's last digit; before the point that digit gives up its 0.1 em instead.
        void Digits(string text, double trailing)
        {
            if (text.Length > 1) tb.Inlines.Add(Theme.R(text[..^1], size, Face.Mono, digits, null, tracking));
            tb.Inlines.Add(Theme.R(text[^1..], size, Face.Mono, digits, null, trailing));
        }
        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            bool beforePoint = i + 1 < parts.Count && parts[i + 1].Role == NumberRole.Fraction;
            double pointGap = -RecentUsageStrip.PointTightening * size;
            switch (part.Role)
            {
                case NumberRole.Symbol:
                    tb.Inlines.Add(Theme.R(part.Text, unit, Face.Mono, unitWeight, muted ? Theme.MutedFigure : Theme.Tertiary));
                    tb.Inlines.Add(Theme.Gap(RecentUsageStrip.SymbolGap));
                    break;
                case NumberRole.Integer when dash:
                    tb.Inlines.Add(Theme.R(part.Text, size, Face.Mono, digits));
                    break;
                case NumberRole.Integer:
                    Digits(part.Text, beforePoint ? pointGap : 0);
                    break;
                case NumberRole.Fraction:
                    tb.Inlines.Add(Theme.R(".", size, Face.Mono, digits, null, pointGap));
                    Digits(part.Text, 0);
                    break;
                default:
                    tb.Inlines.Add(Theme.Gap(2 * k));
                    tb.Inlines.Add(Theme.R(part.Text, unit, Face.Mono, unitWeight, muted ? Theme.MutedFigure : Theme.Secondary));
                    if (i + 1 < parts.Count && parts[i + 1].Role == NumberRole.Integer) tb.Inlines.Add(Theme.Gap(7 * k));
                    break;
            }
        }
        return tb;
    }

    /// <summary>The dark block a hover shows over a number (134p): the exact figure, then a note in the secondary colour.</summary>
    private static FrameworkElement HoverBlock(string? primary, string? secondary)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Height = 16 };
        double baseline = Theme.BaselineIn(16, (11, Face.Mono), (11, Face.Text));
        if (primary != null) line.Children.Add(Theme.AtBaseline(Theme.T(primary, 11, Face.Mono, Wt.Medium, Theme.Text), baseline));
        if (secondary != null) line.Children.Add(Theme.AtBaseline(Theme.T(secondary, 11, Face.Text, Wt.Regular, Theme.Secondary), baseline));
        return RaisedBlock(line, 7, new Thickness(9, 5, 9, 6));
    }

    /// <summary>The menus' and hover blocks' surface: <c>#2A2E34 → #22262B</c>, an 8 % top line, a soft shadow and a dark rim.</summary>
    private static FrameworkElement RaisedBlock(UIElement content, double radius, Thickness padding)
    {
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
        var inner = new Border { Padding = padding, Child = content };
        g.Children.Add(inner);
        Gauges.DropShadow(shadowHost, bg, 22, 8, 0.5f);
        return g;
    }

    // -- the curve, the card's whole width -----------------------------------------------------

    /// <summary>134s: 「暂无数据」 alone where 「加载中」 sits, centred on the curve's area; no axis, no second line.</summary>
    private static Grid EmptyMessage()
    {
        var g = new Grid { Width = RecentUsageStrip.Width, Height = Theme.CardBodyHeight };
        var text = Theme.T("暂无数据", 13, Face.Text, Wt.Regular, Theme.Secondary);
        var holder = new Grid { Height = CurveHeight, VerticalAlignment = VerticalAlignment.Top };
        holder.Children.Add(Theme.AtBaseline(text, Theme.BaselineIn(CurveHeight, (13, Face.Text)), HorizontalAlignment.Center));
        g.Children.Add(holder);
        return g;
    }

    /// <summary>134q: the baseline and 「加载中」 where the curve will be; after a read that brought nothing, only the baseline.</summary>
    private static Grid LoadingPlot(bool showsLabel)
    {
        var g = new Grid { Width = RecentUsageStrip.Width, Height = Theme.CardBodyHeight };
        var area = new Grid { Height = CurveHeight, VerticalAlignment = VerticalAlignment.Top };
        area.Children.Add(new Rectangle { Height = 1, Fill = Theme.Rule, VerticalAlignment = VerticalAlignment.Bottom });
        if (showsLabel) area.Children.Add(LoadingLabel());
        g.Children.Add(area);
        return g;
    }

    private static StackPanel LoadingLabel()
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(Icons.Spinner(12));
        label.Children.Add(Theme.T("加载中", 11, Face.Text, Wt.Regular, Theme.Secondary));
        return label;
    }

    /// <summary>
    /// The curve (134a–134d, #270): the filled curve with its end dot across the
    /// card, the peak's label over the peak (no dashed line), two ticks, the axis
    /// labels. The pointer snaps to a slot and shows its figures.
    /// </summary>
    private Grid Plot(RecentUsageChart chart, bool faded)
    {
        const double width = RecentUsageStrip.Width;
        var g = new Grid { Width = width, Height = Theme.CardBodyHeight };
        var area = new Grid { Height = CurveHeight, Width = width, VerticalAlignment = VerticalAlignment.Top, Background = Theme.Transparent };
        var curve = Curve(chart, width);
        curve.Opacity = faded ? 0.3 : 1;
        // Let the ink extend past the plot without moving its axis or growing the card.
        var ink = new Canvas { IsHitTestVisible = false };
        ink.Children.Add(curve);
        area.Children.Add(ink);
        if (!faded && chart.PeakX is double peakX)
        {
            var label = Theme.T(chart.PeakLabel, 11, Face.Mono, Wt.Regular, Theme.Secondary);
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            peakLabel = PanelLayout.PeakLabel(peakX, (float)width, (float)label.DesiredSize.Width);
            area.Children.Add(Theme.At(Theme.AtBaseline(label, PanelLayout.LabelTop + Theme.BaselineIn(PanelLayout.LabelHeight, (11, Face.Mono))), peakLabel.X, 0));
        }
        if (!faded && chart.HasKnownPoints)
        {
            foreach (var tick in chart.Ticks)
                area.Children.Add(Theme.At(new Rectangle { Width = 1, Height = 4, Fill = Theme.Solid(Theme.TextC(0.2)), IsHitTestVisible = false }, Math.Round(tick.X * width), CurveHeight - 4));
        }
        var hover = new Canvas { Width = width + PanelLayout.HoverRadius, Height = CurveHeight + PanelLayout.HoverRadius, IsHitTestVisible = false };
        var markers = new Canvas { IsHitTestVisible = false };
        markers.Children.Add(hover);
        area.Children.Add(markers);
        if (faded) area.Children.Add(LoadingLabel());
        var drawnLabel = peakLabel;
        void Show(int? index)
        {
            hoveredSlot = index;
            hover.Children.Clear();
            HideUsageFloat();
            if (faded || index is not int i || i >= chart.HoverPoints.Count) return;
            if (Marker(hover, chart, i, width, drawnLabel) is var (block, x, y)) ShowUsageFloat(area, x, y, block);
        }
        area.PointerMoved += (_, e) =>
        {
            if (faded) return;
            double x = e.GetCurrentPoint(area).Position.X / width;
            int nearest = Enumerable.Range(0, chart.HoverPoints.Count).MinBy(k => Math.Abs(chart.HoverPoints[k].X - x));
            if (chart.HoverPoints.Count > 0 && nearest != hoveredSlot)
            {
                Show(nearest);
                Note("hover curve-slot", "");
            }
        };
        area.PointerExited += (_, _) => Show(null);
        area.PointerCanceled += (_, _) => Show(null);
        if (hoveredSlot != null) area.SizeChanged += (_, _) => Show(hoveredSlot);
        g.Children.Add(area);

        var axis = Axis(chart, width, faded);
        axis.Opacity = faded ? 0.3 : 1;
        axis.Margin = new Thickness(0, CurveHeight + RecentUsageStrip.AxisSpacing, 0, 0);
        g.Children.Add(axis);
        return g;
    }

    /// <summary>9:00 … 11:00 … 13:00 … 现在.</summary>
    private static Grid Axis(RecentUsageChart chart, double width, bool faded)
    {
        var g = new Grid { Height = AxisHeight, Width = width, VerticalAlignment = VerticalAlignment.Top };
        double baseline = Theme.BaselineIn(AxisHeight, (11, Face.Mono));
        g.Children.Add(Theme.AtBaseline(Theme.Words(chart.StartLabel, 11, 4.4, Face.Mono, Wt.Regular, Theme.Secondary), baseline));
        if (!faded)
        {
            foreach (var tick in chart.Ticks)
            {
                var holder = new Grid { Width = 80, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(tick.X * width - 40, 0, 0, 0) };
                holder.Children.Add(Theme.AtBaseline(Theme.T(tick.Label, 11, Face.Mono, Wt.Regular, Theme.Secondary), baseline, HorizontalAlignment.Center));
                var canvas = new Canvas();
                Canvas.SetLeft(holder, tick.X * width - 40);
                holder.Margin = new Thickness(0);
                canvas.Children.Add(holder);
                g.Children.Add(canvas);
            }
        }
        // 「现在」 and 「今天」 stand out; a past last day reads like the others.
        bool present = chart.EndLabel.Length > 0 && !char.IsDigit(chart.EndLabel[0]);
        var end = present ? Theme.T(chart.EndLabel, 11, Face.Text, Wt.Medium, Theme.Text) : Theme.T(chart.EndLabel, 11, Face.Mono, Wt.Regular, Theme.Secondary);
        g.Children.Add(Theme.AtBaseline(end, present ? Theme.BaselineIn(AxisHeight, (11, Face.Text)) : baseline, HorizontalAlignment.Right));
        return g;
    }

    /// <summary>
    /// The filled curve: a monotone cubic through the slot points (never
    /// overshooting, so it stays under the peak's label), a gradient under it,
    /// a 1.5 DIP stroke, the baseline and the end dot.
    /// </summary>
    private static Canvas Curve(RecentUsageChart chart, double width)
    {
        var c = new Canvas { Width = width + PanelLayout.EndDotRadius, Height = CurveHeight + PanelLayout.EndDotRadius, IsHitTestVisible = false };
        c.Children.Add(new Line { X1 = 0, X2 = width, Y1 = CurveHeight - 0.5, Y2 = CurveHeight - 0.5, Stroke = Theme.Solid(Theme.InkC(0.14)), StrokeThickness = 1 });
        var points = chart.Curve.Select(p => new Point(p.X * width, PanelLayout.CurveY(p.Value, chart.Peak, (float)CurveHeight))).ToList();
        if (points.Count == 0) return c;
        double top = points.Min(p => p.Y);
        var fill = Monotone(points);
        fill.Segments.Add(new LineSegment { Point = new Point(points[^1].X, CurveHeight) });
        fill.Segments.Add(new LineSegment { Point = new Point(points[0].X, CurveHeight) });
        fill.IsClosed = true;
        fill.IsFilled = true;
        c.Children.Add(new Path { Data = Geo.Geometry(fill), Fill = Theme.AbsoluteVerticalGradient(Theme.CurveFillTop, Theme.CurveFillBottom, top, CurveHeight) });
        var line = Monotone(points);
        line.IsFilled = false;
        c.Children.Add(Geo.Stroke(Geo.Geometry(line), Theme.Solid(Theme.InkC(0.92)), 1.5));
        AddMarker(c, points[^1], PanelLayout.EndDotRadius, new Ellipse { Fill = Theme.Solid(Theme.InkC()) });
        return c;
    }

    private static void AddMarker(Canvas canvas, Point center, float radius, Ellipse marker)
    {
        var bounds = PanelLayout.MarkerBounds(new((float)center.X, (float)center.Y), radius);
        marker.Width = bounds.Width;
        marker.Height = bounds.Height;
        Canvas.SetLeft(marker, bounds.Left);
        Canvas.SetTop(marker, bounds.Top);
        canvas.Children.Add(marker);
    }

    /// <summary>Fritsch–Carlson monotone cubic (the design's <c>pchip</c>) as Bézier segments.</summary>
    private static PathFigure Monotone(IReadOnlyList<Point> p)
    {
        var f = new PathFigure { StartPoint = p[0], IsClosed = false };
        int n = p.Count;
        if (n < 2) return f;
        var slopes = new double[n - 1];
        for (int i = 0; i < n - 1; i++)
        {
            double dx = p[i + 1].X - p[i].X;
            slopes[i] = dx == 0 ? 0 : (p[i + 1].Y - p[i].Y) / dx;
        }
        var t = new double[n];
        t[0] = slopes[0];
        t[n - 1] = slopes[n - 2];
        for (int i = 1; i < n - 1; i++)
        {
            double l = slopes[i - 1], r = slopes[i];
            if (l * r <= 0) { t[i] = 0; continue; }
            double h0 = p[i].X - p[i - 1].X, h1 = p[i + 1].X - p[i].X;
            double w0 = 2 * h1 + h0, w1 = h1 + 2 * h0;
            t[i] = (w0 + w1) / (w0 / l + w1 / r);
        }
        for (int i = 0; i < n - 1; i++)
        {
            double h = (p[i + 1].X - p[i].X) / 3;
            f.Segments.Add(new BezierSegment
            {
                Point1 = new Point(p[i].X + h, p[i].Y + t[i] * h),
                Point2 = new Point(p[i + 1].X - h, p[i + 1].Y - t[i + 1] * h),
                Point3 = p[i + 1],
            });
        }
        return f;
    }

    /// <summary>The hovered slot: a line down to the axis and a ringed point on the curve; returns its figures' block and where it goes in the plot.</summary>
    private static (FrameworkElement Block, double X, double Y)? Marker(Canvas c, RecentUsageChart chart, int index, double width, RectangleF peakLabel)
    {
        var point = chart.HoverPoints[index];
        double x = point.X * width;
        double y = PanelLayout.CurveY(point.Value, chart.Peak, (float)CurveHeight);
        if (point.IsKnown)
        {
            var rule = new Rectangle { Width = 1, Height = Math.Max(0, CurveHeight - y), Fill = Theme.MutedFigure };
            Canvas.SetLeft(rule, x - 0.5);
            Canvas.SetTop(rule, y);
            c.Children.Add(rule);
            AddMarker(c, new Point(x, y), PanelLayout.HoverRadius, new Ellipse { Fill = Theme.Solid(Theme.MarkerFill), Stroke = Theme.Solid(Theme.InkC()), StrokeThickness = 1.5 });
        }
        if (index >= chart.Tooltips.Count) return null;
        var tip = chart.Tooltips[index];
        FrameworkElement block;
        double left, top;
        if (tip.Value is { } value)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Height = 22 };
            double baseline = Theme.BaselineIn(22, (11, Face.Mono));
            line.Children.Add(Theme.AtBaseline(Theme.Words(tip.Period, 11, 4.4, Face.Mono, Wt.Regular, Theme.Secondary), baseline));
            line.Children.Add(Theme.AtBaseline(Theme.T(value, 11, Face.Mono, Wt.Medium, Theme.Text), baseline));
            block = RaisedBlock(line, 6, new Thickness(8, 0, 8, 0));
            block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = block.DesiredSize;
            var origin = PanelLayout.LineTooltip(new System.Drawing.PointF((float)x, (float)y), new System.Drawing.SizeF((float)size.Width, (float)size.Height), (float)width, peakLabel);
            (left, top) = (origin.X, origin.Y);
        }
        else
        {
            var table = new StackPanel { Spacing = 2 };
            table.Children.Add(Sized(Theme.AtBaseline(Theme.T(tip.Period, 11, Face.Mono, Wt.Medium, Theme.Text), Theme.BaselineIn(16, (11, Face.Mono))), 16));
            var grid = new Grid { ColumnSpacing = 14 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            double baseline = Theme.BaselineIn(16, (11, Face.Text), (11, Face.Mono));
            for (int r = 0; r < tip.Rows.Count; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(16) });
                var l = Theme.AtBaseline(Theme.T(tip.Rows[r].Label, 11, Face.Text, Wt.Regular, Theme.Secondary), baseline);
                var v = Theme.AtBaseline(Theme.T(tip.Rows[r].Value, 11, Face.Mono, Wt.Regular, Theme.Text), baseline, HorizontalAlignment.Right);
                Grid.SetRow(l, r);
                Grid.SetRow(v, r);
                Grid.SetColumn(v, 1);
                grid.Children.Add(l);
                grid.Children.Add(v);
            }
            table.Children.Add(grid);
            block = RaisedBlock(table, 8, new Thickness(10, 7, 10, 8));
            block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = block.DesiredSize;
            var origin = PanelLayout.TableTooltip((float)x, new System.Drawing.SizeF((float)size.Width, (float)size.Height), (float)width, peakLabel);
            (left, top) = (origin.X, origin.Y);
        }
        return (block, left, top);
    }
}
