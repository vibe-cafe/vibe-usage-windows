using System;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using VibeUsage.Display;
using Windows.Foundation;
using Windows.UI;

namespace VibeUsage.App.Panel;

/// <summary>
/// One meter as the bar draws it (Mac <c>ModernGaugeValue</c>): actual and
/// expected fill in the selected mode, both 0–1. Built from the display
/// library's meter, never computed here.
/// </summary>
internal readonly record struct Gauge(double Fraction, double? Expected)
{
    public static Gauge? Of(QuotaPanelMeter? m, QuotaDisplayMode mode) => m?.Percent(mode) is double percent
        ? new Gauge(percent / 100, m.ExpectedPercent(mode) / 100)
        : null;
}

/// <summary>
/// The drawn parts of the 订阅配额 rows (Mac <c>ModernQuotaGauges.swift</c>):
/// the tick bar. It only draws the numbers it is handed. Geometry is in DIPs
/// inside a canvas, so the 1.5 DIP ticks keep their fractional sizes and
/// places instead of being rounded by layout.
/// </summary>
internal static class Gauges
{
    public const double BarHeight = 10;

    private static Path Fill(Geometry g, Color c) => new() { Data = g, Fill = new SolidColorBrush(c) };

    /// <summary>
    /// Mac <c>ModernQuotaBar</c>: 1.5 × 5 DIP ticks about 4 DIP apart across
    /// <paramref name="width"/>, the first and last on the edges. Ticks up to
    /// the fill brighten from 45 % to 90 % ink along it (light: 84 % to 100 %,
    /// so the charcoal holds on a light card), the rest are the dim ink; a small triangle above the ticks marks where time says the fill
    /// should be. Without a value every tick is dim (a row that says why).
    /// </summary>
    public static Canvas Bar(Gauge? value, double width) => Bar(value, width, out _);

    /// <summary>The bar, and its triangle (<paramref name="pace"/>, null without one) for the clock to move.</summary>
    public static Canvas Bar(Gauge? value, double width, out Path? pace)
    {
        pace = null;
        var c = new Canvas { Width = width, Height = BarHeight, IsHitTestVisible = false };
        int count = Math.Max(2, (int)Math.Round((width - 1.5) / 4, MidpointRounding.AwayFromZero) + 1);
        double step = (width - 1.5) / (count - 1);
        var dim = new GeometryGroup();
        for (int i = 0; i < count; i++)
        {
            double p = (i + 0.5) / count;
            var rect = new RectangleGeometry { Rect = new Rect(i * step, 5, 1.5, 5) };
            if (value is { Fraction: > 0 } v && p <= v.Fraction)
                c.Children.Add(Fill(rect, Theme.InkC(Theme.Palette.IsDark ? 0.45 + 0.45 * (p / v.Fraction) : 0.84 + 0.16 * (p / v.Fraction))));
            else
                dim.Children.Add(rect);
        }
        c.Children.Insert(0, new Path { Data = dim, Fill = new SolidColorBrush(Theme.InkOff) });
        if (value?.Expected is double expected)
        {
            pace = Fill(Pace(expected * width), Theme.TextC(0.7));
            c.Children.Add(pace);
        }
        return c;
    }

    /// <summary>The panel's clock: the same triangle, where time now says the fill should be (0–1 of <paramref name="width"/>).</summary>
    public static void MovePace(Path pace, double expected, double width) => pace.Data = Pace(expected * width);

    /// <summary>The triangle above the ticks, 5 DIP wide and 4 tall, its point at <paramref name="x"/>.</summary>
    private static Geometry Pace(double x)
    {
        var f = new PathFigure { StartPoint = new Point(x - 2.5, 0), IsClosed = true, IsFilled = true };
        f.Segments.Add(new LineSegment { Point = new Point(x + 2.5, 0) });
        f.Segments.Add(new LineSegment { Point = new Point(x, 4) });
        return Geo.Geometry(f);
    }

    // -- the hanging block's shadow -----------------------------------------------------------

    /// <summary>
    /// A soft drop shadow under <paramref name="shape"/> (a rounded rectangle), drawn by the
    /// compositor into <paramref name="host"/>, which sits behind it at the
    /// same place and size.
    /// </summary>
    public static void DropShadow(FrameworkElement host, Rectangle shape, float blur, float dy, float opacity, Palette? palette = null)
    {
        // Light shadows are text-coloured and fainter (Mac: black 18 % / text 16 % where dark has black 45–50 %).
        var p = palette ?? Theme.Palette;
        void Apply()
        {
            try
            {
                var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
                var shadow = compositor.CreateDropShadow();
                shadow.BlurRadius = blur;
                shadow.Offset = new Vector3(0, dy, 0);
                shadow.Color = Theme.FromArgb(p.ShadowColor);
                shadow.Opacity = (float)(opacity * p.ShadowStrength);
                shadow.Mask = shape.GetAlphaMask();
                var sprite = compositor.CreateSpriteVisual();
                sprite.RelativeSizeAdjustment = Vector2.One;
                sprite.Shadow = shadow;
                ElementCompositionPreview.SetElementChildVisual(host, sprite);
            }
            catch (Exception)
            {
                // A shadow is decoration; the block reads fine without it.
            }
        }
        if (shape.IsLoaded) Apply();
        else shape.Loaded += (_, _) => Apply();
    }
}
