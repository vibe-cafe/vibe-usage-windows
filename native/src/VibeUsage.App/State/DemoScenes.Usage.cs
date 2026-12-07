using System.Collections.Generic;
using VibeUsage.Display;

namespace VibeUsage.App.State;

/// <summary>近期消耗 (#96): the usage a scene reads and how the card is set.</summary>
public sealed partial record DemoScene
{
    public DemoUsageSet Usage { get; init; } = DemoUsageSet.Recent;
    /// <summary>The selected period; a custom one is the fixture's range (or its single day). 24H, as the Mac scenes since 12-04.</summary>
    public Period Period { get; init; } = Period.RollingDay;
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
    /// <summary>Today's active time only in this local hour (Mac <c>onlyActiveHour</c>: 10:00 has 48m at 1.4×).</summary>
    public int? OnlyActiveHour { get; init; }
    /// <summary>The 30-day read answers today's split (135a) scaled to this spend (Mac <c>thirtyDaySpend</c>).</summary>
    public double? ThirtyDaySpend { get; init; }
    public bool EmptyUsage { get; init; }
    public double Spend { get; init; }
    /// <summary>
    /// The backend syncs on its own 20 s after the panel first opened (as its schedule would,
    /// no control used); every sync ends with the panel's usage read again (as the real one
    /// does), and this scene's answer spends 10 % more than the one before (CI: a reading that
    /// changes the figures in place, #163).
    /// </summary>
    public bool SyncMovesUsage { get; init; }
}

public static partial class DemoScenes
{
    /// <summary>The 近期消耗 scenes (tests read them by card).</summary>
    public static IReadOnlyList<DemoScene> UsageScenes { get; } = Usage();

    /// <summary>
    /// 近期消耗, as the Mac renderer draws it (PanelSnapshotTests 14–25, 51–54,
    /// 57–64, same numbers and titles) on the 24H default, plus the
    /// Windows-only states (win-usage-*): the filter menu, custom dates, a
    /// subscription's activity still loading and other regressions the Mac
    /// list has no render for.
    /// </summary>
    private static DemoScene[] Usage()
    {
        string[] codex = ["codex"];
        return
        [
            new("14", "曲线是 Token") { Hero = Hero.Token },
            new("15", "曲线是活跃") { Hero = Hero.ActiveTime },
            new("16", "30 天-数字较长") { Period = Period.ThirtyDays },
            new("17", "费用换成人民币") { Period = Period.ThirtyDays, Cny = true },
            new("18", "指着曲线画的那个数字") { HeroHovered = true },
            new("19", "指着曲线") { HoveredSlot = 2 },
            new("20", "指着活跃") { ActivityHovered = true },
            new("21", "换周期-旧的变淡") { SwitchTo = Period.SevenDays },
            new("22", "第一次打开-还没读出来") { Usage = DemoUsageSet.None, UsageHangs = true, DetailsExpanded = true },
            new("23", "这段时间没有用量") { Usage = DemoUsageSet.None, DetailsExpanded = true },
            new("24", "读取失败") { Usage = DemoUsageSet.None, UsageFails = true, DetailsExpanded = true },
            new("25", "花了 71711 美元") { Usage = DemoUsageSet.Spend, Spend = 71_711.27, DetailsExpanded = true, DistributionMetric = Metric.Cost },
            new("51", "曲线是活跃-指着某个小时") { Hero = Hero.ActiveTime, HoveredSlot = 19 },
            new("52", "90 天-指着活跃-时长较长") { Period = Period.NinetyDays, ActivityHovered = true },
            new("53", "30 天-Token 换成万、亿") { Period = Period.ThirtyDays, Hero = Hero.Token, ChineseTokens = true },
            new("54", "指着活跃-浮层盖住峰值标签") { Period = Period.Today, Hero = Hero.Token, ChineseTokens = true, OnlyActiveHour = 10, ActivityHovered = true },
            new("57", "曲线是缓存") { Hero = Hero.Cached, HoveredSlot = 18 },
            new("58", "30 天-峰在中间偏右时指着活跃") { Period = Period.ThirtyDays, Hero = Hero.Token, ChineseTokens = true, ActivityHovered = true },
            new("59", "今天-峰值标签贴左边") { Period = Period.Today, PeakAtMidnight = true },
            new("60", "7 天-指着费用") { Period = Period.SevenDays, HeroHovered = true },
            new("61", "30 天-指着 Token") { Period = Period.ThirtyDays, Hero = Hero.Token, HeroHovered = true },
            new("62", "30 天-指着缓存") { Period = Period.ThirtyDays, Hero = Hero.Cached, HeroHovered = true },
            new("63", "30 天-有 Token 但费用全零") { Period = Period.ThirtyDays, ThirtyDaySpend = 0 },
            new("64", "30 天-指着 Token 峰顶") { Period = Period.ThirtyDays, Hero = Hero.Token, HoveredSlot = 18 },

            new("win-usage-today", "今天：9:00 到现在") { Period = Period.Today },
            new("win-usage-menu", "筛选菜单：四行") { MenuOpen = true },
            new("win-usage-menu-tool", "工具那一行，选了 Codex") { Period = Period.SevenDays, FilterSources = codex, MenuOpen = true, Submenu = "tool" },
            new("win-usage-filtered", "选好以后：7D、Codex") { Period = Period.SevenDays, FilterSources = codex },
            new("win-usage-menu-time", "自定义日期") { Period = Period.Custom, MenuOpen = true, Submenu = "time" },
            new("win-usage-custom", "自定义日期选好以后") { Period = Period.Custom },
            new("win-usage-menu-tools", "工具多选：Codex +1") { FilterSources = ["codex", "cursor"], MenuOpen = true, Submenu = "tool" },
            new("win-usage-menu-model", "模型按家族分组") { FilterModels = ["Opus 5.5", "Sonnet 5.5"], MenuOpen = true, Submenu = "model", ExpandedFamilies = ["claude"] },
            new("win-usage-locked", "点进 Codex：标题旁「Codex ×」，工具一行锁定") { MenuOpen = true, Selected = Provider.Codex },
            new("win-usage-subscription-empty", "点进 Cursor：这 7 天没有用量") { Period = Period.SevenDays, EmptyUsage = true, Selected = Provider.Cursor },
            new("win-usage-subscription-active", "点进 Codex：活跃读取中") { Selected = Provider.Codex, ActivityLoadsForSubscription = true },
            new("win-usage-subscription-active-curve", "点进 Codex：曲线是活跃，活跃读取中") { Selected = Provider.Codex, ActivityLoadsForSubscription = true, Hero = Hero.ActiveTime },
            new("win-usage-active-missing", "曲线是活跃，活跃时长没读到：不印峰值") { Hero = Hero.ActiveTime, ActivityFails = true },
            new("win-usage-30d-hover", "30D 费用：指着第 3 天，小块不盖峰值标签") { Period = Period.ThirtyDays, HoveredSlot = 2 },
            new("win-usage-peak-left-hover", "今天峰值在最左边，指着峰值") { Period = Period.Today, PeakAtMidnight = true, HoveredSlot = 0 },
            new("win-usage-custom-day", "自定义只选一天：按小时，活跃曲线") { Period = Period.Custom, SingleCustomDay = true, Hero = Hero.ActiveTime, HoveredSlot = 15 },
            new("win-usage-chips", "条件很多时标题那一行；所选模型没用量时活跃照画") { Period = Period.Custom, Hero = Hero.ActiveTime, FilterSources = ["codex", "cursor"], FilterModels = ["Opus 5.5"], FilterHosts = ["Hogans-MacBook-Pro"] },
            new("win-usage-long-terminal", "筛选：终端长名称") { Usage = DemoUsageSet.Many, MenuOpen = true, Submenu = "terminal" },
        ];
    }
}
