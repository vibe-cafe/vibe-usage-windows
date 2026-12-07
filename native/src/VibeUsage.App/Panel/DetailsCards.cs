using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using VibeUsage.App.Shell;
using VibeUsage.Display;
using Windows.Foundation;
using Color = Windows.UI.Color;

namespace VibeUsage.App.Panel;

/// <summary>
/// 「› 详情」 inside 近期消耗 (Mac <c>ModernDetailsToggleRow</c>,
/// <c>ModernDisclosureBox</c>, <c>ModernDetailsCards.swift</c>; 12-04 design):
/// the row under the curve, with the Token / 费用 switch the three
/// distributions share once it is open; under it a box sunk into the card:
/// AI 工时, a rule, then 模型分布 | Token 构成 over 终端分布 | 工具分布. They count
/// what 近期消耗 counts (period, filters, the selected subscription's tool).
/// Rankings, shares, rank colours, ring ticks and number formats come from
/// the display library.
/// </summary>
internal sealed partial class PanelWindow
{
    private enum DetailsPhase { Figures, Loading, Empty, Unavailable }

    /// <summary>The space between the curve's axis and the 「› 详情」 row (Mac).</summary>
    private const double DetailsRowGap = 14.5;
    /// <summary>The figures under a distribution's title: a card is 252 tall on the 12-04 board.</summary>
    private const double DetailFiguresHeight = 252 - 2 * Theme.CardPadding - 20 - 8;

    private Dimension? openRemainder;
    private FrameworkElement? remainderList;

    /// <summary>The 「› 详情」 row: the chevron and 详情 open or close the box (the whole row's width); open, the switch at the right.</summary>
    private Grid DetailsToggleRow()
    {
        bool expanded = model.Panel.DetailsExpanded;
        var g = new Grid { Height = Disclosure.RowHeight, ColumnSpacing = 6 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var chevron = Disclosure.Chevron(expanded, Theme.Secondary);
        // Mid-way through opening or closing (a redraw), the chevron keeps the turn on screen.
        if (disclosure == DisclosureKind.Details) Disclosure.Turn(chevron, detailHost.Opacity);
        detailsChevron = chevron;
        var title = Theme.T("详情", 13, Face.Text, Wt.Medium, Theme.Secondary);
        var lead = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        lead.Children.Add(chevron);
        lead.Children.Add(Theme.AtBaseline(title, Theme.BaselineIn(Disclosure.RowHeight, (13, Face.Text))));
        var toggle = Bare(Sized(lead, Disclosure.RowHeight), "details", "详情", ToggleDetails, on =>
        {
            title.Foreground = on ? Theme.Text : Theme.Secondary;
            QuotaIcons.Paint(chevron, on ? Theme.Text : Theme.Secondary);
        });
        toggle.HorizontalAlignment = HorizontalAlignment.Stretch;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(toggle, expanded ? "已展开" : "已收起");
        g.Children.Add(toggle);
        if (expanded)
        {
            var metricSwitch = MetricSwitch(model.Panel.DistributionMetric);
            Grid.SetColumn(metricSwitch, 1);
            g.Children.Add(metricSwitch);
        }
        return g;
    }

    /// <summary>
    /// The box under 「› 详情」 (Mac <c>ModernDisclosureBox(vertical: 10)</c>): it reaches
    /// 8 DIP past the card's text on each side; inside, AI 工时, a rule and the four
    /// distributions, 10 DIP apart.
    /// </summary>
    private UIElement DetailsBox(DateTimeOffset now)
    {
        var box = new Grid();
        box.Children.Add(Disclosure.InsetWell(8));
        var stack = new StackPanel { Spacing = 10, Padding = new Thickness(8, 10, 8, 10) };
        detailCards.Clear();
        stack.Children.Add(WorkTimeRow());
        stack.Children.Add(new Rectangle { Height = 1, Fill = Theme.Hairline });
        stack.Children.Add(DetailsGrid(now));
        box.Children.Add(stack);
        detailsStack = stack;
        return box;
    }

    /// <summary>The box's lines as drawn: AI 工时, the rule, the distributions.</summary>
    private StackPanel? detailsStack;

    /// <summary>A distribution as drawn, which a reading changes in place (#163): its figures (ring and rows) and its 「其余 N 个」.</summary>
    private sealed class DetailCardParts(StackPanel body, StackPanel rows, string key)
    {
        public StackPanel Body { get; } = body;
        public StackPanel Rows { get; } = rows;
        public Button? Remainder { get; set; }
        /// <summary><see cref="DetailKey"/> as drawn.</summary>
        public string Key { get; set; } = key;
    }
    private readonly Dictionary<string, DetailCardParts> detailCards = [];

    /// <summary>What a distribution draws: its phase, whether it is faded, the metric, the total, each listed row and the rest.</summary>
    private static string DetailKey(Metric metric, UsageRanking? figures, DetailsPhase phase, bool stale) =>
        figures == null ? $"{phase}|{stale}|{metric}"
            : string.Join("|", phase, stale, metric, figures.Total.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                string.Join(";", figures.Listed.Select(r => $"{r.Name}={r.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}:{r.Color}")),
                string.Join(";", figures.RingTicks.Select(t => t?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-")),
                figures.Collapsed.Count, figures.RemainderValue.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                string.Join(";", figures.Collapsed.Select(r => $"{r.Name}={r.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}")));

    /// <summary>
    /// A reading reaches the open box (#163; Mac <c>ModernDetailsSection</c>): AI 工时 takes
    /// its new words; a distribution whose figures changed draws its ring and rows again in
    /// place, its 「其余 N 个」 button kept; an open 「其余」 list follows its new rows.
    /// </summary>
    private void RefreshDetailsBox(DateTimeOffset now)
    {
        if (detailsStack is not { Children.Count: 3 } || detailCards.Count == 0) return;
        if (workTimeValue is { } work && WorkTimeText() is var words && work.Text != words) work.Text = words;
        var (snapshot, phase, stale, metric) = DetailsInput(now);
        RefreshDetailCard("Model", metric, snapshot?.Ranking(Dimension.Model, metric), phase, stale, true, Dimension.Model);
        RefreshDetailCard("Token", Metric.Tokens, snapshot?.TokenComposition, phase, stale, false, null);
        RefreshDetailCard("Terminal", metric, snapshot?.Ranking(Dimension.Terminal, metric), phase, stale, true, Dimension.Terminal);
        RefreshDetailCard("Tool", metric, snapshot?.Ranking(Dimension.Tool, metric), phase, stale, true, Dimension.Tool);
        if (openRemainder is not { } open) return;
        if (!remainderRows.ContainsKey(open))
        {
            ShellLog.Write($"remainder {open} closed (no longer in the ranking)");
            openRemainder = null;
            remainderLayer.Children.Clear();
            remainderList = null;
            return;
        }
        // Rows above the button may have come or gone: the list goes under it once laid out, scrolled where it was.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => RenderRemainder(keepScroll: true));
    }

    private void RefreshDetailCard(string id, Metric metric, UsageRanking? ranking, DetailsPhase phase, bool stale, bool dynamicNames, Dimension? dimension)
    {
        if (!detailCards.TryGetValue(id, out var parts)) return;
        var figures = phase == DetailsPhase.Figures ? ranking : null;
        string key = DetailKey(metric, figures, phase, stale);
        if (key == parts.Key) return;
        parts.Key = key;
        parts.Body.Opacity = stale ? 0.38 : 1;
        parts.Body.Children.RemoveAt(0);
        parts.Body.Children.Insert(0, DistributionRing(figures, metric, phase));
        var kept = parts.Remainder;
        for (int i = parts.Rows.Children.Count - 1; i >= 0; i--)
            if (!ReferenceEquals(parts.Rows.Children[i], kept)) parts.Rows.Children.RemoveAt(i);
        int at = 0;
        if (figures != null)
            foreach (var row in figures.Listed) parts.Rows.Children.Insert(at++, DetailRow(row, metric, figures.Total, dynamicNames, null));
        if (dimension is not { } d) return;
        if (figures != null && figures.Collapsed.Count > 0)
        {
            if (kept != null) ShapeRemainderRow(kept, figures, metric, d);
            else parts.Rows.Children.Add(parts.Remainder = RemainderRow(figures, metric, d));
        }
        else if (kept != null)
        {
            parts.Rows.Children.Remove(kept);
            parts.Remainder = null;
            remainderRows.Remove(d);
        }
    }

    /// <summary>
    /// AI 工时, the box's first line (Mac <c>ModernDetailsWorkTimeRow</c>): from the
    /// same activity read as 活跃, 「—」 while it is read or none was recorded.
    /// </summary>
    private Grid WorkTimeRow()
    {
        var g = new Grid { Height = 20 };
        double baseline = Theme.BaselineIn(20, (12, Face.Text), (13, Face.Mono));
        g.Children.Add(Theme.AtBaseline(Theme.T("AI 工时", 12, Face.Text, Wt.Medium, Theme.Secondary), baseline));
        workTimeValue = Theme.T(WorkTimeText(), 13, Face.Mono, Wt.Medium, Theme.Text);
        g.Children.Add(Theme.AtBaseline(workTimeValue, baseline, HorizontalAlignment.Right));
        return g;
    }

    /// <summary>AI 工时's figure as drawn, whose words a reading changes in place.</summary>
    private TextBlock? workTimeValue;

    private string WorkTimeText()
    {
        var activity = model.Activity();
        return new RecentUsageFigures(null, activity.Loading ? null : activity.Report?.Summary, model.Panel).WorkTimeText;
    }

    /// <summary>模型分布 | Token 构成 over 终端分布 | 工具分布: 16 DIP and a rule between the columns, 14 DIP and a rule between the rows.</summary>
    /// <summary>The figures the distributions draw, their phase, whether they are faded (a new period loading) and the metric.</summary>
    private (UsageDisplaySnapshot? Snapshot, DetailsPhase Phase, bool Stale, Metric Metric) DetailsInput(DateTimeOffset now)
    {
        var figures = model.Figures(now);
        var snapshot = figures.Snapshot;
        var phase = figures.State switch
        {
            FiguresState.Loading => DetailsPhase.Loading,
            FiguresState.Unavailable => DetailsPhase.Unavailable,
            _ => snapshot!.Grid.Slots.Count == 0 ? DetailsPhase.Empty : DetailsPhase.Figures,
        };
        return (snapshot, phase, figures.State == FiguresState.Faded, model.Panel.DistributionMetric);
    }

    private Grid DetailsGrid(DateTimeOffset now)
    {
        var (snapshot, phase, stale, metric) = DetailsInput(now);
        var g = new Grid { ColumnSpacing = 16, RowSpacing = 14 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1) });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        UIElement Distribution(Dimension d, string title) =>
            DetailCard(d.ToString(), title, metric, snapshot?.Ranking(d, metric), phase, stale, dynamicNames: true, d);
        (UIElement Part, int Row, int Column)[] parts =
        [
            (Distribution(Dimension.Model, "模型分布"), 0, 0),
            (new Rectangle { Width = 1, Fill = Theme.Hairline }, 0, 1),
            (DetailCard("Token", "Token 构成", Metric.Tokens, snapshot?.TokenComposition, phase, stale, dynamicNames: false, null), 0, 2),
            (Distribution(Dimension.Terminal, "终端分布"), 2, 0),
            (new Rectangle { Width = 1, Fill = Theme.Hairline }, 2, 1),
            (Distribution(Dimension.Tool, "工具分布"), 2, 2),
        ];
        foreach (var (part, row, column) in parts)
        {
            Grid.SetRow((FrameworkElement)part, row);
            Grid.SetColumn((FrameworkElement)part, column);
            g.Children.Add(part);
        }
        var rule = new Rectangle { Height = 1, Fill = Theme.Hairline };
        Grid.SetRow(rule, 1);
        Grid.SetColumnSpan(rule, 3);
        g.Children.Add(rule);
        return g;
    }

    /// <summary>One distribution (Mac <c>ModernDetailCard</c>): its 12 DIP title, then 4 DIP down the ring and, 12 DIP under it, the rows.</summary>
    private UIElement DetailCard(string id, string title, Metric metric, UsageRanking? ranking, DetailsPhase phase, bool stale, bool dynamicNames, Dimension? dimension)
    {
        var figures = phase == DetailsPhase.Figures ? ranking : null;
        var card = new StackPanel { Spacing = 8 };
        card.Children.Add(Sized(Theme.AtBaseline(Theme.T(title, 12, Face.Text, Wt.Medium, Theme.Secondary), Theme.BaselineIn(20, (12, Face.Text))), 20));
        var body = new StackPanel { Spacing = 12, Padding = new Thickness(0, 4, 0, 0), MinHeight = DetailFiguresHeight, Opacity = stale ? 0.38 : 1 };
        body.Children.Add(DistributionRing(figures, metric, phase));
        var rows = new StackPanel();
        var parts = new DetailCardParts(body, rows, DetailKey(metric, figures, phase, stale));
        if (figures != null)
        {
            foreach (var row in figures.Listed) rows.Children.Add(DetailRow(row, metric, figures.Total, dynamicNames, null));
            if (dimension is { } d && figures.Collapsed.Count > 0) rows.Children.Add(parts.Remainder = RemainderRow(figures, metric, d));
        }
        body.Children.Add(rows);
        detailCards[id] = parts;
        card.Children.Add(body);
        return card;
    }

    /// <summary>The Token / 费用 pair on the 「› 详情」 row, the selected one lit; its text edge stays on the card's 28 DIP line (the chip padding hangs past it).</summary>
    private FrameworkElement MetricSwitch(Metric metric)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(0, 0, -8, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var option in new[] { Metric.Tokens, Metric.Cost })
        {
            var o = option;
            var chip = Chip(option == Metric.Tokens ? "Token" : "费用", mono: option == Metric.Tokens, on: option == metric,
                $"metric-{option}", () => model.SetDistributionMetric(o));
            if (option == metric) Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(chip, "已选中");
            row.Children.Add(chip);
        }
        return row;
    }

    // -- ring ----------------------------------------------------------------------------------

    /// <summary>
    /// 72 radial ticks around the total: each share has its run clockwise from
    /// the top in rank order, the last tick of every run left dark as the gap;
    /// without figures every tick is off. The total and its unit in the middle.
    /// </summary>
    private static Grid DistributionRing(UsageRanking? figures, Metric metric, DetailsPhase phase)
    {
        const double size = 88, inner = 34, outer = 43, lw = 1.7;
        var g = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };
        var c = new Canvas { Width = size, Height = size, IsHitTestVisible = false };
        var owners = figures?.RingTicks ?? new int?[72];
        var colors = figures == null ? [] : figures.Top.Select(r => RankColor(r.Color)).Append(RankColor(Display.RankColor.Gray)).ToArray();
        for (int i = 0; i < 72; i++)
        {
            double a = (i + 0.5) / 72 * 2 * Math.PI;
            double dx = Math.Sin(a), dy = -Math.Cos(a);
            var color = owners[i] is int owner && owner < colors.Length ? colors[owner] : figures == null ? Theme.InkOff : Theme.RingGap;
            c.Children.Add(new Line
            {
                X1 = size / 2 + dx * inner, Y1 = size / 2 + dy * inner, X2 = size / 2 + dx * outer, Y2 = size / 2 + dy * outer,
                Stroke = Theme.Solid(color), StrokeThickness = lw,
            });
        }
        g.Children.Add(c);
        var center = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        // 13 DIP; a figure wider than 56 DIP shrinks (to 75 % at most) rather than reach the ticks.
        FrameworkElement Value(string text, Brush brush, double opacity = 1)
        {
            var probe = Theme.T(text, 13, Face.Mono, Wt.Medium);
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double scale = probe.DesiredSize.Width <= 56 ? 1 : Math.Max(0.75, 56 / probe.DesiredSize.Width);
            var tb = Theme.T(text, 13 * scale, Face.Mono, Wt.Medium, brush);
            var box = Sized(Theme.AtBaseline(tb, Theme.BaselineIn(16, (13 * scale, Face.Mono)), HorizontalAlignment.Center), 16);
            box.Opacity = opacity;
            return box;
        }
        switch (phase)
        {
            case DetailsPhase.Figures:
                center.Children.Add(Value(DetailsFormat.Center(figures?.Total ?? 0, metric), Theme.Text));
                break;
            case DetailsPhase.Loading:
                var placeholder = new Grid { Height = 16 };
                placeholder.Children.Add(new Border { Width = 44, Height = 10, CornerRadius = new CornerRadius(3), Background = Theme.Placeholder, VerticalAlignment = VerticalAlignment.Center });
                center.Children.Add(placeholder);
                break;
            case DetailsPhase.Empty:
                center.Children.Add(Value(DetailsFormat.Center(0, metric), Theme.Text, 0.3));
                break;
            default:
                center.Children.Add(Value("—", Theme.Secondary));
                break;
        }
        var unit = Theme.T(metric == Metric.Tokens ? "Token" : "费用", 11, metric == Metric.Tokens ? Face.Mono : Face.Text, Wt.Regular, Theme.Secondary);
        center.Children.Add(Sized(Theme.AtBaseline(unit, Theme.BaselineIn(14, (11, metric == Metric.Tokens ? Face.Mono : Face.Text)), HorizontalAlignment.Center), 14));
        g.Children.Add(center);
        return g;
    }

    private static Color RankColor(Display.RankColor color) => color switch
    {
        Display.RankColor.Blue => Theme.RankBlue,
        Display.RankColor.Teal => Theme.RankTeal,
        Display.RankColor.Magenta => Theme.RankMagenta,
        _ => Theme.RankGray,
    };

    // -- rows ----------------------------------------------------------------------------------

    /// <summary>A ranked row: a 7 DIP swatch, the name (truncated in the middle when long), the value, the share in 32 DIP.</summary>
    private static Grid DetailRow(RankingRow row, Metric metric, double cardTotal, bool dynamicNames, Color? swatch)
    {
        var g = DetailRowLayout(swatch ?? RankColor(row.Color), Theme.Block(Theme.R(row.Name, 13, Face.Text, Wt.Medium)),
            DetailsFormat.Value(row.Value, metric, cardTotal), row.Share, dynamicNames, Theme.Text);
        if (dynamicNames) ToolTipService.SetToolTip(g, row.Name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(g, $"{row.Name} {DetailsFormat.Value(row.Value, metric, cardTotal)} {DetailsFormat.Share(row.Share)}");
        return g;
    }

    private static Grid DetailRowLayout(Color swatch, TextBlock name, string value, double share, bool middle, Brush brush)
    {
        var g = new Grid { Height = 22, Background = Theme.Transparent };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        double baseline = Theme.BaselineIn(22, (13, Face.Text), (13, Face.Mono), (11, Face.Mono));
        g.Children.Add(new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(2), Background = Theme.Solid(swatch), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center });
        name.Foreground = brush;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var nameBox = Theme.AtBaseline(middle ? MiddleTruncated(name) : name, baseline);
        nameBox.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(nameBox, 1);
        g.Children.Add(nameBox);
        var v = Theme.AtBaseline(Theme.T(value, 13, Face.Mono, Wt.Medium, brush, -0.26), baseline, HorizontalAlignment.Right);
        Grid.SetColumn(v, 2);
        g.Children.Add(v);
        var s = Theme.AtBaseline(Theme.T(DetailsFormat.Share(share), 11, Face.Mono, Wt.Regular, Theme.Secondary), baseline, HorizontalAlignment.Right);
        Grid.SetColumn(s, 3);
        g.Children.Add(s);
        return g;
    }

    /// <summary>A long model, terminal or tool name truncated in the middle (the distinguishing end stays): head …tail.</summary>
    private static TextBlock MiddleTruncated(TextBlock name)
    {
        string text = string.Concat(name.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().Select(r => r.Text));
        name.TextTrimming = TextTrimming.None;
        name.Loaded += (_, _) => Fit(name, text);
        name.SizeChanged += (_, _) => Fit(name, text);
        return name;
    }

    /// <summary>Fits <paramref name="text"/> in the column by cutting its middle, keeping as much of the head and tail (equally) as fits.</summary>
    private static void Fit(TextBlock tb, string text)
    {
        if (tb.Parent is not FrameworkElement parent || parent.ActualWidth <= 0) return;
        double room = parent.ActualWidth;
        static double Width(string t)
        {
            var probe = Theme.T(t, 13, Face.Text, Wt.Medium);
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return probe.DesiredSize.Width;
        }
        string shown = text;
        if (Width(text) > room + 0.5)
        {
            int low = 0, high = text.Length - 1;
            shown = "…";
            while (low <= high)
            {
                int keep = (low + high) / 2;
                int head = (keep + 1) / 2, tail = keep / 2;
                string candidate = text[..head] + "…" + text[^tail..];
                if (Width(candidate) <= room) { shown = candidate; low = keep + 1; }
                else high = keep - 1;
            }
        }
        if (tb.Inlines.Count == 1 && tb.Inlines[0] is Microsoft.UI.Xaml.Documents.Run run && run.Text != shown) run.Text = shown;
    }

    /// <summary>「其余 N 个」: opens the rest of the ranking in a raised list under the row.</summary>
    private Button RemainderRow(UsageRanking figures, Metric metric, Dimension dimension)
    {
        var layout = RemainderContent(figures, metric, dimension);
        Button? self = null;
        self = Bare(layout, "remainder-" + dimension, figures.RemainderLabel ?? "其余", () =>
        {
            openRemainder = openRemainder == dimension ? null : dimension;
            ShellLog.Write($"remainder {dimension} {(openRemainder == null ? "closed" : "opened")}");
            RenderRemainder();
        }, on =>
        {
            if (remainderNames.TryGetValue(dimension, out var name) && remainderRows.TryGetValue(dimension, out var entry) && ReferenceEquals(entry.Trigger, self))
                name.Foreground = on ? Theme.Text : Theme.Secondary;
        });
        self.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (openRemainder == dimension) self.Loaded += (_, _) => RenderRemainder();
        remainderRows[dimension] = (self, figures, metric);
        return self;
    }

    /// <summary>「其余 N 个」's line: the gray swatch, 其余 N 个, the rest's value and share.</summary>
    private Grid RemainderContent(UsageRanking figures, Metric metric, Dimension dimension)
    {
        var name = Theme.Block(Theme.R("其余 ", 13, Face.Text, Wt.Medium), Theme.R(figures.Collapsed.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), 13, Face.Mono, Wt.Medium), Theme.R(" 个", 13, Face.Text, Wt.Medium));
        remainderNames[dimension] = name;
        double share = figures.Total > 0 ? figures.RemainderValue / figures.Total : 0;
        return DetailRowLayout(RankColor(Display.RankColor.Gray), name, DetailsFormat.Value(figures.RemainderValue, metric, figures.Total), share, false, Theme.Secondary);
    }

    /// <summary>The same 「其余 N 个」 button takes the rest of a new reading (#163): its line, its name for Narrator, the list it opens.</summary>
    private void ShapeRemainderRow(Button button, UsageRanking figures, Metric metric, Dimension dimension)
    {
        bool lit = remainderNames.TryGetValue(dimension, out var old) && ReferenceEquals(old.Foreground, Theme.Text);
        button.Content = RemainderContent(figures, metric, dimension);
        if (lit) remainderNames[dimension].Foreground = Theme.Text;
        string spoken = figures.RemainderLabel ?? "其余";
        if (Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) != spoken) Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, spoken);
        remainderRows[dimension] = (button, figures, metric);
    }

    /// <summary>Each 「其余 N 个」's 其余 N 个 as drawn, which lights under the pointer.</summary>
    private readonly Dictionary<Dimension, TextBlock> remainderNames = [];

    private readonly Dictionary<Dimension, (Button Trigger, UsageRanking Figures, Metric Metric)> remainderRows = [];

    /// <summary>
    /// 135d: the rest of the ranking in a raised list continuing the card's
    /// rows, placed in the part of the scrolling middle that is on screen:
    /// under the row, above it when it does not fit, a long one scrolls.
    /// A click anywhere outside closes it and still reaches its target.
    /// </summary>
    private void RenderRemainder() => RenderRemainder(keepScroll: false);

    /// <summary>The open list's scroll, kept when a reading draws it again.</summary>
    private ScrollViewer? remainderScroll;

    private void RenderRemainder(bool keepScroll)
    {
        double scrolled = keepScroll && remainderScroll != null ? remainderScroll.VerticalOffset : 0;
        remainderLayer.Children.Clear();
        remainderList = null;
        remainderScroll = null;
        if (openRemainder is not { } d || !remainderRows.TryGetValue(d, out var entry) || entry.Trigger.XamlRoot == null) return;
        var (trigger, figures, metric) = entry;
        Rect row, visible;
        try
        {
            row = trigger.TransformToVisual(root).TransformBounds(new Rect(0, 0, trigger.ActualWidth, trigger.ActualHeight));
            visible = scroller.TransformToVisual(root).TransformBounds(new Rect(0, 0, scroller.ActualWidth, scroller.ActualHeight));
        }
        catch (ArgumentException)
        {
            return;
        }
        var frame = PanelLayout.RemainderList(new((float)row.X, (float)row.Y, (float)row.Width, (float)row.Height), figures.Collapsed.Count,
            new((float)visible.X, (float)visible.Y, (float)visible.Width, (float)visible.Height));
        var list = new StackPanel { Padding = new Thickness(9, 5, 9, 5) };
        foreach (var r in figures.Collapsed) list.Children.Add(DetailRow(r, metric, figures.Total, true, RankColor(Display.RankColor.Gray)));
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Disabled };
        remainderScroll = scroll;
        if (scrolled > 0) scroll.Loaded += (_, _) => scroll.ChangeView(null, scrolled, null, true);
        var surface = RaisedBlock(scroll, 9, new Thickness(0));
        surface.IsHitTestVisible = true;
        surface.Width = frame.Width;
        surface.Height = frame.Height;
        Canvas.SetLeft(surface, frame.X);
        Canvas.SetTop(surface, frame.Y);
        remainderLayer.Children.Add(surface);
        remainderList = surface;
        Note("remainder", d.ToString());
    }

    /// <summary>A press outside the open list and its row closes the list; the press goes on to its target.</summary>
    private void DismissRemainder(Point at)
    {
        if (openRemainder is not { } d || remainderList is not { } list) return;
        var inList = new Rect(Canvas.GetLeft(list), Canvas.GetTop(list), list.Width, list.Height).Contains(at);
        bool onTrigger = false;
        if (remainderRows.TryGetValue(d, out var entry) && entry.Trigger.XamlRoot != null)
            onTrigger = entry.Trigger.TransformToVisual(root).TransformBounds(new Rect(0, 0, entry.Trigger.ActualWidth, entry.Trigger.ActualHeight)).Contains(at);
        if (inList || onTrigger) return;
        openRemainder = null;
        remainderLayer.Children.Clear();
        remainderList = null;
        ShellLog.Write($"remainder {d} closed (outside)");
    }
}
