using VibeUsage.Display;

namespace VibeUsage.App.State;

/// <summary>展开详情 (#96): the details cards a scene opens.</summary>
public sealed partial record DemoScene
{
    public bool DetailsExpanded { get; init; }
    public Dimension[] CostCards { get; init; } = [];
    public Dimension? OpenRemainder { get; init; }
}

public static partial class DemoScenes
{
    /// <summary>展开详情 (135), as the Mac renderer draws it.</summary>
    private static DemoScene[] Details()
    {
        string[] codex = ["codex"];
        return
        [
            new("135a", "展开详情：今天，四张卡，都按 Token") { Usage = DemoUsageSet.Today, DetailsExpanded = true },
            new("135b", "周期 7D、工具 Codex，再展开：只算 Codex 这 7 天") { Usage = DemoUsageSet.Week, Period = Period.SevenDays, FilterSources = codex, DetailsExpanded = true },
            new("135c", "模型分布换成费用：按钱排名次") { Usage = DemoUsageSet.Today, DetailsExpanded = true, CostCards = [Dimension.Model] },
            new("135c-all", "三个分布都按费用") { Usage = DemoUsageSet.Today, DetailsExpanded = true, CostCards = [Dimension.Model, Dimension.Terminal, Dimension.Tool] },
            new("135-cost-large", "花了 $71,711.27：环中心和近期消耗都写 $71711") { Usage = DemoUsageSet.Spend, Spend = 71_711.27, DetailsExpanded = true, CostCards = [Dimension.Model, Dimension.Terminal, Dimension.Tool] },
            new("135e", "名字太长：中间省略") { Usage = DemoUsageSet.LongNames, DetailsExpanded = true },
            new("135-selected", "点进 Claude：四张卡只算 Claude Code") { Usage = DemoUsageSet.Today, Selected = Provider.ClaudeCode, DetailsExpanded = true },
            new("135-single", "只有一个订阅：四张卡仍是全部用量") { Usage = DemoUsageSet.Today, Subscriptions = ["claudeCode"], DetailsExpanded = true },
            new("135-filter", "终端筛选 Mac-Studio") { Usage = DemoUsageSet.Today, FilterHosts = ["Mac-Studio"], DetailsExpanded = true },
            new("135-filter-empty", "筛选后没有用量") { Usage = DemoUsageSet.Today, FilterHosts = ["Mac-mini"], DetailsExpanded = true },
            new("135-empty", "这段时间没有用量") { Usage = DemoUsageSet.None, DetailsExpanded = true },
            new("135-loading", "第一次打开，用量还没读出来") { Usage = DemoUsageSet.Today, UsageHangs = true, DetailsExpanded = true },
            new("135-unavailable", "读取失败：写「—」，不写 0") { Usage = DemoUsageSet.Today, UsageFails = true, DetailsExpanded = true },
            new("135-many", "模型、工具很多：前三名加其余") { Usage = DemoUsageSet.Many, DetailsExpanded = true },
            new("135d", "其余 N 个：列表在行下面") { Usage = DemoUsageSet.Today, DetailsExpanded = true, OpenRemainder = Dimension.Model },
            new("135d-up", "工具的其余：下面放不下时开在上面") { Usage = DemoUsageSet.Many, DetailsExpanded = true, OpenRemainder = Dimension.Tool },
            new("135d-scroll", "模型的其余很长：列表滚动") { Usage = DemoUsageSet.Many, DetailsExpanded = true, OpenRemainder = Dimension.Model },
        ];
    }
}
