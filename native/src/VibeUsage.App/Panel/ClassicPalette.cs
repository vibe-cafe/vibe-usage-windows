using System.Collections.Generic;

namespace VibeUsage.App.Panel;

/// <summary>
/// Every color the classic panel draws, as 0xRRGGBB. Names follow
/// vibe-usage-app's <c>ClassicPalette</c> (Views/ClassicPalette.swift) so a
/// light palette can take Mac's light values one to one. The values are the
/// frozen Windows panel's (<c>src/</c>), the classic baseline on Windows, so
/// several differ from Mac's dark ones. Dark only for now.
/// </summary>
internal sealed record ClassicPalette
{
    public static ClassicPalette Dark { get; } = new();

    /// <summary>The palette the classic panel draws with.</summary>
    public static ClassicPalette Current => Dark;

    // -- surfaces and controls ------------------------------------------------------------------
    public uint Panel { get; init; } = 0x0A0A0A;
    public uint Card { get; init; } = 0x171717;
    public uint Rule { get; init; } = 0x292929;
    public uint Inset { get; init; } = 0x141414;
    public uint InsetBorder { get; init; } = 0x292929;
    public uint HeaderButton { get; init; } = 0x272727;
    public uint HeaderButtonBorder { get; init; } = 0x454545;
    public uint Chip { get; init; } = 0x292929;
    public uint SelectedSegment { get; init; } = 0x474747;
    public uint ProminentFill { get; init; } = 0xFFFFFF;
    public uint ProminentLabel { get; init; } = 0x000000;
    public uint LoadingBorder { get; init; } = 0x292929;

    // -- text and status ------------------------------------------------------------------------
    public uint Text { get; init; } = 0xFFFFFF;
    public uint SectionTitle { get; init; } = 0xA1A1A1;
    public uint SecondaryText { get; init; } = 0x808080;
    public uint Caption { get; init; } = 0x616161;
    public uint Hint { get; init; } = 0x737373;
    public uint ActionLabel { get; init; } = 0x808080;
    public uint NoticeText { get; init; } = 0xD1D1D1;
    public uint SignInTitle { get; init; } = 0xFFFFFF;
    public uint SignInDetail { get; init; } = 0x808080;
    public uint SignInInstruction { get; init; } = 0xA1A1A1;
    public uint LoadingLabel { get; init; } = 0xA1A1A1;
    public uint EmptyIcon { get; init; } = 0x4D4D4D;
    public uint Success { get; init; } = 0x33CC80;
    public uint Error { get; init; } = 0xEF4444;
    public uint DebugBadge { get; init; } = 0xFB923C;
    public uint UpdateBadge { get; init; } = 0x66B3FF;
    public uint UpdateBadgeFill { get; init; } = 0x1D2934;

    // -- subscription tabs, cards and meters ----------------------------------------------------
    public uint ProviderIcon { get; init; } = 0xFFFFFF;
    public uint SelectedTab { get; init; } = 0x1C1C1C;
    public uint SelectedTabBorder { get; init; } = 0x444444;
    public uint QuotaSettingsIcon { get; init; } = 0xA1A1A1;
    public uint PlanLabel { get; init; } = 0x8C8C8C;
    public uint ResetCredit { get; init; } = 0xF2B840;
    public uint RetryLabel { get; init; } = 0xC7C7C7;
    public uint WindowLabel { get; init; } = 0x999999;
    public uint EmptyWindowLabel { get; init; } = 0x666666;
    public uint QuotaNormal { get; init; } = 0xD9D9D9;
    public uint QuotaWarning { get; init; } = 0xF59E0B;
    public uint QuotaCritical { get; init; } = 0xF04545;
    public uint QuotaTrack { get; init; } = 0x373737;
    public uint Elapsed { get; init; } = 0x7A7A7A;
    public uint ElapsedTrack { get; init; } = 0x373737;

    public uint QuotaColor(double utilization) =>
        utilization < 70 ? QuotaNormal : utilization < 90 ? QuotaWarning : QuotaCritical;

    // -- filter controls and menu ---------------------------------------------------------------
    public uint ClearFilters { get; init; } = 0xFF6B6B;
    public uint PeriodStrip { get; init; } = 0x1A1A1A;
    public uint SelectedPeriod { get; init; } = 0x474747;
    public uint PeriodLabel { get; init; } = 0x808080;
    public uint FilterIcon { get; init; } = 0x949494;
    public uint FilterLabel { get; init; } = 0xA1A1A1;
    public uint FilterSummary { get; init; } = 0x6B6B6B;
    public uint ActiveFilterSummary { get; init; } = 0xDBDBDB;
    public uint FilterBorder { get; init; } = 0x262626;
    public uint ActiveFilterBorder { get; init; } = 0x424242;
    public uint Menu { get; init; } = 0x111214;
    public uint MenuBorder { get; init; } = 0x2E2E2E;
    public uint MenuLabel { get; init; } = 0x9E9E9E;
    public uint SelectedMenuRow { get; init; } = 0x1A1A1A;
    public uint CheckboxBorder { get; init; } = 0x616161;

    // -- trends and distributions ---------------------------------------------------------------
    public uint Cost { get; init; } = 0x33CC80;
    public uint ActiveTime { get; init; } = 0x6199FF;
    public uint InputBar { get; init; } = 0x8B8B8B;
    public uint OutputBar { get; init; } = 0xE8E8E8;
    public uint CachedBar { get; init; } = 0x4F4F4F;
    public IReadOnlyList<uint> Distribution { get; init; } = new uint[] { 0x3B82F6, 0x0FBA83, 0xF59E0B, 0xF04545, 0x8C5CF5, 0xED4D99 };
    public uint OtherSlice { get; init; } = 0x525252;
    public uint LegendLabel { get; init; } = 0xB3B3B3;
    public uint LegendValue { get; init; } = 0x8C8C8C;

    /// <summary>Slices past the top <see cref="Distribution"/> count are 「其他」.</summary>
    public uint SliceColor(int index) => index < Distribution.Count ? Distribution[index] : OtherSlice;

    // -- Windows only ----------------------------------------------------------------------------
    // Mac has no such element, or the frozen panel paints it apart from the
    // rest of its Mac paint. The comment names the Mac paint to follow.
    public uint LoadingFill { get; init; } = 0x282828;        // loadingMaterial
    public uint RefreshError { get; init; } = 0xFF6B6B;       // 用量刷新失败; none, error
    public uint QuotaError { get; init; } = 0xF87171;         // none, error
    public uint SettingsButton { get; init; } = 0x292929;     // headerButton (no border here)
    public uint EmptyTitle { get; init; } = 0xA1A1A1;         // 暂无数据; secondaryText
    public uint CodeLabel { get; init; } = 0xA1A1A1;          // 验证码; secondaryText
    public uint DateRange { get; init; } = 0x171717;          // inset
    public uint DateSeparator { get; init; } = 0xA1A1A1;      // caption
    public uint FilterChevron { get; init; } = 0xA1A1A1;      // caption
    public uint FamilyChevron { get; init; } = 0x808080;      // caption
    public uint TabWarning { get; init; } = 0xF2B840;         // quotaWarning
    public uint PlanFill { get; init; } = 0x373737;           // chip
    public uint RetryFill { get; init; } = 0x363636;          // chip
    public uint MeterDisclosure { get; init; } = 0x808080;    // planLabel
    public uint EmptyWindowMessage { get; init; } = 0xA1A1A1; // hint
    public uint SourceNote { get; init; } = 0xA3A3A3;         // hint
    public uint DataAsOf { get; init; } = 0xA1A1A1;           // 记录时间; none, hint
}
