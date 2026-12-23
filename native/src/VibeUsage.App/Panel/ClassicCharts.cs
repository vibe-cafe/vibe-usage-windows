using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using VibeUsage.Display;

namespace VibeUsage.App.Panel;

internal sealed partial class PanelWindow
{
    private bool classicCny, classicChineseTotal, classicChineseCache;
    private int classicChartMode;
    private readonly HashSet<ClassicDimension> classicCostSlices = [];

    private FrameworkElement ClassicSummary(ClassicUsage data)
    {
        FrameworkElement Stat(string label, string value, uint color, Action? toggle = null, string? hint = null)
        {
            // font-bold in the frozen panel (SummaryCards) and on the Mac (SummaryCardsView): ￥ and 万 as heavy as the digits.
            var number = ClassicText(value, 20, color, (ushort)700);
            Typography.SetNumeralAlignment(number, FontNumeralAlignment.Tabular);
            var face = ClassicBox(Vertical(6, ClassicText(label, 12, Classic.SectionTitle), number), new Thickness(11, 13, 11, 13));
            if (toggle == null) return face;
            var b = Bare(face, "stat-" + label, label + "，" + value, () => { toggle(); Render(); }, tooltip: hint);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            return b;
        }
        var amount = data.Total;
        string exact(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
        return EqualColumns(8,
            Stat("预估费用", RecentUsageNumber.Cost(amount.Cost, classicCny).Replace('¥','￥'), Classic.Cost,
                () => classicCny = !classicCny, "点击切换美元/人民币；精确值：" + RecentUsageNumber.Cost(amount.Cost)),
            Stat("总 Token", ClassicUsage.Tokens(amount.TotalTokens, classicChineseTotal), Classic.Text,
                () => classicChineseTotal = !classicChineseTotal, "点击切换国际/中文单位；精确值：" + exact(amount.TotalTokens)),
            Stat("缓存 Token", ClassicUsage.Tokens(amount.Cached, classicChineseCache), Classic.Text,
                () => classicChineseCache = !classicChineseCache, "点击切换国际/中文单位；精确值：" + exact(amount.Cached)),
            Stat("活跃时长", ClassicUsage.Duration(data.ActiveSeconds), Classic.ActiveTime));
    }

    private FrameworkElement ClassicModes(string id, string[] labels, int selected, Action<int> pick)
    {
        var row = Across(2);
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            row.Children.Add(ClassicButton(labels[i], id + i, () => { pick(index); Render(); },
                i == selected ? Classic.Text : Classic.SecondaryText, i == selected ? Classic.SelectedSegment : Classic.Chip, 11, 12));
        }
        return ClassicBox(row, new Thickness(2), Classic.Chip, 14, stroke: 0);
    }

    private FrameworkElement ClassicTrend(ClassicUsage data)
    {
        var heading = Split(ClassicText(data.Hourly ? "每小时趋势" : "每日趋势", 13, Classic.SectionTitle),
            ClassicModes("trend", new[] { "Token", "费用", "活跃" }, classicChartMode, i => classicChartMode = i));
        const double height = 150, plotWidth = 408;
        double Value(ClassicBar p) => classicChartMode switch { 0 => p.Amount.TotalTokens, 1 => p.Amount.Cost, _ => p.Seconds };
        var max = Math.Max(classicChartMode switch { 0 => 1, 1 => .001, _ => 6 }, data.Bars.Select(Value).DefaultIfEmpty().Max());
        var peak = classicChartMode switch { 0 => ClassicUsage.Tokens((long)max), 1 => RecentUsageNumber.Cost(max), _ => ClassicUsage.Duration(max) };
        var axis = new Grid { Width = 44, Height = height };
        foreach (var (text, align) in new[] { (peak, VerticalAlignment.Top), ("0", VerticalAlignment.Bottom) })
        {
            var tick = ClassicMono(text, 11, Classic.Caption);
            tick.VerticalAlignment = align;
            tick.HorizontalAlignment = HorizontalAlignment.Right;
            axis.Children.Add(tick);
        }
        // Less the gap after the last bar: this card's border does take room, rounded apart from its padding
        // (150 %: 686 pixels left for the 687 of 44 + 6 + 408), and a row too wide by a pixel is clipped (#145).
        var plot = new Canvas { Width = plotWidth - 2, Height = height + 24 };
        var count = data.Bars.Count;
        var interval = data.Hourly ? count <= 12 ? 3 : count <= 18 ? 4 : 6
            : count <= 7 ? 1 : count <= 15 ? 3 : count <= 45 ? 7 : count <= 100 ? 14 : 30;
        for (int i = 0; i < count; i++)
        {
            var bar = data.Bars[i];
            double step = plotWidth / count;
            var cell = new Grid { Width = step, Height = height, Background = Theme.Transparent };
            var segments = Vertical(0);
            segments.VerticalAlignment = VerticalAlignment.Bottom;
            segments.Margin = new Thickness(0, 0, Math.Min(2, step / 2), 0);
            void Segment(double v, uint color) => segments.Children.Add(new Border { Height = v / max * height, Background = ClassicBrush(color) });
            if (classicChartMode == 0)
            {
                Segment(bar.Amount.Output, Classic.OutputBar);
                Segment(bar.Amount.Input, Classic.InputBar);
                Segment(bar.Amount.Cached, Classic.CachedBar);
            }
            else Segment(Value(bar), classicChartMode == 1 ? Classic.Cost : Classic.ActiveTime);
            cell.Children.Add(segments);
            Canvas.SetLeft(cell, step * i);
            plot.Children.Add(cell);
            string date = TimeZoneInfo.ConvertTime(bar.Start, model.Zone).ToString(data.Hourly ? "HH:mm" : "M/d", CultureInfo.InvariantCulture);
            string cost = "费用: " + RecentUsageNumber.Cost(bar.Amount.Cost);
            string cached = bar.Amount.Cached > 0 ? $"\n缓存: {ClassicUsage.Tokens(bar.Amount.Cached)}" : "";
            string tip = classicChartMode switch {
                0 => $"总 Token: {ClassicUsage.Tokens(bar.Amount.TotalTokens)}\n输入（含缓存写入）: {ClassicUsage.Tokens(bar.Amount.Input)}\n输出: {ClassicUsage.Tokens(bar.Amount.Output)}{cached}\n{cost}",
                1 => cost, _ => "活跃时长: " + ClassicUsage.Duration(bar.Seconds) };
            ToolTipService.SetToolTip(cell, date + "\n" + tip);
            if (i % interval != 0) continue;
            var label = ClassicText(date, 11, Classic.SecondaryText);
            label.Width = 46;
            label.TextAlignment = TextAlignment.Center;
            Canvas.SetLeft(label, Math.Clamp((i + .5) * step - 23, 0, plotWidth - 46));
            Canvas.SetTop(label, height + 8);
            plot.Children.Add(label);
        }
        axis.VerticalAlignment = VerticalAlignment.Top;
        return ClassicBox(Vertical(14, heading, Across(6, axis, plot)), new Thickness(14));
    }

    private FrameworkElement ClassicDistributions(ClassicUsage data)
    {
        FrameworkElement Card(ClassicDimension d)
        {
            bool cost = classicCostSlices.Contains(d);
            var title = Across(5, Icons.Fluent(DimensionIcon(d), 11, ClassicBrush(Classic.SecondaryText)),
                ClassicText(DimensionLabel(d) + "分布", 13, Classic.SectionTitle));
            var stack = Vertical(10, Split(title, ClassicModes("metric-" + d, new[] { "Token", "费用" }, cost ? 1 : 0,
                i => { if (i == 1) classicCostSlices.Add(d); else classicCostSlices.Remove(d); })));
            var slices = data.Slices(d);
            double Value(ClassicSlice s) => cost ? s.Amount.Cost : s.Amount.TotalTokens;
            var total = slices.Sum(Value);
            if (total <= 0)
            {
                var empty = ClassicText("暂无数据", 12, Classic.Caption);
                empty.HorizontalAlignment = HorizontalAlignment.Center;
                stack.Children.Add(Body(80, empty));
            }
            else
            {
                var ring = new Grid { Width = 90, Height = 90, HorizontalAlignment = HorizontalAlignment.Center };
                var canvas = new Canvas();
                ring.Children.Add(canvas);
                var legend = Vertical(6);
                double start = 0;
                for (int i = 0; i < slices.Count; i++)
                {
                    var slice = slices[i];
                    var pct = Value(slice) / total;
                    double end = start + pct * 360;
                    var color = ClassicBrush(Classic.SliceColor(i));
                    if (pct >= 1) canvas.Children.Add(new Ellipse { Width = 90, Height = 90, StrokeThickness = 11, Stroke = color });
                    else if (pct > 0) canvas.Children.Add(Geo.Stroke(Geo.Arc(45, 45, 39.5, start, end), color, 11, PenLineCap.Flat));
                    start = end;
                    var name = ClassicName(slice.Label, 11, Classic.LegendLabel);
                    ToolTipService.SetToolTip(name, slice.Label);
                    var percent = ClassicMono(pct * 100 < .1 ? "<0.1%" : FormattableString.Invariant($"{pct * 100:F1}%"), 11, Classic.Caption);
                    percent.Width = 42;
                    percent.TextAlignment = TextAlignment.Right;
                    var row = Split(name, Across(6, ClassicMono(cost ? RecentUsageNumber.Cost(slice.Amount.Cost) :
                        ClassicUsage.Tokens(slice.Amount.TotalTokens), 11, Classic.LegendValue), percent));
                    row.ColumnDefinitions.Insert(0, new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(name, 1);
                    Grid.SetColumn((FrameworkElement)row.Children[1], 2);
                    row.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = color });
                    legend.Children.Add(row);
                }
                var center = Vertical(1, ClassicText(cost ? "预估" : "Tokens", 9, Classic.Hint),
                    ClassicMono(cost ? RecentUsageNumber.Cost(total) : ClassicUsage.Tokens((long)total, center: true), 12, Classic.Text, 700));
                center.VerticalAlignment = VerticalAlignment.Center;
                center.HorizontalAlignment = HorizontalAlignment.Center;
                foreach (FrameworkElement item in center.Children) item.HorizontalAlignment = HorizontalAlignment.Center;
                ring.Children.Add(center);
                stack.Children.Add(ring);
                stack.Children.Add(legend);
            }
            return ClassicBox(stack, new Thickness(14));
        }
        return Vertical(10, EqualColumns(10, Card(ClassicDimension.Terminal), Card(ClassicDimension.Tool)),
            EqualColumns(10, Card(ClassicDimension.Model), Card(ClassicDimension.Project)));
    }
}
