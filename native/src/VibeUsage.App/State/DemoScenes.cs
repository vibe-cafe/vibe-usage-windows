using System.Linq;
using VibeUsage.App.Shell;
using VibeUsage.Display;

namespace VibeUsage.App.State;

/// <summary>
/// One state of the panel for the CI screenshots, named after the Mac panel
/// renderer's scene (<c>PanelSnapshotTests.swift</c>) so the two images can
/// be put side by side. <c>win-*</c> scenes are states the Mac renderer does
/// not draw: Windows-only reasons and every row of
/// docs/SUBSCRIPTION_QUOTAS.md 「空态判定」.
/// </summary>
/// <remarks>
/// One file per card: 订阅配额 in <c>DemoScenes.Quota.cs</c> (with its
/// readings), 近期消耗 in <c>DemoScenes.Usage.cs</c>, 展开详情 in
/// <c>DemoScenes.Details.cs</c>. CI reads the ids and titles from every
/// <c>DemoScenes*.cs</c> (<c>native/ci/quota-screens.ps1</c>).
/// </remarks>
public sealed partial record DemoScene(string Id, string Title)
{
    /// <summary>Enabled subscriptions in Settings order (Mac 01: Claude, Codex, Cursor, Grok).</summary>
    public string[] Subscriptions { get; init; } = ["claudeCode", "codex", "cursor", "grok"];
    public Provider? Selected { get; init; }
    /// <summary>
    /// The <c>yearReview</c> field every usage reply of the scene carries, as raw JSON (the
    /// server's 年终总结 switch); null leaves it out, as an older server does.
    /// </summary>
    public string? YearReview { get; init; }
    /// <summary>An update is on offer (the header's 「发现更新」), as in 136b.</summary>
    public bool UpdateOffer { get; init; }
}

public static partial class DemoScenes
{
    public static DemoScene? Find(DemoScenario scenario) => All.FirstOrDefault(s => s.Id == scenario.Id);

    public static DemoScene For(DemoScenario scenario) => Find(scenario) ?? All[0];

    internal static Provider DisplayProvider(string id) => id switch
    {
        "codex" => Provider.Codex,
        "claudeCode" => Provider.ClaudeCode,
        "cursor" => Provider.Cursor,
        "kimi-code" => Provider.KimiCode,
        "grok" => Provider.Grok,
        "opencode-go" => Provider.OpenCodeGo,
        "zcode" => Provider.ZCode,
        _ => Provider.Antigravity,
    };

    public static readonly DemoScene[] All = [.. Quota(), .. Usage(), .. Details(),
        new("136j", "未登录：近期消耗和设备链接"),
        // CI (actions-smoke): from the code straight to a success whose account read is 1.5 s late.
        new("136j-land", "未登录：验证码画面直接登录成功，账号回读慢") { Linked = false },
        // CI (actions-smoke): approved, but config.json cannot be written on this computer.
        new("win-link-not-saved", "未登录：登录信息没存成") { Linked = false },
        // Settings → 外观's panel pictures (Mac AppearancePanelSample), shot by ci/screenshot.ps1 into Assets/AppearanceThumbnails.
        new("appearance-sample", "外观缩略图：Mac 样例") { Quotas = DemoQuotas.AppearanceSample, Usage = DemoUsageSet.AppearanceSample },
        new("136b", "顶栏：发现更新"),
        // The server's 年终总结 switch on (yearReview on /api/usage): the header's entry, alone and beside 「发现更新」.
        new("win-year-review", "顶栏：年终总结入口") { YearReview = YearReviewOn },
        new("win-year-review-update", "顶栏：年终总结入口和发现更新") { YearReview = YearReviewOn, UpdateOffer = true }];

    private const string YearReviewOn = """{"year":2026,"show":true}""";
}
