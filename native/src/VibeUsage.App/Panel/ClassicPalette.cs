using System.Collections.Generic;

namespace VibeUsage.App.Panel;

/// <summary>
/// Every color the classic panel draws, as 0xRRGGBB. Names follow
/// vibe-usage-app's <c>ClassicPalette</c> (Views/ClassicPalette.swift). Dark
/// takes the frozen Windows panel's values (<c>src/</c>), the classic baseline
/// on Windows, so several differ from Mac's dark ones; the frozen panel has no
/// light look, so <see cref="Light"/> takes Mac's <c>ClassicPalette.light</c>
/// one to one. A Mac paint with opacity is the opaque colour it makes on the
/// surface under it.
/// </summary>
internal sealed record ClassicPalette
{
    public static ClassicPalette Dark { get; } = new();

    /// <summary>Mac <c>ClassicPalette.light</c> (Settings → 外观 → 浅色, or 跟随系统 in a light system).</summary>
    public static ClassicPalette Light { get; } = new()
    {
        Panel = 0xE8E8ED, Card = 0xF6F6F8, Rule = 0xD1D1D6, Inset = 0xDFDFE6, InsetBorder = 0xC8C8D0,
        HeaderButton = 0xF2F2F6, HeaderButtonBorder = 0xC7C7CF, Chip = 0xDCDCE3, SelectedSegment = 0xFAFAFC,
        ProminentFill = 0x0066D6, ProminentLabel = 0xFFFFFF,
        LoadingBorder = 0xD1D1D5, // black 10 % on the panel

        Text = 0x1D1D1F, SectionTitle = 0x48484D, SecondaryText = 0x525258, Caption = 0x5D5D64, Hint = 0x5F5F66,
        ActionLabel = 0x4B4B52, NoticeText = 0x242428, SignInTitle = 0x28282C, SignInDetail = 0x57575E,
        SignInInstruction = 0x2C2C30, LoadingLabel = 0x333338, EmptyIcon = 0x7E7E85, Success = 0x0B783B,
        Error = 0xC21F28, DebugBadge = 0x914300, UpdateBadge = 0x0054B2,
        UpdateBadgeFill = 0xC5D2E4, // updateBadge 15 % on the panel

        ProviderIcon = 0x1D1D1F, SelectedTab = 0xE1ECFA, SelectedTabBorder = 0x6BA1E6, QuotaSettingsIcon = 0x58585F,
        PlanLabel = 0x4E4E55, ResetCredit = 0x995000, RetryLabel = 0x0058BD, WindowLabel = 0x4E4E55,
        EmptyWindowLabel = 0x616168, QuotaNormal = 0x3A3A40, QuotaWarning = 0xAD5700, QuotaCritical = 0xC8232C,
        QuotaTrack = 0xDCDCE3, Elapsed = 0x7B7B83, ElapsedTrack = 0xE6E6EC,

        ClearFilters = 0xC21F28, PeriodStrip = 0xD8D8E0, SelectedPeriod = 0xF9F9FB, PeriodLabel = 0x4E4E55,
        FilterIcon = 0x54545B, FilterLabel = 0x38383E, FilterSummary = 0x5E5E65, ActiveFilterSummary = 0x0058BD,
        FilterBorder = 0xCFCFD6, ActiveFilterBorder = 0x5A94DB, Menu = 0xF9F9FB, MenuBorder = 0xC7C7CC,
        MenuLabel = 0x3C3C42, SelectedMenuRow = 0xE3EEFC, CheckboxBorder = 0x82828A,

        Cost = 0x0B783B, ActiveTime = 0x0066CC, InputBar = 0xBBBBC2, OutputBar = 0x242429, CachedBar = 0x6E6E75,
        Distribution = new uint[] { 0x0070E0, 0x188C54, 0xC96800, 0xD43138, 0x7B4CE0, 0xCE2E7B },
        OtherSlice = 0x8A8A92, LegendLabel = 0x2C2C30, LegendValue = 0x505057,

        // Windows only: each takes the light value of the Mac paint its comment below names. The loading
        // pill is a material on the Mac (regularMaterial); opaque here, as in dark, in the light floating
        // surfaces' colour (menu, tooltip).
        LoadingFill = 0xF9F9FB, RefreshError = 0xC21F28, QuotaError = 0xC21F28, SettingsButton = 0xF2F2F6,
        EmptyTitle = 0x525258, CodeLabel = 0x525258, DateRange = 0xDFDFE6, DateSeparator = 0x5D5D64,
        FilterChevron = 0x5D5D64, FamilyChevron = 0x5D5D64, TabWarning = 0xAD5700, PlanFill = 0xDCDCE3,
        RetryFill = 0xDCDCE3, MeterDisclosure = 0x4E4E55, EmptyWindowMessage = 0x5F5F66, SourceNote = 0x5F5F66,
        DataAsOf = 0x5F5F66, Spinner = 0x1D1D1F,
    };

    /// <summary>The palette for the appearance the panel shows.</summary>
    public static ClassicPalette For(bool light) => light ? Light : Dark;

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
    public uint Spinner { get; init; } = 0xE7EBEE;            // 加载中 and a quota being read; ProgressView (dark: the new panel's text, as drawn so far; light: text)
}
