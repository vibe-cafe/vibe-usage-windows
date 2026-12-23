using System;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace VibeUsage.App.Panel;

public enum Face { Text, Mono }

public enum Wt { Light, Regular, Medium, SemiBold }

/// <summary>
/// The macOS new panel's theme (vibe-usage-app <c>ModernTheme.swift</c> and
/// the constants next to each view), values copied as they are: points become
/// DIPs. Colours come from the current <see cref="Palette"/>, dark or light
/// (Settings → 外观). Text never scales with the system text size here (fixed layout,
/// #85 「已按设计意图定下」 7).
/// </summary>
internal static partial class Theme
{
    // -- metrics (ModernTheme) ------------------------------------------------------------
    public const double PanelWidth = Display.PanelLayout.PanelWidth;
    public const double CardInset = Display.PanelLayout.CardInset;
    public const double CardPadding = Display.PanelLayout.CardPadding;
    public const double TextInset = 28;
    public const double CardSpacing = 8;
    public const double CardCornerRadius = 10;
    public const double LeadingColumnWidth = 160;
    public const double CardBodyHeight = 148;
    /// <summary>Width of a card body's right column: 520 − 2×12 − 2×16 − 160.</summary>
    public const double RightColumnWidth = PanelWidth - 2 * CardInset - 2 * CardPadding - LeadingColumnWidth;

    // -- colours ------------------------------------------------------------------------------

    /// <summary>
    /// The palette every colour below reads: the appearance chosen in
    /// Settings → 外观 (<see cref="State.AppearancePreference"/>). Changing it
    /// does not repaint what is on screen: each window then applies it to its
    /// own chrome (<see cref="ElementTheme"/> on its root, backgrounds, title
    /// bar) and rebuilds its tree.
    /// </summary>
    public static Palette Palette { get; set; } = Palette.Dark;

    /// <summary>The XAML theme every window root and dialog asks for, so what the system draws matches the palette.</summary>
    public static ElementTheme ElementTheme => ElementThemeOf(Palette);

    public static ElementTheme ElementThemeOf(Palette palette) => palette.IsDark ? ElementTheme.Dark : ElementTheme.Light;

    /// <summary>A palette entry (0xAARRGGBB) as a colour.</summary>
    public static Color FromArgb(uint argb) => Argb(argb);

    private static Color Argb(uint argb) => ColorHelper.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    public static Color Hex(uint rgb, double alpha = 1) => Argb(Palette.WithAlpha(rgb, alpha));

    /// <summary>The same colour fully transparent: the far end of a fade, so the gradient keeps its hue.</summary>
    public static Color Clear(Color c) => ColorHelper.FromArgb(0, c.R, c.G, c.B);

    public static Color TextC(double alpha = 1) => Argb(Palette.WithAlpha(Palette.Text, alpha));

    /// <summary>Warm white of ticks, rings, bars and curves: rgb(237,233,225).</summary>
    public static Color InkC(double alpha = 1) => Argb(Palette.WithAlpha(Palette.Ink, alpha));

    public static SolidColorBrush Solid(Color c) => new(c);

    private static readonly System.Collections.Generic.Dictionary<uint, SolidColorBrush> shared = new();

    /// <summary>One brush per palette colour, handed to every element that asks (XAML brushes live on the UI thread).</summary>
    private static SolidColorBrush Shared(uint argb)
    {
        if (!shared.TryGetValue(argb, out var brush)) shared[argb] = brush = new SolidColorBrush(Argb(argb));
        return brush;
    }

    public static Color Panel => Argb(Palette.Panel);
    public static Color PanelEdge => Argb(Palette.PanelEdge);
    public static Color CardTop => Argb(Palette.CardTop);
    public static Color CardBottom => Argb(Palette.CardBottom);
    public static Color CardHighlight => Argb(Palette.CardHighlight);
    public static Color CardShadow => Argb(Palette.CardShadow);
    public static Color Well => Argb(Palette.Well);
    public static Color LampShade => Argb(Palette.LampShade);
    public static Color LampGlow => Argb(Palette.LampGlow);
    public static Color LampOn => Argb(Palette.LampOn);
    public static Color LampOff => Argb(Palette.LampOff);
    public static Color LampDash => Argb(Palette.LampDash);
    public static Color Amber => Argb(Palette.Amber);
    public static Color Red => Argb(Palette.Red);
    public static Color InkOff => Argb(Palette.InkOff);
    public static Color RingGap => Argb(Palette.RingGap);
    public static Color CurveFillTop => Argb(Palette.CurveFillTop);
    public static Color CurveFillBottom => Argb(Palette.CurveFillBottom);
    public static Color RankBlue => Argb(Palette.RankBlue);
    public static Color RankTeal => Argb(Palette.RankTeal);
    public static Color RankMagenta => Argb(Palette.RankMagenta);
    public static Color RankGray => Argb(Palette.RankGray);
    public static Color BlockTop => Argb(Palette.BlockTop);
    public static Color BlockBottom => Argb(Palette.BlockBottom);
    public static Color BlockHighlight => Argb(Palette.BlockHighlight);
    public static Color BlockRim => Argb(Palette.BlockRim);
    public static Color MarkerFill => Argb(Palette.MarkerFill);
    public static Color InsetTop => Argb(Palette.InsetTop);
    public static Color InsetBottom => Argb(Palette.InsetBottom);
    public static Color InsetShade => Argb(Palette.InsetShade);
    public static Color InsetEdge => Argb(Palette.InsetEdge);
    public static Color InsetLip => Argb(Palette.InsetLip);
    public static Color CaptionHover => Argb(Palette.CaptionHover);
    public static Color CaptionPressed => Argb(Palette.CaptionPressed);
    public static SolidColorBrush SyncAlert => Shared(Palette.SyncAlert);
    public static SolidColorBrush SyncAlertMark => Shared(Palette.SyncAlertMark);

    public static SolidColorBrush Text => Shared(Palette.Text);
    public static SolidColorBrush Strong => Shared(Palette.Strong);
    public static SolidColorBrush Secondary => Shared(Palette.Secondary);
    public static SolidColorBrush Tertiary => Shared(Palette.Tertiary);
    public static SolidColorBrush MutedFigure => Shared(Palette.MutedFigure);
    public static SolidColorBrush Separator => Shared(Palette.Separator);
    public static SolidColorBrush Chip => Shared(Palette.Chip);
    public static SolidColorBrush Placeholder => Shared(Palette.Placeholder);
    public static SolidColorBrush Rule => Shared(Palette.Rule);
    public static SolidColorBrush Hairline => Shared(Palette.Hairline);
    public static SolidColorBrush Attention => Shared(Palette.Attention);
    public static SolidColorBrush BadgeMuted => Shared(Palette.BadgeMuted);
    public static SolidColorBrush BadgeMark => Shared(Palette.BadgeMark);
    public static SolidColorBrush BadgeRing => Shared(Palette.BadgeRing);
    public static SolidColorBrush ProminentLabel => Shared(Palette.ProminentLabel);
    public static SolidColorBrush AmberBrush => Shared(Palette.Amber);
    public static SolidColorBrush RedBrush => Shared(Palette.Red);
    public static SolidColorBrush FieldInset => Shared(Palette.FieldInset);
    public static SolidColorBrush SettingsLine => Shared(Palette.SettingsLine);
    public static SolidColorBrush Selection => Shared(Palette.Selection);
    public static SolidColorBrush HoverWash => Shared(Palette.HoverWash);
    public static readonly SolidColorBrush Transparent = Solid(Colors.Transparent);

    // -- type -----------------------------------------------------------------------------------
    // The bundled faces (SIL OFL, Assets/Fonts). Neither has Chinese: the
    // second family in each list is the same file under its legacy name (in
    // case the text stack matches name ID 1 rather than the typographic
    // family), then Microsoft YaHei UI for Chinese, as PingFang is on macOS.
    private static FontFamily Family(string file, string family, string legacy) =>
        new($"ms-appx:///Assets/Fonts/{file}#{family}, ms-appx:///Assets/Fonts/{file}#{legacy}, Microsoft YaHei UI");

    private static readonly FontFamily TextRegular = new("ms-appx:///Assets/Fonts/SchibstedGrotesk-Regular.ttf#Schibsted Grotesk, Microsoft YaHei UI");
    private static readonly FontFamily TextMedium = Family("SchibstedGrotesk-Medium.ttf", "Schibsted Grotesk", "Schibsted Grotesk Medium");
    private static readonly FontFamily TextSemiBold = Family("SchibstedGrotesk-SemiBold.ttf", "Schibsted Grotesk", "Schibsted Grotesk SemiBold");
    private static readonly FontFamily MonoLight = Family("JetBrainsMono-Light.ttf", "JetBrains Mono", "JetBrains Mono Light");
    private static readonly FontFamily MonoRegular = new("ms-appx:///Assets/Fonts/JetBrainsMono-Regular.ttf#JetBrains Mono, Microsoft YaHei UI");
    private static readonly FontFamily MonoMedium = Family("JetBrainsMono-Medium.ttf", "JetBrains Mono", "JetBrains Mono Medium");

    /// <summary>The big numbers' weight (Mac <c>ModernTheme.figureFace</c>): light in dark, regular in light, so the strokes hold on a light card.</summary>
    public static Wt Figure => Palette.IsDark ? Wt.Light : Wt.Regular;

    /// <summary>ModernTheme.text / .mono: semibold and bold map to SemiBold, thin weights to Light (mono only).</summary>
    public static (FontFamily Family, Windows.UI.Text.FontWeight Weight) Font(Face face, Wt weight) => face switch
    {
        Face.Mono => weight switch
        {
            Wt.Light => (MonoLight, FontWeights.Light),
            Wt.Medium or Wt.SemiBold => (MonoMedium, FontWeights.Medium),
            _ => (MonoRegular, FontWeights.Normal),
        },
        _ => weight switch
        {
            Wt.SemiBold => (TextSemiBold, FontWeights.SemiBold),
            Wt.Medium => (TextMedium, FontWeights.Medium),
            _ => (TextRegular, FontWeights.Normal),
        },
    };

    /// <summary>A run; tracking is SwiftUI's .tracking in points.</summary>
    public static Run R(string text, double size, Face face = Face.Text, Wt weight = Wt.Regular,
        Brush? brush = null, double tracking = 0)
    {
        var (family, w) = Font(face, weight);
        var run = new Run { Text = text, FontFamily = family, FontWeight = w, FontSize = size };
        if (brush != null) run.Foreground = brush;
        if (tracking != 0) run.CharacterSpacing = (int)Math.Round(tracking / size * 1000);
        return run;
    }

    /// <summary>
    /// The runs of a text: one, except a semibold text with Chinese, whose
    /// Chinese stretches are asked for bold so YaHei UI draws its real bold face
    /// (Mac: PingFang Semibold), the rest staying semibold (<see cref="CjkText"/>, #167).
    /// </summary>
    public static Inline[] Runs(string text, double size, Face face = Face.Text, Wt weight = Wt.Regular,
        Brush? brush = null, double tracking = 0)
    {
        if (face != Face.Text || weight != Wt.SemiBold || !CjkText.Has(text)) return [R(text, size, face, weight, brush, tracking)];
        var parts = CjkText.Split(text);
        var runs = new Inline[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            var run = R(parts[i].Text, size, face, weight, brush, tracking);
            if (parts[i].Cjk) run.FontWeight = FontWeights.Bold;
            runs[i] = run;
        }
        return runs;
    }

    /// <summary>A gap of exactly <paramref name="width"/> DIPs between runs (a mono space at the right size).</summary>
    public static Run Gap(double width)
    {
        var (family, w) = Font(Face.Mono, Wt.Regular);
        return new Run { Text = " ", FontFamily = family, FontWeight = w, FontSize = Math.Max(0.5, width / 0.6) };
    }

    public static TextBlock Block(params Inline[] runs)
    {
        var tb = new TextBlock
        {
            TextWrapping = TextWrapping.NoWrap,
            IsTextScaleFactorEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Text,
        };
        foreach (var r in runs) tb.Inlines.Add(r);
        return tb;
    }

    public static TextBlock T(string text, double size, Face face = Face.Text, Wt weight = Wt.Regular,
        Brush? brush = null, double tracking = 0)
    {
        var tb = Block(Runs(text, size, face, weight, null, tracking));
        if (brush != null) tb.Foreground = brush;
        return tb;
    }

    // -- baselines --------------------------------------------------------------------------------
    // SwiftUI centres a text's line box in its frame; CoreText takes the line
    // box from the hhea metrics (Schibsted Grotesk 2000/528 of 2048, JetBrains
    // Mono 1020/300 of 1000). Text here is placed by its baseline at the point
    // the Mac computes, which keeps rows level whatever metrics the Windows
    // text stack uses for the line box.

    public static double Ascent(double size, Face face) => size * (face == Face.Mono ? 1.02 : 2000.0 / 2048);

    public static double Descent(double size, Face face) => size * (face == Face.Mono ? 0.30 : 528.0 / 2048);

    /// <summary>Where the shared baseline of these runs sits in a frame <paramref name="height"/> tall.</summary>
    public static double BaselineIn(double height, params (double Size, Face Face)[] runs)
    {
        double asc = 0, desc = 0;
        foreach (var (size, face) in runs)
        {
            asc = Math.Max(asc, Ascent(size, face));
            desc = Math.Max(desc, Descent(size, face));
        }
        return (height - (asc + desc)) / 2 + asc;
    }

    /// <summary>
    /// A box from y = 0 to the baseline with the text's baseline on its bottom
    /// edge (TextLineBounds.TrimToBaseline). Put it at the top of the area the
    /// baseline is measured in. The negative top margin keeps tall glyphs from
    /// being clipped when they rise above the box.
    /// </summary>
    public static Grid AtBaseline(TextBlock tb, double baselineY, HorizontalAlignment align = HorizontalAlignment.Left)
    {
        tb.TextLineBounds = TextLineBounds.TrimToBaseline;
        tb.VerticalAlignment = VerticalAlignment.Bottom;
        tb.HorizontalAlignment = align;
        tb.Margin = new Thickness(0, -80, 0, 0);
        var g = new Grid { Height = Math.Max(0, baselineY), VerticalAlignment = VerticalAlignment.Top };
        g.Children.Add(tb);
        return g;
    }

    /// <summary>Words set closer than the font's space (RecentUsageWords): 「3h 12m」, 「昨天 16:00」.</summary>
    public static TextBlock Words(string text, double size, double spacing, Face face = Face.Mono, Wt weight = Wt.Regular, Brush? brush = null)
    {
        var tb = Block();
        if (brush != null) tb.Foreground = brush;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            if (i > 0) tb.Inlines.Add(Gap(spacing));
            tb.Inlines.Add(R(words[i], size, face, weight));
        }
        return tb;
    }

    /// <summary>SwiftUI's .frame(height:): the text centred in a fixed-height box.</summary>
    public static Grid Line(UIElement content, double height, HorizontalAlignment align = HorizontalAlignment.Left)
    {
        var g = new Grid { Height = height };
        if (content is FrameworkElement fe)
        {
            fe.VerticalAlignment = VerticalAlignment.Center;
            fe.HorizontalAlignment = align;
        }
        g.Children.Add(content);
        return g;
    }

    /// <summary>
    /// Digits and their marks in the number face, the rest in the text face
    /// (ModernMixedNumberText): 「3 天 17 小时」, 「15:18」.
    /// </summary>
    public static TextBlock Mixed(string text, double size, Brush? brush = null)
    {
        var tb = Block();
        if (brush != null) tb.Foreground = brush;
        var current = new System.Text.StringBuilder();
        bool? number = null;
        void Flush()
        {
            if (current.Length == 0) return;
            tb.Inlines.Add(R(current.ToString(), size, number == true ? Face.Mono : Face.Text));
            current.Clear();
        }
        foreach (char c in text)
        {
            bool isNumber = char.IsDigit(c) || "%.<:/×".IndexOf(c) >= 0;
            if (number != null && number != isNumber) Flush();
            number = isNumber;
            current.Append(c);
        }
        Flush();
        return tb;
    }

    // -- surfaces -------------------------------------------------------------------------------

    /// <summary>
    /// The card surface: a top-to-bottom gradient, a 7% white line along the
    /// top edge that fades down the corners, and a tight drop shadow (drawn as
    /// a 1 DIP darker copy under the card). Light has no top line and a soft
    /// text-coloured shadow (the palette's colours).
    /// </summary>
    public static Grid Card(UIElement content, Thickness? padding = null)
    {
        var host = new Grid();
        host.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(CardCornerRadius),
            Background = Solid(CardShadow),
            Margin = new Thickness(0, 1, 0, -1),
        });
        host.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(CardCornerRadius),
            // Light (ModernCardBackground): the gradient runs over the top 260 DIP whatever the card's height.
            Background = Palette.IsDark ? VerticalGradient(CardTop, CardBottom) : AbsoluteVerticalGradient(CardTop, CardBottom, 0, 260),
            Padding = padding ?? new Thickness(CardPadding),
            Child = content,
        });
        // The line lies over the surface and takes no room: as the surface's own border it was rounded
        // apart from the padding (150 %: 2 + 22.5 pixels a side), and 464 DIP of text no longer fitted (#145).
        host.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(CardCornerRadius), BorderThickness = new Thickness(1), IsHitTestVisible = false,
            BorderBrush = AbsoluteVerticalGradient(CardHighlight, Clear(CardHighlight), 0, CardCornerRadius),
        });
        return host;
    }

    public static LinearGradientBrush VerticalGradient(Color top, Color bottom)
    {
        var b = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
        b.GradientStops.Add(new GradientStop { Color = top, Offset = 0 });
        b.GradientStops.Add(new GradientStop { Color = bottom, Offset = 1 });
        return b;
    }

    public static LinearGradientBrush AbsoluteVerticalGradient(Color from, Color to, double y0, double y1)
    {
        var b = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Windows.Foundation.Point(0, y0),
            EndPoint = new Windows.Foundation.Point(0, y1),
        };
        b.GradientStops.Add(new GradientStop { Color = from, Offset = 0 });
        b.GradientStops.Add(new GradientStop { Color = to, Offset = 1 });
        return b;
    }

    public static LinearGradientBrush AbsoluteHorizontalGradient(Color from, Color to, double x0, double x1)
    {
        var b = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Windows.Foundation.Point(x0, 0),
            EndPoint = new Windows.Foundation.Point(Math.Max(x1, x0 + 1), 0),
        };
        b.GradientStops.Add(new GradientStop { Color = from, Offset = 0 });
        b.GradientStops.Add(new GradientStop { Color = to, Offset = 1 });
        return b;
    }

    /// <summary>The dark raised surface of hover blocks and tooltips (RecentUsageBlockBackground).</summary>
    public static Border RaisedBlock(UIElement child, double cornerRadius, Thickness padding) => new()
    {
        CornerRadius = new CornerRadius(cornerRadius),
        Background = VerticalGradient(BlockTop, BlockBottom),
        BorderThickness = new Thickness(1),
        BorderBrush = Solid(BlockRim),
        Padding = padding,
        Child = child,
    };

    public static Color Lerp(Color a, Color b, double t) => ColorHelper.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * t), (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));
}
