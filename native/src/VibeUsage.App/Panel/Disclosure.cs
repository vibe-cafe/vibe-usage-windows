using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace VibeUsage.App.Panel;

/// <summary>
/// The parts of a disclosure inside a card, shared by 「› 其余 N 个」 and
/// 「› 详情」 (Mac <c>ModernDisclosureChevron</c>, <c>ModernDisclosureBox</c>,
/// <c>ModernInsetWell</c>).
/// </summary>
internal static class Disclosure
{
    /// <summary>The disclosure row's height.</summary>
    public const double RowHeight = 20;

    /// <summary>SF "chevron.right" at 10 pt semibold (its ink 5.1 × 8.9) in a 10 DIP column, turned down when open (Mac: rotated 90°).</summary>
    public static Canvas Chevron(bool expanded, Brush brush)
    {
        var c = new Canvas
        {
            Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
            RenderTransform = new RotateTransform { CenterX = 5, CenterY = 5, Angle = expanded ? 90 : 0 },
        };
        c.Children.Add(Geo.Stroke(Geo.Geometry(Geo.Poly(false, 3.5, 1.2, 7.3, 5, 3.5, 8.8)), brush, 1.3));
        return c;
    }

    /// <summary>Turns a chevron part of the way between closed (0) and open (1), with the box's motion.</summary>
    public static void Turn(Canvas? chevron, double open)
    {
        if (chevron?.RenderTransform is RotateTransform turn) turn.Angle = 90 * Math.Clamp(open, 0, 1);
    }

    /// <summary>
    /// A box sunk into the card, the card's surface turned inside out: darker
    /// than the card and a little darker at the top, a shade under the top
    /// edge as if that edge hid the light, a dark rim fading down from the
    /// top and a faint light lip along the bottom.
    /// </summary>
    public static Grid InsetWell(double radius = 8)
    {
        var well = new Grid { IsHitTestVisible = false };
        var corner = new CornerRadius(radius);
        well.Children.Add(new Border { CornerRadius = corner, Background = Theme.VerticalGradient(Theme.InsetTop, Theme.InsetBottom) });
        // The inner shadow (SwiftUI .inner, radius 2.5, 1.5 down): darkest at the top edge, gone a few DIPs in.
        well.Children.Add(new Border
        {
            CornerRadius = corner,
            Background = Theme.AbsoluteVerticalGradient(Theme.Lerp(Theme.InsetShade, Theme.Clear(Theme.InsetShade), 0.45), Theme.Clear(Theme.InsetShade), 0, 5),
        });
        well.Children.Add(new Border
        {
            CornerRadius = corner, BorderThickness = new Thickness(1),
            BorderBrush = Theme.AbsoluteVerticalGradient(Theme.InsetEdge, Theme.Clear(Theme.InsetEdge), 0, radius * 2),
        });
        var lip = new Border { CornerRadius = corner, BorderThickness = new Thickness(1) };
        well.Children.Add(lip);
        // The lip fades up from the bottom over one radius, so its gradient follows the box's height.
        well.SizeChanged += (_, e) =>
            lip.BorderBrush = Theme.AbsoluteVerticalGradient(Theme.Clear(Theme.InsetLip), Theme.InsetLip,
                Math.Max(0, e.NewSize.Height - radius), e.NewSize.Height);
        return well;
    }
}
