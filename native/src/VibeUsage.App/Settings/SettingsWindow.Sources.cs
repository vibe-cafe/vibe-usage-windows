using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using VibeUsage.App.Panel;

namespace VibeUsage.App.Settings;

/// <summary>
/// 用量来源 (Mac <c>SettingsUsageSourcesPage</c>, modern): which tools' usage
/// is on this computer, read-only — every source found is synced. Name and
/// ID, the found ones first, the rest under 「未检测到」. 「反馈问题」 in the
/// title line works in every state of the page.
/// </summary>
internal sealed partial class SettingsWindow
{
    private const double SourceIdWidth = 132, SourceStatusWidth = 84;

    private void SourcesPage()
    {
        // With a list on screen; without one the card says 「正在检测…」.
        bool redetecting = model.DetectingSources && model.Sources is SourcesState.Loaded;
        // 14 between the words, less the 4 DIP each button's target reaches past them.
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        actions.Children.Add(HeaderAction("反馈问题", "source-feedback", model.OpenSourceFeedback, Icons.Feedback(Theme.Secondary),
            "去 GitHub 反馈，检测结果已填好", enabled: !model.PreparingFeedback, busy: model.PreparingFeedback));
        actions.Children.Add(HeaderAction("重新检测", "redetect-sources", model.RedetectSources, QuotaIcons.Refresh(Theme.Secondary),
            "重新检测本机用量来源", enabled: !model.DetectingSources, busy: redetecting));
        page.Children.Add(PageHeader("用量来源", UsageSources.Count(model.Sources), actions));

        switch (model.Sources)
        {
            case SourcesState.Loaded(var sources) when sources.Count > 0:
                page.Children.Add(Card(SourceTable(sources), top: 2));
                break;
            case SourcesState.Loaded:
                page.Children.Add(Card(SourceMessage(null, "暂无可检测的用量来源", Theme.Secondary)));
                break;
            case SourcesState.Failed failure:
                var kind = UsageSources.Kind(failure);
                page.Children.Add(Card(SourceMessage(StatusDot(kind), UsageSources.Text(failure), kind == StatusKind.Warning ? Theme.AmberBrush : Theme.RedBrush)));
                break;
            default:
                page.Children.Add(Card(SourceMessage(Icons.Spinner(12), "正在检测…", Theme.Secondary)));
                break;
        }
    }

    /// <summary>The one row in place of the table.</summary>
    private static Grid SourceMessage(FrameworkElement? mark, string text, Brush brush)
    {
        var line = new Grid { ColumnSpacing = mark == null ? 0 : 10 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (mark != null) line.Children.Add(mark);
        var tb = Wrapping(text, 13, brush);
        AutomationProperties.SetLiveSetting(tb, AutomationLiveSetting.Polite);
        Grid.SetColumn(tb, 1);
        line.Children.Add(tb);
        return Row(true, line, []);
    }

    private static StackPanel SourceTable(IReadOnlyList<UsageSource> sources)
    {
        var detected = sources.Where(s => s.Detected).ToArray();
        var missing = sources.Where(s => !s.Detected).ToArray();
        var table = new StackPanel();
        var header = SourceColumns(Caption("来源"), Caption("ID"), Caption("本机数据"));
        header.Height = 28;
        var rule = Theme.RuleLine(Theme.SettingsLine);
        rule.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumnSpan(rule, 3);
        header.Children.Add(rule);
        table.Children.Add(header);
        for (int i = 0; i < detected.Length; i++) table.Children.Add(SourceRow(detected[i], sources, i > 0));
        if (missing.Length > 0 && detected.Length > 0)
        {
            var title = new Grid { MinHeight = 26 };
            title.Children.Add(Theme.RuleLine(Theme.SettingsLine));
            title.Children.Add(Caption("未检测到"));
            table.Children.Add(title);
        }
        for (int i = 0; i < missing.Length; i++) table.Children.Add(SourceRow(missing[i], sources, i > 0));
        return table;
    }

    /// <summary>来源 · ID · 本机数据.</summary>
    private static Grid SourceColumns(FrameworkElement name, FrameworkElement id, FrameworkElement status)
    {
        var g = new Grid { ColumnSpacing = 10 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SourceIdWidth) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SourceStatusWidth) });
        g.Children.Add(name);
        Grid.SetColumn(id, 1);
        g.Children.Add(id);
        Grid.SetColumn(status, 2);
        g.Children.Add(status);
        return g;
    }

    private static Grid SourceRow(UsageSource source, IReadOnlyList<UsageSource> sources, bool separated)
    {
        const double nameWidth = CardInner - SourceIdWidth - SourceStatusWidth - 20;
        var merged = UsageSources.MergedText(source, sources);
        var name = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(TextLine(Theme.T(CutInMiddle(source.Name, nameWidth, 13, Face.Text, Wt.Medium), 13, Face.Text, Wt.Medium,
            source.Detected ? Theme.Text : Theme.Secondary), (13, Face.Text)));
        if (merged != null)
        {
            var into = Theme.T(merged, 11, Face.Text, Wt.Regular, Theme.Tertiary);
            into.TextTrimming = TextTrimming.CharacterEllipsis;
            name.Children.Add(TextLine(into, (11, Face.Text)));
        }
        ToolTipService.SetToolTip(name, source.Name);
        var id = TextLine(Theme.T(CutInMiddle(source.Id, SourceIdWidth, 11, Face.Mono, Wt.Regular), 11, Face.Mono, Wt.Regular,
            source.Detected ? Theme.Secondary : Theme.Tertiary), (11, Face.Mono));
        ToolTipService.SetToolTip(id, source.Id);
        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        status.Children.Add(StatusDot(source.Detected ? StatusKind.Ok : StatusKind.None));
        status.Children.Add(TextLine(Theme.T(source.Detected ? "已检测到" : "未检测到", 11, Face.Text, Wt.Regular, Theme.Secondary), (11, Face.Text)));

        var line = SourceColumns(name, id, status);
        line.Margin = new Thickness(0, 1, 0, 0);
        var slot = new Grid { MinHeight = (merged == null ? 36 : 46) + 1 };
        if (separated) slot.Children.Add(Theme.RuleLine(Theme.SettingsLine));
        slot.Children.Add(line);
        return slot;
    }
}
