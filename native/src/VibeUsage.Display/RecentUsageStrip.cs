using System.Drawing;

namespace VibeUsage.Display;

/// <summary>
/// 近期消耗's four figures over the full-width curve (Mac <c>RecentUsageStrip.swift</c>,
/// 12-04 design, #257, #270): the numbers' shared size, their width estimate and
/// where each figure's hover block goes. Logical panel units; the card draws.
/// </summary>
public static class RecentUsageStrip
{
    /// <summary>The card's text width: the panel's 520 less 2 × 28.</summary>
    public const double Width = 464;
    public const double Gap = 16;
    /// <summary>Each cell starts at a quarter of the row (116, the quota names' column), so 「Token」 lines up with 「5h」.</summary>
    public const double ColumnStep = Width / 4;
    /// <summary>The first three cells; 活跃 takes the whole last quarter.</summary>
    public const double ColumnWidth = ColumnStep - Gap;

    public const double Top = -2.5;
    public const double NameHeight = 14;
    public const double ValueHeight = 32;
    public const double Bottom = 8;
    public const double Height = NameHeight + ValueHeight + Bottom;
    /// <summary>Between the strip's rule and the curve.</summary>
    public const double CurveGap = 10;
    public const double CurveHeight = 128;
    public const double AxisSpacing = 2;
    public const double AxisHeight = 18;
    /// <summary>The card body under its title row.</summary>
    public const double BodyHeight = Top + Height + CurveGap + CurveHeight + AxisSpacing + AxisHeight;

    public const double FullSize = 30;
    public const double SmallestSize = 20;
    /// <summary>Letter spacing of the digits (em).</summary>
    public const double FigureTracking = -0.06;
    /// <summary>Taken off each side of the decimal point (em).</summary>
    public const double PointTightening = 0.1;
    /// <summary>Between the currency sign and the digits.</summary>
    public const double SymbolGap = 2.5;

    public static double ColumnX(Hero metric) => (int)metric * ColumnStep;

    /// <summary>
    /// Whether a figure steps back to 30 %: 费用, Token and 缓存 when the period has no usage
    /// (a model filter included) or none could be read; 活跃 when the server recorded no active
    /// time. Each figure answers for itself, whatever the curve draws (the Mac ties all three to
    /// the curve's 「暂无数据」, so they dim or light up as the curve changes).
    /// </summary>
    public static bool Muted(Hero metric, bool usageEmpty, bool activeEmpty) =>
        metric == Hero.ActiveTime ? activeEmpty : usageEmpty;

    /// <summary>No usage in the period (a model filter included), or the read brought none.</summary>
    public static bool UsageEmpty(UsageDisplaySnapshot? snapshot) => snapshot == null || snapshot.Series.Count == 0;

    /// <summary>Active time was read and none was recorded; still loading or unread is not empty.</summary>
    public static bool ActiveEmpty(ActivityReport? report) => report != null && (report.Summary?.ActiveSeconds ?? 0) == 0;

    public static double CellWidth(Hero metric) => metric == Hero.ActiveTime ? ColumnStep : ColumnWidth;

    /// <summary>The currency sign and units: six tenths of the digits, never under 11.</summary>
    public static double UnitSize(double size) => Math.Max(11, Math.Round(size * 0.6, MidpointRounding.AwayFromZero));

    /// <summary>
    /// How wide the figure is at <paramref name="size"/> (monospaced, 0.6 em a
    /// glyph; Chinese units 1 em). Tracking leaves a run's last glyph alone, so
    /// each run gets 0.06 em back; the estimate never falls short of the drawn figure.
    /// </summary>
    public static double NumberWidth(IReadOnlyList<NumberPart> parts, double size)
    {
        double k = size / 44, unit = UnitSize(size), tracking = -FigureTracking;
        double Run(int count) => count * (0.6 - tracking) * size + tracking * size;
        double width = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            switch (part.Role)
            {
                case NumberRole.Symbol:
                    width += part.Text.Length * 0.6 * unit + SymbolGap;
                    break;
                case NumberRole.Integer:
                    width += Run(part.Text.Length);
                    break;
                case NumberRole.Fraction:
                    width += (0.6 - 2 * PointTightening) * size + Run(part.Text.Length);
                    break;
                default:
                    width += part.Text.Sum(c => (char.IsAscii(c) ? 0.6 : 1) * unit) + 2 * k;
                    if (i + 1 < parts.Count && parts[i + 1].Role == NumberRole.Integer) width += 7 * k;
                    break;
            }
        }
        return width;
    }

    // Left side bearings (em) of the faces the dark panel draws a figure's first
    // glyph in: digits in JetBrains Mono Light, signs in JetBrains Mono Regular.
    private static readonly Dictionary<char, double> DigitBearing = new()
    {
        ['0'] = 0.084, ['1'] = 0.093, ['2'] = 0.078, ['3'] = 0.074, ['4'] = 0.074,
        ['5'] = 0.079, ['6'] = 0.068, ['7'] = 0.084, ['8'] = 0.070, ['9'] = 0.068,
    };
    private static readonly Dictionary<char, double> SignBearing = new() { ['$'] = 0.072, ['<'] = 0.085, ['¥'] = 0.035 };

    /// <summary>How far the figure is pulled left so its first glyph's ink, not its side bearing, starts the column (Mac <c>leadingInk</c>).</summary>
    public static double LeadingInk(IReadOnlyList<NumberPart> parts, double size)
    {
        if (parts.Count == 0 || parts[0].Text.Length == 0) return 0;
        char first = parts[0].Text[0];
        return parts[0].Role is NumberRole.Integer or NumberRole.Fraction
            ? DigitBearing.GetValueOrDefault(first) * size
            : SignBearing.GetValueOrDefault(first) * UnitSize(size);
    }

    /// <summary>
    /// One size for the four numbers: 30 while the longest fits its column,
    /// otherwise all four a size down together, never under 20. The symbol's
    /// gap and the rounded unit size do not scale, so a proportional size that
    /// still overflows steps down by 1 more.
    /// </summary>
    public static double Size(IEnumerable<string?> values)
    {
        var parts = values.OfType<string>().Select(v => RecentUsageNumber.Parts(v)).ToArray();
        double Widest(double size) => parts.Select(p => NumberWidth(p, size)).DefaultIfEmpty().Max();
        if (Widest(FullSize) <= ColumnWidth) return FullSize;
        double size = Math.Max(SmallestSize, Math.Floor(FullSize * ColumnWidth / Widest(FullSize)));
        while (size > SmallestSize && Widest(size) > ColumnWidth) size--;
        return size;
    }

    /// <summary>
    /// Where a figure's hover block goes, in the curve's coordinates (its top
    /// left at the plot's top left): 4 under the strip, from the figure's
    /// column (活跃 44 further left), its right edge on the text edge when it
    /// would reach within 12 of it. Against the peak's label grown by 4 it
    /// either covers the label whole or steps under it.
    /// </summary>
    public static RectangleF FigureHover(Hero metric, SizeF size, RectangleF peakLabel)
    {
        float right = (float)Width;
        float preferred = (float)Math.Max(0, ColumnX(metric) - (metric == Hero.ActiveTime ? 44 : 2));
        float x = preferred + size.Width >= right - 12 ? right - size.Width : preferred;
        var frame = new RectangleF(x, (float)(4 - CurveGap), size.Width, size.Height);
        var padded = PanelLayout.PaddedPeakLabel(peakLabel);
        if (padded.IsEmpty || !frame.IntersectsWith(padded)) return frame;
        float leftEdge = Math.Max(0, padded.Left), rightEdge = Math.Min(right, padded.Right);
        if (size.Width >= rightEdge - leftEdge && frame.Top <= padded.Top && frame.Bottom >= padded.Bottom)
            frame.X = Math.Min(leftEdge, Math.Max(x, rightEdge - size.Width));
        else
            frame.Y = padded.Bottom;
        return frame;
    }
}
