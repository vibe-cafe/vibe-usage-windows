using System;
using System.Collections.Generic;
using System.Linq;
using VibeUsage.App.Panel;
using Xunit;

namespace VibeUsage.App.Tests;

public sealed class PaletteTests
{
    /// <summary>The colour the panel drew before the palette existed: <c>Theme.Hex(rgb, alpha)</c>.</summary>
    private static uint Drawn(uint rgb, double alpha = 1) =>
        ((uint)(byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255) << 24) | rgb;

    public static IEnumerable<object[]> DarkColours()
    {
        var p = Palette.Dark;
        // Theme's own colours and brushes.
        yield return new object[] { "Panel", p.Panel, Drawn(0x131619) };
        yield return new object[] { "CardTop", p.CardTop, Drawn(0x1E2227) };
        yield return new object[] { "CardBottom", p.CardBottom, Drawn(0x181B1F) };
        yield return new object[] { "Well", p.Well, Drawn(0x0D1013) };
        yield return new object[] { "LampOn", p.LampOn, Drawn(0xEEF0F2) };
        yield return new object[] { "LampOff", p.LampOff, Drawn(0x2B3036) };
        yield return new object[] { "Amber", p.Amber, Drawn(0xE7B369) };
        yield return new object[] { "Red", p.Red, Drawn(0xE8796C) };
        yield return new object[] { "RankBlue", p.RankBlue, Drawn(0x608ECA) };
        yield return new object[] { "RankTeal", p.RankTeal, Drawn(0x4EB397) };
        yield return new object[] { "RankMagenta", p.RankMagenta, Drawn(0x9C5B88) };
        yield return new object[] { "RankGray", p.RankGray, Drawn(0xE7EBEE, 0.26) };
        yield return new object[] { "BlockTop", p.BlockTop, Drawn(0x2A2E34) };
        yield return new object[] { "BlockBottom", p.BlockBottom, Drawn(0x22262B) };
        yield return new object[] { "MarkerFill", p.MarkerFill, Drawn(0x1B1E23) };
        yield return new object[] { "SyncAlert", p.SyncAlert, Drawn(0xD9C28B) };
        yield return new object[] { "SyncAlertMark", p.SyncAlertMark, Drawn(0x413A2C) };
        yield return new object[] { "Text", p.Text, Drawn(0xE7EBEE) };
        yield return new object[] { "Strong", p.Strong, Drawn(0xE7EBEE, 0.86) };
        yield return new object[] { "Secondary", p.Secondary, Drawn(0xE7EBEE, 0.62) };
        yield return new object[] { "Tertiary", p.Tertiary, Drawn(0xE7EBEE, 0.5) };
        yield return new object[] { "Separator", p.Separator, Drawn(0xE7EBEE, 0.14) };
        yield return new object[] { "Chip", p.Chip, Drawn(0xE7EBEE, 0.1) };
        yield return new object[] { "Placeholder", p.Placeholder, Drawn(0xE7EBEE, 0.07) };
        yield return new object[] { "Rule", p.Rule, Drawn(0xE7EBEE, 0.08) };
        yield return new object[] { "Ink", p.Ink, Drawn(0xEDE9E1) };
        // Literals the views wrote out until now.
        yield return new object[] { "PanelEdge", p.PanelEdge, Drawn(0x383A3D) };
        yield return new object[] { "CardHighlight", p.CardHighlight, Drawn(0xFFFFFF, 0.07) };
        yield return new object[] { "CardShadow", p.CardShadow, Drawn(0x000000, 0.45) };
        yield return new object[] { "BlockHighlight", p.BlockHighlight, Drawn(0xFFFFFF, 0.08) };
        yield return new object[] { "BlockRim", p.BlockRim, Drawn(0x000000, 0.45) };
        yield return new object[] { "LampShade", p.LampShade, Drawn(0x000000, 0.8) };
        yield return new object[] { "LampDash", p.LampDash, Drawn(0xC9CDD1) };
        yield return new object[] { "MutedFigure", p.MutedFigure, Drawn(0xE7EBEE, 0.3) };
        yield return new object[] { "ProminentLabel", p.ProminentLabel, Drawn(0x16191C) };
        yield return new object[] { "InkOff", p.InkOff, Drawn(0xEDE9E1, 0.13) };
        yield return new object[] { "RingGap", p.RingGap, Drawn(0xEDE9E1, 0.07) };
        // Mac ModernTheme and ModernInsetWell (订阅配额 rows, #145 W2).
        yield return new object[] { "Hairline", p.Hairline, Drawn(0xE7EBEE, 0.1) };
        yield return new object[] { "Attention", p.Attention, Drawn(0xD2BC8A) };
        yield return new object[] { "BadgeMuted", p.BadgeMuted, Drawn(0x8E9296) };
        yield return new object[] { "BadgeMark", p.BadgeMark, Drawn(0x1D2025) };
        yield return new object[] { "BadgeRing", p.BadgeRing, Drawn(0x1C1F24) };
        yield return new object[] { "InsetTop", p.InsetTop, Drawn(0x000000, 0.26) };
        yield return new object[] { "InsetBottom", p.InsetBottom, Drawn(0x000000, 0.15) };
        yield return new object[] { "InsetShade", p.InsetShade, Drawn(0x000000, 0.6) };
        yield return new object[] { "InsetEdge", p.InsetEdge, Drawn(0x000000, 0.45) };
        yield return new object[] { "InsetLip", p.InsetLip, Drawn(0xFFFFFF, 0.07) };
        // Written out until the light palette came (the same values in dark).
        yield return new object[] { "ShadowColor", p.ShadowColor, Drawn(0x000000) };
        yield return new object[] { "LampGlow", p.LampGlow, Drawn(0xE7EBEE, 0.22) };
        yield return new object[] { "CurveFillTop", p.CurveFillTop, Drawn(0xEDE9E1, 0.28) };
        yield return new object[] { "CurveFillBottom", p.CurveFillBottom, Drawn(0xEDE9E1, 0.02) };
        yield return new object[] { "FieldInset", p.FieldInset, Drawn(0xE7EBEE, 0.08) };
        yield return new object[] { "SettingsLine", p.SettingsLine, Drawn(0xE7EBEE, 0.08) };
        yield return new object[] { "Selection", p.Selection, Drawn(0xE7EBEE, 0.1) };
        yield return new object[] { "HoverWash", p.HoverWash, Drawn(0xFFFFFF, 0.05) };
        yield return new object[] { "CaptionHover", p.CaptionHover, Drawn(0xFFFFFF, 0.08) };
        yield return new object[] { "CaptionPressed", p.CaptionPressed, Drawn(0xFFFFFF, 0.12) };
    }

    /// <summary>
    /// The Mac's light values (vibe-usage-app b54b499: ModernTheme, the
    /// constants next to its views and SettingsTheme.modernLight), and the
    /// Windows-only ones chosen for light.
    /// </summary>
    public static IEnumerable<object[]> LightColours()
    {
        var p = Palette.Light;
        const uint text = 0x171B1E, ink = 0x2C3136;
        yield return new object[] { "Panel", p.Panel, Drawn(0xE4E6E9) };
        yield return new object[] { "PanelEdge", p.PanelEdge, Drawn(text, 0.12) };
        yield return new object[] { "CardTop", p.CardTop, Drawn(0xF4F5F7) };
        yield return new object[] { "CardBottom", p.CardBottom, Drawn(0xEFF1F3) };
        yield return new object[] { "CardHighlight", p.CardHighlight, Drawn(0xFFFFFF, 0) };
        yield return new object[] { "CardShadow", p.CardShadow, Drawn(text, 0.1) };
        yield return new object[] { "BlockTop", p.BlockTop, Drawn(0xFFFFFF) };
        yield return new object[] { "BlockBottom", p.BlockBottom, Drawn(0xFFFFFF) };
        yield return new object[] { "BlockHighlight", p.BlockHighlight, Drawn(0xFFFFFF, 0) };
        yield return new object[] { "BlockRim", p.BlockRim, Drawn(text, 0.1) };
        yield return new object[] { "ShadowColor", p.ShadowColor, Drawn(text) };
        yield return new object[] { "Well", p.Well, Drawn(0xD5D8DD) };
        yield return new object[] { "LampShade", p.LampShade, Drawn(text, 0.22) };
        yield return new object[] { "LampGlow", p.LampGlow, Drawn(text, 0) };
        yield return new object[] { "LampOn", p.LampOn, Drawn(text) };
        yield return new object[] { "LampOff", p.LampOff, Drawn(0xECEEF0) };
        yield return new object[] { "LampDash", p.LampDash, Drawn(text) };
        yield return new object[] { "Text", p.Text, Drawn(text) };
        yield return new object[] { "Strong", p.Strong, Drawn(text, 0.86) };
        yield return new object[] { "Secondary", p.Secondary, Drawn(text, 0.68) };
        yield return new object[] { "Tertiary", p.Tertiary, Drawn(text, 0.56) };
        yield return new object[] { "MutedFigure", p.MutedFigure, Drawn(text, 0.46) };
        yield return new object[] { "Separator", p.Separator, Drawn(text, 0.14) };
        yield return new object[] { "Chip", p.Chip, Drawn(text, 0.1) };
        yield return new object[] { "Placeholder", p.Placeholder, Drawn(text, 0.07) };
        yield return new object[] { "Rule", p.Rule, Drawn(text, 0.08) };
        yield return new object[] { "ProminentLabel", p.ProminentLabel, Drawn(0xFFFFFF) };
        yield return new object[] { "Amber", p.Amber, Drawn(0xAA691B) };
        yield return new object[] { "Red", p.Red, Drawn(0xB63B32) };
        yield return new object[] { "Ink", p.Ink, Drawn(ink) };
        yield return new object[] { "InkOff", p.InkOff, Drawn(text, 0.16) };
        yield return new object[] { "RingGap", p.RingGap, Drawn(text, 0.08) };
        yield return new object[] { "CurveFillTop", p.CurveFillTop, Drawn(ink, 0.16) };
        yield return new object[] { "CurveFillBottom", p.CurveFillBottom, Drawn(ink, 0) };
        yield return new object[] { "RankBlue", p.RankBlue, Drawn(0x4477BD) };
        yield return new object[] { "RankTeal", p.RankTeal, Drawn(0x2A927A) };
        yield return new object[] { "RankMagenta", p.RankMagenta, Drawn(0x93507F) };
        yield return new object[] { "RankGray", p.RankGray, Drawn(text, 0.3) };
        yield return new object[] { "MarkerFill", p.MarkerFill, Drawn(0xFFFFFF) };
        yield return new object[] { "Hairline", p.Hairline, Drawn(text, 0.1) };
        yield return new object[] { "Attention", p.Attention, Drawn(0xAA691B) };
        yield return new object[] { "BadgeMuted", p.BadgeMuted, Drawn(0x7B8188) };
        yield return new object[] { "BadgeMark", p.BadgeMark, Drawn(0xFFFFFF) };
        yield return new object[] { "BadgeRing", p.BadgeRing, Drawn(0xF2F3F5) };
        yield return new object[] { "InsetTop", p.InsetTop, Drawn(0xE7E9EB) };
        yield return new object[] { "InsetBottom", p.InsetBottom, Drawn(0xEBEDEF) };
        yield return new object[] { "InsetShade", p.InsetShade, Drawn(text, 0.16) };
        yield return new object[] { "InsetEdge", p.InsetEdge, Drawn(text, 0.13) };
        yield return new object[] { "InsetLip", p.InsetLip, Drawn(0xFFFFFF, 0.65) };
        // ModernFooterBar 「同步出错」 (palette rendering, light: white ! on the attention circle).
        yield return new object[] { "SyncAlert", p.SyncAlert, Drawn(0xAA691B) };
        yield return new object[] { "SyncAlertMark", p.SyncAlertMark, Drawn(0xFFFFFF) };
        yield return new object[] { "FieldInset", p.FieldInset, Drawn(text, 0.06) };
        yield return new object[] { "SettingsLine", p.SettingsLine, Drawn(text, 0.09) };
        yield return new object[] { "Selection", p.Selection, Drawn(text, 0.09) };
        yield return new object[] { "HoverWash", p.HoverWash, Drawn(text, 0.05) };
        yield return new object[] { "CaptionHover", p.CaptionHover, Drawn(text, 0.08) };
        yield return new object[] { "CaptionPressed", p.CaptionPressed, Drawn(text, 0.12) };
    }

    [Theory]
    [MemberData(nameof(LightColours))]
    public void LightIsTheMacLightPanel(string name, uint actual, uint expected) =>
        Assert.True(actual == expected, $"{name}: {actual:X8}, expected {expected:X8}");

    [Fact]
    public void LightAsksForTheLightSystemThemeWithFainterShadows()
    {
        Assert.False(Palette.Light.IsDark);
        Assert.Equal(1, Palette.Dark.ShadowStrength);
        Assert.InRange(Palette.Light.ShadowStrength, 0.2, 0.5);
        Assert.Same(Palette.Light, Palette.For(light: true));
        Assert.Same(Palette.Dark, Palette.For(light: false));
    }

    [Theory]
    [MemberData(nameof(DarkColours))]
    public void DarkKeepsTheColoursThePanelDrew(string name, uint actual, uint expected) =>
        Assert.True(actual == expected, $"{name}: {actual:X8}, expected {expected:X8}");

    [Fact]
    public void EveryColourIsPinnedInBothAppearances()
    {
        var colours = typeof(Palette).GetProperties().Where(p => p.PropertyType == typeof(uint)).Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(colours, DarkColours().Select(row => (string)row[0]).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(colours, LightColours().Select(row => (string)row[0]).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void DarkAsksForTheDarkSystemTheme() => Assert.True(Palette.Dark.IsDark);

    [Theory]
    [InlineData(0xE7EBEEu, 0.62, 0x9EE7EBEEu)]
    [InlineData(0xE7EBEEu, 0.5, 0x80E7EBEEu)]
    [InlineData(0x000000u, 0.45, 0x73000000u)]
    [InlineData(0xFFFFFFu, 0.0, 0x00FFFFFFu)]
    [InlineData(0x131619u, 1.0, 0xFF131619u)]
    [InlineData(0x131619u, 1.5, 0xFF131619u)]
    [InlineData(0xFF131619u, 0.5, 0x80131619u)]
    public void WithAlphaRoundsToAByte(uint rgb, double alpha, uint expected) =>
        Assert.Equal(expected, Palette.WithAlpha(rgb, alpha));
}
