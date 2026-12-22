using System.Collections.Generic;
using VibeUsage.Display;

namespace VibeUsage.App.State;

/// <summary>「› 详情」 inside 近期消耗 and the footer (#145 W4): what a scene opens and how the last sync went.</summary>
public sealed partial record DemoScene
{
    public bool DetailsExpanded { get; init; }
    /// <summary>The one Token / 费用 switch of the distributions.</summary>
    public Metric DistributionMetric { get; init; } = Metric.Tokens;
    public Dimension? OpenRemainder { get; init; }
    /// <summary>The sync state the fake backend reports first (idle, syncing, error) and the error's message.</summary>
    public string? SyncStatus { get; init; }
    public string? SyncMessage { get; init; }
    /// <summary>That error is a pause: the system proxy cannot be read (#210).</summary>
    public bool SyncPaused { get; init; }
    /// <summary>Linked to an account (136j is the unlinked one).</summary>
    public bool? Linked { get; init; }
}

public static partial class DemoScenes
{
    /// <summary>The 展开详情 and footer scenes (tests read them by card).</summary>
    public static IReadOnlyList<DemoScene> DetailScenes { get; } = Details();

    /// <summary>
    /// 「› 详情」 and the footer, as the Mac renderer draws them
    /// (PanelSnapshotTests 11–13, 30–31, 55–56, same numbers and titles), plus
    /// the Windows-only states (win-details-*): the cards counting a period, a
    /// tool, a terminal or a subscription, long names, many entries, where
    /// 「其余 N 个」 opens, cards over a billion Token and one in thousands, their small rows at their
    /// own size (vibe-usage-app#307).
    /// </summary>
    private static DemoScene[] Details()
    {
        string[] codex = ["codex"];
        return
        [
            new("11", "点开详情") { DetailsExpanded = true },
            new("12", "详情切到费用") { Usage = DemoUsageSet.Today, DetailsExpanded = true, DistributionMetric = Metric.Cost },
            new("13", "模型分布点开其余 3 个") { Usage = DemoUsageSet.Today, DetailsExpanded = true, OpenRemainder = Dimension.Model },
            new("30", "页脚-同步中") { SyncStatus = "syncing" },
            new("31", "页脚-同步出错") { SyncStatus = "error", SyncMessage = "同步失败: 连不上服务器" },
            new("55", "页脚-未链接") { Linked = false, SyncStatus = "error", SyncMessage = "同步超时" },
            new("56", "页脚-同步出错长原因") { SyncStatus = "error", SyncMessage = "同步失败: 本地同步工具读取历史记录时崩溃（RangeError: Invalid string length）。请更新 @vibe-cafe/vibe-usage 后重试；订阅配额监控可在设置中单独开启或关闭。" },

            new("win-details-week", "7D、工具 Codex，再展开：只算 Codex 这 7 天") { Usage = DemoUsageSet.Week, Period = Period.SevenDays, FilterSources = codex, DetailsExpanded = true },
            new("win-details-long-names", "名字太长：中间省略") { Usage = DemoUsageSet.LongNames, DetailsExpanded = true },
            new("win-details-selected", "点进 Claude：详情只算 Claude Code") { Usage = DemoUsageSet.Today, Selected = Provider.ClaudeCode, DetailsExpanded = true },
            new("win-details-single", "只有一个订阅：详情仍是全部用量") { Usage = DemoUsageSet.Today, Subscriptions = ["claudeCode"], DetailsExpanded = true },
            new("win-details-filter", "终端筛选 Mac-Studio") { Usage = DemoUsageSet.Today, FilterHosts = ["Mac-Studio"], DetailsExpanded = true },
            new("win-details-filter-empty", "筛选后没有用量") { Usage = DemoUsageSet.Today, FilterHosts = ["Mac-mini"], DetailsExpanded = true },
            new("win-details-many", "模型、工具很多：前三名加其余") { Usage = DemoUsageSet.Many, DetailsExpanded = true, SyncMovesUsage = true },
            new("win-details-remainder-up", "工具的其余：下面放不下时开在上面") { Usage = DemoUsageSet.Many, DetailsExpanded = true, OpenRemainder = Dimension.Tool },
            new("win-details-remainder-scroll", "模型的其余很长：列表滚动") { Usage = DemoUsageSet.Many, DetailsExpanded = true, OpenRemainder = Dimension.Model },
            new("win-details-billion", "过 10 亿（Mac 298-billion）") { Usage = DemoUsageSet.Billion, DetailsExpanded = true },
            new("win-details-billion-small", "过 10 亿的小项，点开其余 2 个（Mac 307-billion）") { Usage = DemoUsageSet.BillionSmallRows, DetailsExpanded = true, OpenRemainder = Dimension.Model },
            new("win-details-thousand", "千级的卡：几百 Token 的小项（Mac 307-thousand）") { Usage = DemoUsageSet.Thousands, DetailsExpanded = true },
        ];
    }
}
