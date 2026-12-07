using System;

namespace VibeUsage.App.Panel;

/// <summary>
/// One appearance's colours for the new panel and the settings window, as
/// 0xAARRGGBB (Mac <c>ModernTheme</c> and the constants next to its views).
/// <see cref="Theme"/> hands out the current palette's colours under the
/// names the views use. Only dark exists so far: another appearance is a new
/// instance; switching means setting <see cref="Theme.Palette"/> and
/// rebuilding each window's tree. Pure data (no WinUI), so the tests pin it.
/// </summary>
internal sealed class Palette
{
    /// <summary>Asks XAML for its dark theme, for what the system draws (scroll bars, text boxes, tool tips, flyouts, dialogs, the title bar).</summary>
    public required bool IsDark { get; init; }

    // -- surfaces -------------------------------------------------------------------------------
    public required uint Panel { get; init; }
    /// <summary>The panel window's 1 DIP outline.</summary>
    public required uint PanelEdge { get; init; }
    public required uint CardTop { get; init; }
    public required uint CardBottom { get; init; }
    /// <summary>The line along a card's top edge, fading down its corners.</summary>
    public required uint CardHighlight { get; init; }
    /// <summary>The 1 DIP drop shadow under a card.</summary>
    public required uint CardShadow { get; init; }
    /// <summary>The raised surface of menus, hover blocks and tooltips (RecentUsageBlockBackground).</summary>
    public required uint BlockTop { get; init; }
    public required uint BlockBottom { get; init; }
    public required uint BlockHighlight { get; init; }
    public required uint BlockRim { get; init; }
    /// <summary>The filter menu's lamp (ModernLamp): its well, the shade inside the well, the lit and unlit dot, the dash of a mixed choice.</summary>
    public required uint Well { get; init; }
    public required uint LampShade { get; init; }
    public required uint LampOn { get; init; }
    public required uint LampOff { get; init; }
    public required uint LampDash { get; init; }

    // -- text ------------------------------------------------------------------------------------
    /// <summary>Primary text, and the base every text tint below is a fraction of.</summary>
    public required uint Text { get; init; }
    public required uint Strong { get; init; }
    public required uint Secondary { get; init; }
    public required uint Tertiary { get; init; }
    /// <summary>A faded big number.</summary>
    public required uint MutedFigure { get; init; }
    public required uint Separator { get; init; }
    public required uint Chip { get; init; }
    public required uint Placeholder { get; init; }
    public required uint Rule { get; init; }
    /// <summary>The line inside a popover (ModernTheme.hairline).</summary>
    public required uint Hairline { get; init; }
    /// <summary>The label on the one prominent, text-coloured button.</summary>
    public required uint ProminentLabel { get; init; }

    // -- accents ---------------------------------------------------------------------------------
    public required uint Amber { get; init; }
    public required uint Red { get; init; }
    /// <summary>Ticks, rings, bars and curves, and the base of their tints.</summary>
    public required uint Ink { get; init; }
    /// <summary>An unlit tick or segment.</summary>
    public required uint InkOff { get; init; }
    /// <summary>The dark tick between two shares of the distribution ring.</summary>
    public required uint RingGap { get; init; }
    public required uint RankBlue { get; init; }
    public required uint RankTeal { get; init; }
    public required uint RankMagenta { get; init; }
    public required uint RankGray { get; init; }
    /// <summary>The middle of the curve's hover marker.</summary>
    public required uint MarkerFill { get; init; }
    /// <summary>A quota row's corner badge: the pale yellow of 「needs a look」, its muted grey (paused, kept numbers), the mark on it, and the ring cut out of the icon tile (the card's middle tone).</summary>
    public required uint Attention { get; init; }
    public required uint BadgeMuted { get; init; }
    public required uint BadgeMark { get; init; }
    public required uint BadgeRing { get; init; }
    /// <summary>The box sunk into a card (ModernInsetWell): its fill top to bottom, the shade under its top edge, the dark top rim and the light lip along the bottom.</summary>
    public required uint InsetTop { get; init; }
    public required uint InsetBottom { get; init; }
    public required uint InsetShade { get; init; }
    public required uint InsetEdge { get; init; }
    public required uint InsetLip { get; init; }
    /// <summary>The footer's 「同步出错」 mark (Mac exclamationmark.circle.fill, palette rendering): the circle and the ! on it.</summary>
    public required uint SyncAlert { get; init; }
    public required uint SyncAlertMark { get; init; }

    /// <summary><paramref name="rgb"/> at <paramref name="alpha"/>, rounded to a byte the way the panel always has.</summary>
    public static uint WithAlpha(uint rgb, double alpha) =>
        ((uint)Math.Round(Math.Clamp(alpha, 0, 1) * 255) << 24) | (rgb & 0xFFFFFF);

    private static uint Opaque(uint rgb) => WithAlpha(rgb, 1);

    /// <summary>The Mac new panel's dark appearance.</summary>
    public static readonly Palette Dark = MakeDark();

    private static Palette MakeDark()
    {
        const uint text = 0xE7EBEE, ink = 0xEDE9E1, white = 0xFFFFFF, black = 0x000000;
        return new Palette
        {
            IsDark = true,
            Panel = Opaque(0x131619),
            PanelEdge = Opaque(0x383A3D),
            CardTop = Opaque(0x1E2227),
            CardBottom = Opaque(0x181B1F),
            CardHighlight = WithAlpha(white, 0.07),
            CardShadow = WithAlpha(black, 0.45),
            BlockTop = Opaque(0x2A2E34),
            BlockBottom = Opaque(0x22262B),
            BlockHighlight = WithAlpha(white, 0.08),
            BlockRim = WithAlpha(black, 0.45),
            Well = Opaque(0x0D1013),
            LampShade = WithAlpha(black, 0.8),
            LampOn = Opaque(0xEEF0F2),
            LampOff = Opaque(0x2B3036),
            LampDash = Opaque(0xC9CDD1),
            Text = Opaque(text),
            Strong = WithAlpha(text, 0.86),
            Secondary = WithAlpha(text, 0.62),
            Tertiary = WithAlpha(text, 0.5),
            MutedFigure = WithAlpha(text, 0.3),
            Separator = WithAlpha(text, 0.14),
            Chip = WithAlpha(text, 0.1),
            Placeholder = WithAlpha(text, 0.07),
            Rule = WithAlpha(text, 0.08),
            Hairline = WithAlpha(text, 0.1),
            ProminentLabel = Opaque(0x16191C),
            Amber = Opaque(0xE7B369),
            Red = Opaque(0xE8796C),
            Ink = Opaque(ink),
            InkOff = WithAlpha(ink, 0.13),
            RingGap = WithAlpha(ink, 0.07),
            RankBlue = Opaque(0x608ECA),
            RankTeal = Opaque(0x4EB397),
            RankMagenta = Opaque(0x9C5B88),
            RankGray = WithAlpha(text, 0.26),
            MarkerFill = Opaque(0x1B1E23),
            Attention = Opaque(0xD2BC8A),
            BadgeMuted = Opaque(0x8E9296),
            BadgeMark = Opaque(0x1D2025),
            BadgeRing = Opaque(0x1C1F24),
            InsetTop = WithAlpha(black, 0.26),
            InsetBottom = WithAlpha(black, 0.15),
            InsetShade = WithAlpha(black, 0.6),
            InsetEdge = WithAlpha(black, 0.45),
            InsetLip = WithAlpha(white, 0.07),
            SyncAlert = Opaque(0xD9C28B),
            SyncAlertMark = Opaque(0x413A2C),
        };
    }
}
