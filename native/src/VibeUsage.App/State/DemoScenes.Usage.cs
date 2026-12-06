using VibeUsage.Display;

namespace VibeUsage.App.State;

/// <summary>近期消耗 (#96): the usage a scene reads and how the card is set.</summary>
public sealed partial record DemoScene
{
    public DemoUsageSet Usage { get; init; } = DemoUsageSet.Recent;
    /// <summary>The selected period; a custom one is the fixture's range (or its single day).</summary>
    public Period Period { get; init; } = Period.Today;
    public bool SingleCustomDay { get; init; }
    public Hero Hero { get; init; } = Hero.Cost;
    public bool Cny { get; init; }
    public bool ChineseTokens { get; init; }
    public string[] FilterSources { get; init; } = [];
    /// <summary>Model filter by display name (the server's names).</summary>
    public string[] FilterModels { get; init; } = [];
    public string[] FilterHosts { get; init; } = [];
    public int? HoveredSlot { get; init; }
    public bool HeroHovered { get; init; }
    public bool ActivityHovered { get; init; }
    /// <summary>The filter menu open (with this submenu: 时间 / 终端 / 工具 / 模型).</summary>
    public bool MenuOpen { get; init; }
    public string? Submenu { get; init; }
    public string[] ExpandedFamilies { get; init; } = [];
    /// <summary>The first usage read never answers (134q).</summary>
    public bool UsageHangs { get; init; }
    /// <summary>The usage read fails.</summary>
    public bool UsageFails { get; init; }
    /// <summary>After the first read, the user picks this period, whose read does not answer (134r).</summary>
    public Period? SwitchTo { get; init; }
    public bool ActivityFails { get; init; }
    /// <summary>Active time is read again for a subscription's tool and has not answered.</summary>
    public bool ActivityLoadsForSubscription { get; init; }
    public bool PeakAtMidnight { get; init; }
    public bool EmptyUsage { get; init; }
    public double Spend { get; init; }
}

public static partial class DemoScenes
{
    /// <summary>近期消耗 (134), as the Mac renderer draws it.</summary>
    private static DemoScene[] Usage()
    {
        string[] codex = ["codex"];
        return
        [
            new("134a", "平时：今天"),
            new("134b", "鼠标停在曲线上") { HoveredSlot = 2 },
            new("134c", "24H：鼠标停在昨晚") { Period = Period.RollingDay, HoveredSlot = 6 },
            new("134d", "7D：一天一个点") { Period = Period.SevenDays },
            new("134e", "筛选菜单：四行") { MenuOpen = true },
            new("134f", "工具那一行，选了 Codex") { Period = Period.SevenDays, FilterSources = codex, MenuOpen = true, Submenu = "tool" },
            new("134g", "选好以后：7D、Codex") { Period = Period.SevenDays, FilterSources = codex },
            new("134h", "自定义日期") { Period = Period.Custom, MenuOpen = true, Submenu = "time" },
            new("134i", "自定义日期选好以后") { Period = Period.Custom },
            new("134j", "工具多选：Codex +1") { FilterSources = ["codex", "cursor"], MenuOpen = true, Submenu = "tool" },
            new("134k", "模型按家族分组") { FilterModels = ["Opus 5.5", "Sonnet 5.5"], MenuOpen = true, Submenu = "model", ExpandedFamilies = ["claude"] },
            new("134l", "Token 当大数字，悬停看细分") { Hero = Hero.Token, HoveredSlot = 5 },
            new("134m", "活跃当大数字") { Hero = Hero.ActiveTime },
            new("134n", "费用换成人民币") { Cny = true },
            new("134o", "Token 换成万、亿") { Hero = Hero.Token, ChineseTokens = true },
            new("134p", "鼠标停在大数字上") { HeroHovered = true },
            new("134q", "第一次打开，还没读出来") { UsageHangs = true },
            new("134r", "换了周期，旧的变淡") { SwitchTo = Period.SevenDays },
            new("134s", "这段时间没有用量") { EmptyUsage = true },
            new("134s-subscription", "点进 Cursor：这 7 天没有用量") { Period = Period.SevenDays, EmptyUsage = true, Selected = Provider.Cursor },
            new("134-active-hover", "活跃当大数字，悬停看 AI 工时") { Hero = Hero.ActiveTime, HoveredSlot = 1 },
            new("134-active-row", "悬停小数字「活跃」") { ActivityHovered = true },
            new("134-active-hero-hover", "活跃当大数字，悬停大数字") { Hero = Hero.ActiveTime, HeroHovered = true },
            new("134-90d", "90D：按周") { Period = Period.NinetyDays },
            new("134-30d", "30D") { Period = Period.ThirtyDays, Hero = Hero.Token },
            new("134-30d-hover", "30D 费用：悬停第 3 天，小块不盖峰值标签") { Period = Period.ThirtyDays, HoveredSlot = 2 },
            new("134-locked", "点进 Codex：工具一行锁定") { MenuOpen = true, Selected = Provider.Codex },
            new("134-custom-day", "自定义只选一天：按小时，活跃曲线") { Period = Period.Custom, SingleCustomDay = true, Hero = Hero.ActiveTime, HoveredSlot = 15 },
            new("134-unavailable", "读取失败：数字写「—」，不画曲线") { UsageFails = true },
            new("134-active-missing", "活跃当大数字，活跃时长没读到：不印峰值") { Hero = Hero.ActiveTime, ActivityFails = true },
            new("134-subscription-active-row", "点进 Codex：活跃小数字读取中") { Selected = Provider.Codex, ActivityLoadsForSubscription = true },
            new("134-subscription-active-hero", "点进 Codex：活跃大数字读取中") { Selected = Provider.Codex, ActivityLoadsForSubscription = true, Hero = Hero.ActiveTime },
            new("134-peak-left", "峰值在最左边：今天 0 点最贵，标签不压曲线") { PeakAtMidnight = true },
            new("134-peak-left-hover", "峰值在最左边，鼠标停在峰值上") { PeakAtMidnight = true, HoveredSlot = 0 },
            new("134-chips", "条件很多时标题那一行；所选模型没用量时活跃照画") { Period = Period.Custom, Hero = Hero.ActiveTime, FilterSources = ["codex", "cursor"], FilterModels = ["Opus 5.5"], FilterHosts = ["Hogans-MacBook-Pro"] },
            new("134-long-terminal", "筛选：终端长名称") { Usage = DemoUsageSet.Many, MenuOpen = true, Submenu = "terminal" },
        ];
    }
}
