using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using VibeUsage.App.Panel;
using Xunit;

namespace VibeUsage.App.Tests;

/// <summary>
/// The classic panel's two palettes: dark stays the frozen panel's values the
/// classic panel has drawn so far (so dark does not move), light is Mac
/// <c>ClassicPalette.light</c>.
/// </summary>
public sealed class ClassicPaletteTests
{
    private static readonly Dictionary<string, uint> DarkValues = new()
    {
        ["Panel"] = 0x0A0A0A,
        ["Card"] = 0x171717,
        ["Rule"] = 0x292929,
        ["Inset"] = 0x141414,
        ["InsetBorder"] = 0x292929,
        ["HeaderButton"] = 0x272727,
        ["HeaderButtonBorder"] = 0x454545,
        ["Chip"] = 0x292929,
        ["SelectedSegment"] = 0x474747,
        ["ProminentFill"] = 0xFFFFFF,
        ["ProminentLabel"] = 0x000000,
        ["LoadingBorder"] = 0x292929,
        ["Text"] = 0xFFFFFF,
        ["SectionTitle"] = 0xA1A1A1,
        ["SecondaryText"] = 0x808080,
        ["Caption"] = 0x616161,
        ["Hint"] = 0x737373,
        ["ActionLabel"] = 0x808080,
        ["NoticeText"] = 0xD1D1D1,
        ["SignInTitle"] = 0xFFFFFF,
        ["SignInDetail"] = 0x808080,
        ["SignInInstruction"] = 0xA1A1A1,
        ["LoadingLabel"] = 0xA1A1A1,
        ["EmptyIcon"] = 0x4D4D4D,
        ["Success"] = 0x33CC80,
        ["Error"] = 0xEF4444,
        ["DebugBadge"] = 0xFB923C,
        ["UpdateBadge"] = 0x66B3FF,
        ["UpdateBadgeFill"] = 0x1D2934,
        ["ProviderIcon"] = 0xFFFFFF,
        ["SelectedTab"] = 0x1C1C1C,
        ["SelectedTabBorder"] = 0x444444,
        ["QuotaSettingsIcon"] = 0xA1A1A1,
        ["PlanLabel"] = 0x8C8C8C,
        ["ResetCredit"] = 0xF2B840,
        ["RetryLabel"] = 0xC7C7C7,
        ["WindowLabel"] = 0x999999,
        ["EmptyWindowLabel"] = 0x666666,
        ["QuotaNormal"] = 0xD9D9D9,
        ["QuotaWarning"] = 0xF59E0B,
        ["QuotaCritical"] = 0xF04545,
        ["QuotaTrack"] = 0x373737,
        ["Elapsed"] = 0x7A7A7A,
        ["ElapsedTrack"] = 0x373737,
        ["ClearFilters"] = 0xFF6B6B,
        ["PeriodStrip"] = 0x1A1A1A,
        ["SelectedPeriod"] = 0x474747,
        ["PeriodLabel"] = 0x808080,
        ["FilterIcon"] = 0x949494,
        ["FilterLabel"] = 0xA1A1A1,
        ["FilterSummary"] = 0x6B6B6B,
        ["ActiveFilterSummary"] = 0xDBDBDB,
        ["FilterBorder"] = 0x262626,
        ["ActiveFilterBorder"] = 0x424242,
        ["Menu"] = 0x111214,
        ["MenuBorder"] = 0x2E2E2E,
        ["MenuLabel"] = 0x9E9E9E,
        ["SelectedMenuRow"] = 0x1A1A1A,
        ["CheckboxBorder"] = 0x616161,
        ["Cost"] = 0x33CC80,
        ["ActiveTime"] = 0x6199FF,
        ["InputBar"] = 0x8B8B8B,
        ["OutputBar"] = 0xE8E8E8,
        ["CachedBar"] = 0x4F4F4F,
        ["OtherSlice"] = 0x525252,
        ["LegendLabel"] = 0xB3B3B3,
        ["LegendValue"] = 0x8C8C8C,
        ["LoadingFill"] = 0x282828,
        ["RefreshError"] = 0xFF6B6B,
        ["QuotaError"] = 0xF87171,
        ["SettingsButton"] = 0x292929,
        ["EmptyTitle"] = 0xA1A1A1,
        ["CodeLabel"] = 0xA1A1A1,
        ["DateRange"] = 0x171717,
        ["DateSeparator"] = 0xA1A1A1,
        ["FilterChevron"] = 0xA1A1A1,
        ["FamilyChevron"] = 0x808080,
        ["TabWarning"] = 0xF2B840,
        ["PlanFill"] = 0x373737,
        ["RetryFill"] = 0x363636,
        ["MeterDisclosure"] = 0x808080,
        ["EmptyWindowMessage"] = 0xA1A1A1,
        ["SourceNote"] = 0xA3A3A3,
        ["DataAsOf"] = 0xA1A1A1,
        ["Spinner"] = 0xE7EBEE,
    };

    private static readonly Dictionary<string, uint> LightValues = new()
    {
        ["Panel"] = 0xE8E8ED,
        ["Card"] = 0xF6F6F8,
        ["Rule"] = 0xD1D1D6,
        ["Inset"] = 0xDFDFE6,
        ["InsetBorder"] = 0xC8C8D0,
        ["HeaderButton"] = 0xF2F2F6,
        ["HeaderButtonBorder"] = 0xC7C7CF,
        ["Chip"] = 0xDCDCE3,
        ["SelectedSegment"] = 0xFAFAFC,
        ["ProminentFill"] = 0x0066D6,
        ["ProminentLabel"] = 0xFFFFFF,
        ["LoadingBorder"] = 0xD1D1D5,
        ["Text"] = 0x1D1D1F,
        ["SectionTitle"] = 0x48484D,
        ["SecondaryText"] = 0x525258,
        ["Caption"] = 0x5D5D64,
        ["Hint"] = 0x5F5F66,
        ["ActionLabel"] = 0x4B4B52,
        ["NoticeText"] = 0x242428,
        ["SignInTitle"] = 0x28282C,
        ["SignInDetail"] = 0x57575E,
        ["SignInInstruction"] = 0x2C2C30,
        ["LoadingLabel"] = 0x333338,
        ["EmptyIcon"] = 0x7E7E85,
        ["Success"] = 0x0B783B,
        ["Error"] = 0xC21F28,
        ["DebugBadge"] = 0x914300,
        ["UpdateBadge"] = 0x0054B2,
        ["UpdateBadgeFill"] = 0xC5D2E4,
        ["ProviderIcon"] = 0x1D1D1F,
        ["SelectedTab"] = 0xE1ECFA,
        ["SelectedTabBorder"] = 0x6BA1E6,
        ["QuotaSettingsIcon"] = 0x58585F,
        ["PlanLabel"] = 0x4E4E55,
        ["ResetCredit"] = 0x995000,
        ["RetryLabel"] = 0x0058BD,
        ["WindowLabel"] = 0x4E4E55,
        ["EmptyWindowLabel"] = 0x616168,
        ["QuotaNormal"] = 0x3A3A40,
        ["QuotaWarning"] = 0xAD5700,
        ["QuotaCritical"] = 0xC8232C,
        ["QuotaTrack"] = 0xDCDCE3,
        ["Elapsed"] = 0x7B7B83,
        ["ElapsedTrack"] = 0xE6E6EC,
        ["ClearFilters"] = 0xC21F28,
        ["PeriodStrip"] = 0xD8D8E0,
        ["SelectedPeriod"] = 0xF9F9FB,
        ["PeriodLabel"] = 0x4E4E55,
        ["FilterIcon"] = 0x54545B,
        ["FilterLabel"] = 0x38383E,
        ["FilterSummary"] = 0x5E5E65,
        ["ActiveFilterSummary"] = 0x0058BD,
        ["FilterBorder"] = 0xCFCFD6,
        ["ActiveFilterBorder"] = 0x5A94DB,
        ["Menu"] = 0xF9F9FB,
        ["MenuBorder"] = 0xC7C7CC,
        ["MenuLabel"] = 0x3C3C42,
        ["SelectedMenuRow"] = 0xE3EEFC,
        ["CheckboxBorder"] = 0x82828A,
        ["Cost"] = 0x0B783B,
        ["ActiveTime"] = 0x0066CC,
        ["InputBar"] = 0xBBBBC2,
        ["OutputBar"] = 0x242429,
        ["CachedBar"] = 0x6E6E75,
        ["OtherSlice"] = 0x8A8A92,
        ["LegendLabel"] = 0x2C2C30,
        ["LegendValue"] = 0x505057,
        ["LoadingFill"] = 0xF9F9FB,
        ["RefreshError"] = 0xC21F28,
        ["QuotaError"] = 0xC21F28,
        ["SettingsButton"] = 0xF2F2F6,
        ["EmptyTitle"] = 0x525258,
        ["CodeLabel"] = 0x525258,
        ["DateRange"] = 0xDFDFE6,
        ["DateSeparator"] = 0x5D5D64,
        ["FilterChevron"] = 0x5D5D64,
        ["FamilyChevron"] = 0x5D5D64,
        ["TabWarning"] = 0xAD5700,
        ["PlanFill"] = 0xDCDCE3,
        ["RetryFill"] = 0xDCDCE3,
        ["MeterDisclosure"] = 0x4E4E55,
        ["EmptyWindowMessage"] = 0x5F5F66,
        ["SourceNote"] = 0x5F5F66,
        ["DataAsOf"] = 0x5F5F66,
        ["Spinner"] = 0x1D1D1F,
    };

    private static IEnumerable<PropertyInfo> Colours() =>
        typeof(ClassicPalette).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.PropertyType == typeof(uint));

    [Fact]
    public void EveryColourIsPinnedInBothPalettes()
    {
        var names = Colours().Select(p => p.Name).OrderBy(n => n).ToArray();
        Assert.Equal(names, DarkValues.Keys.OrderBy(n => n).ToArray());
        Assert.Equal(names, LightValues.Keys.OrderBy(n => n).ToArray());
    }

    [Fact]
    public void DarkIsWhatTheClassicPanelHasDrawn()
    {
        foreach (var p in Colours()) Assert.True(DarkValues[p.Name] == (uint)p.GetValue(ClassicPalette.Dark)!, p.Name);
        Assert.Equal(new uint[] { 0x3B82F6, 0x0FBA83, 0xF59E0B, 0xF04545, 0x8C5CF5, 0xED4D99 }, ClassicPalette.Dark.Distribution);
    }

    [Fact]
    public void LightIsMacClassicPaletteLight()
    {
        foreach (var p in Colours()) Assert.True(LightValues[p.Name] == (uint)p.GetValue(ClassicPalette.Light)!, p.Name);
        Assert.Equal(new uint[] { 0x0070E0, 0x188C54, 0xC96800, 0xD43138, 0x7B4CE0, 0xCE2E7B }, ClassicPalette.Light.Distribution);
    }

    [Fact]
    public void EveryColourHasALightValueOfItsOwn()
    {
        // A colour added to dark only would stay dark on the light panel.
        foreach (var p in Colours())
            Assert.True((uint)p.GetValue(ClassicPalette.Light)! != (uint)p.GetValue(ClassicPalette.Dark)!, p.Name);
    }

    [Fact]
    public void MacPaintsWithOpacityAreTheirColourOnTheLightPanel()
    {
        // black 10 % and updateBadge #0054B2 15 % on the light panel #E8E8ED.
        Assert.Equal(Over(0x000000, 0.10, ClassicPalette.Light.Panel), ClassicPalette.Light.LoadingBorder);
        Assert.Equal(Over(0x0054B2, 0.15, ClassicPalette.Light.Panel), ClassicPalette.Light.UpdateBadgeFill);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheAppearancePicksThePalette(bool light) =>
        Assert.Same(light ? ClassicPalette.Light : ClassicPalette.Dark, ClassicPalette.For(light));

    private static uint Over(uint rgb, double alpha, uint under)
    {
        uint Channel(int shift) => (uint)System.Math.Round(((rgb >> shift) & 0xFF) * alpha + ((under >> shift) & 0xFF) * (1 - alpha));
        return (Channel(16) << 16) | (Channel(8) << 8) | Channel(0);
    }
}
