using System.Drawing;

namespace VibeUsage.Display;

// Logical panel units. Callers supply measured bounds in a common coordinate space.
public static class PanelLayout
{
    /// <summary>
    /// The new panel's cards (Mac <c>ModernTheme</c>): <see cref="CardInset"/> in from its sides,
    /// <see cref="CardPadding"/> around their text. A card's outline takes none of the padding: WinUI
    /// rounds an outline to whole pixels by itself (1 + 15 DIP came to 24.5 pixels at 150 %, not 24, #145).
    /// </summary>
    public const double PanelWidth = 520, CardInset = 12, CardPadding = 16;

    public static double QuotaLabelWidth(IEnumerable<string> labels) =>
        Math.Max(28, Math.Ceiling(7 + labels.Select(s => s.EnumerateRunes().Sum(r => r.IsAscii ? 6.6 : 11)).DefaultIfEmpty().Max()));

    public const float PeakY = 18.5f;
    public const float EndDotRadius = 3;
    public const float HoverRadius = 4;
    public static RectangleF MarkerBounds(PointF sample, float radius) =>
        new(sample.X - radius, sample.Y - radius, 2 * radius, 2 * radius);

    public static float CurveY(double value, double peak, float height)
    {
        float zero = height - 1.5f;
        return peak > 0 ? zero - (float)(value / peak) * (zero - PeakY) : zero;
    }

    // -- the full-width curve (Mac RecentUsagePlotLayout) ----------------------------------------

    /// <summary>The peak's label: 11 DIP figures on a 12 DIP line, 2 DIP from the top.</summary>
    public const float LabelTop = 2, LabelHeight = 12;

    /// <summary>
    /// The peak's label centred over the peak, snapped to the plot's edges
    /// within 16 DIP of them (Mac #270: no dashed line, the label follows the peak).
    /// </summary>
    public static RectangleF PeakLabel(double peakX, float plotWidth, float labelWidth)
    {
        float last = Math.Max(0, plotWidth - labelWidth);
        float centered = (float)(peakX * plotWidth) - labelWidth / 2;
        float x = centered < 16 ? 0 : centered > last - 16 ? last : centered;
        return new(x, LabelTop, labelWidth, LabelHeight);
    }

    /// <summary>Keeps a hover block's rim and shadow off the peak's text.</summary>
    public static RectangleF PaddedPeakLabel(RectangleF label) =>
        label.IsEmpty ? label : RectangleF.FromLTRB(label.Left - 4, label.Top - 4, label.Right + 4, label.Bottom + 4);

    /// <summary>
    /// The one-line hover (费用, 缓存; 134b, 134c): centred 10 DIP above its point,
    /// inside the plot (12 DIP may hang off the left); 10 DIP below instead when
    /// above would leave the top by more than 6 DIP or cover the peak's label
    /// (<see cref="RectangleF.Empty"/> when none is drawn).
    /// </summary>
    public static PointF LineTooltip(PointF point, SizeF size, float plotWidth, RectangleF peakLabel)
    {
        float x = Math.Min(Math.Max(point.X - size.Width / 2, -12), plotWidth - size.Width);
        float above = point.Y - 10 - size.Height;
        var rect = new RectangleF(new PointF(x, above), size);
        return new(x, above < -6 || !peakLabel.IsEmpty && rect.IntersectsWith(peakLabel) ? point.Y + 10 : above);
    }

    /// <summary>The table hover (Token, 活跃; 134l): beside its point at the top, stepping under the peak's label when it would cover it.</summary>
    public static PointF TableTooltip(float pointX, SizeF size, float plotWidth, RectangleF peakLabel)
    {
        float x = pointX > plotWidth / 2 ? pointX - 14 - size.Width : pointX + 14;
        var frame = new RectangleF(x, -4, size.Width, size.Height);
        var padded = PaddedPeakLabel(peakLabel);
        return new(x, !padded.IsEmpty && frame.IntersectsWith(padded) ? padded.Bottom : frame.Top);
    }

    public static RectangleF RemainderList(RectangleF row, int rows, RectangleF visible)
    {
        float wanted = rows > 10 ? 5 + 22 * 9.5f : 10 + 22 * rows;
        float below = visible.Bottom - row.Bottom - 2;
        float above = row.Top - visible.Top - 2;
        bool opensBelow = wanted <= below || wanted > above && below >= above;
        float room = Math.Max(below, above);
        float height = Math.Min(wanted, Math.Max(room, 38));
        return new(row.X - 9, opensBelow ? row.Bottom + 2 : row.Top - 2 - height, row.Width + 18, height);
    }
}
