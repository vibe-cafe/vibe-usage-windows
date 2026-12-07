using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using VibeUsage.App.Panel;
using VibeUsage.App.Shell;
using VibeUsage.App.State;
using VibeUsage.Backend;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace VibeUsage.App.Settings;

/// <summary>
/// 外观 (Mac <c>SettingsAppearancePage</c>, modern, without skins): the
/// 浅色 / 深色 / 跟随系统 choice, then one 面板 card with 样式, 订阅额度显示
/// and 显示订阅配额. Both panel styles read the 面板 card. Each choice's
/// picture shows the panel of the chosen style in that appearance.
/// </summary>
internal sealed partial class SettingsWindow
{
    private void AppearancePage()
    {
        page.Children.Add(PageHeader("外观"));
        // Mac: the card's own 6 DIP plus 8 above the pictures and 6 below the titles.
        page.Children.Add(Card(AppearanceChoices(), top: 14, bottom: 12));
        page.Children.Add(SectionTitle("面板"));
        var s = model.Settings;
        var rows = Rows();
        var styles = new[] { (InterfaceStyle.Modern, "新版"), (InterfaceStyle.Classic, "经典") };
        rows.Children.Add(Row(true, Label("样式"), new UIElement[] {
            Segmented("样式", styles, model.App.Style.Style, next => model.App.ChangeStyle(p => p.Select(next)))
        }));
        var modes = new[] { (QuotaDisplayMode.Used, "已用"), (QuotaDisplayMode.Remaining, "剩余") };
        rows.Children.Add(Row(false, Label("订阅额度显示"), new UIElement[] {
            Segmented("订阅额度显示", modes, s?.QuotaDisplayMode ?? QuotaDisplayMode.Used, model.SetQuotaDisplayMode, s != null)
        }));
        rows.Children.Add(Row(false, Label("显示订阅配额"),
            [Switch(s?.ShowQuotaSection ?? true, "显示订阅配额", "show-quota-section", model.SetShowQuotaSection, s != null)]));
        page.Children.Add(Card(rows));
    }

    /// <summary>
    /// Three pictures 12 DIP apart (Mac <c>AppearanceChoices</c>): each 78 tall
    /// with 7 DIP corners and a 12 % outline, 3 DIP inside a 2 DIP text-coloured
    /// ring when chosen, its name 5 DIP under it, bold when chosen. A radio
    /// group for Narrator.
    /// </summary>
    private Grid AppearanceChoices()
    {
        var row = new Grid { ColumnSpacing = 12 };
        var options = new[] { (AppearanceMode.Light, "浅色"), (AppearanceMode.Dark, "深色"), (AppearanceMode.System, "跟随系统") };
        for (int i = 0; i < options.Length; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var (mode, title) = options[i];
            bool on = mode == model.App.Appearance.Mode;
            var framed = new Grid { Padding = new Thickness(3) };
            framed.Children.Add(AppearancePicture(mode, model.App.Classic));
            framed.Children.Add(new Border { Height = 78, CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1), BorderBrush = Theme.Solid(Theme.TextC(0.12)) });
            if (on) framed.Children.Add(new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(2), BorderBrush = Theme.Text, Margin = new Thickness(-3) });
            var label = Theme.T(title, 11, Face.Text, on ? Wt.SemiBold : Wt.Regular, Theme.Text);
            // Mac: PingFang semibold. The Chinese falls back to Microsoft YaHei UI, whose bold face only
            // shows reliably asked for as bold (at semibold it barely thickens, light on dark least).
            if (on) foreach (var run in label.Inlines) run.FontWeight = FontWeights.Bold;
            var name = TextLine(label, (11, Face.Text));
            name.HorizontalAlignment = HorizontalAlignment.Center;
            var tile = new StackPanel { Spacing = 5 };
            tile.Children.Add(framed);
            tile.Children.Add(name);
            var b = new RadioButton
            {
                Style = (Style)Application.Current.Resources["BareRadioButtonStyle"],
                Content = tile,
                GroupName = "appearance",
                IsChecked = on,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetName(b, title);
            string key = "appearance-" + AppearancePreference.Key(mode);
            b.Checked += (_, _) =>
            {
                if (mode == model.App.Appearance.Mode) return;
                focusKey = key;
                focusByKeyboard = b.FocusState == FocusState.Keyboard;
                model.App.ChangeAppearance(mode);
            };
            Focusable(b, key);
            Grid.SetColumn(b, i);
            row.Children.Add(b);
        }
        return row;
    }

    /// <summary>
    /// A choice's picture (Mac <c>AppearanceChoices.picture</c>): the panel
    /// colour's ground and, on it, the panel as it looks in that appearance,
    /// scaled to the picture's width from the top. The new panel fills the
    /// picture; the classic one sits 22 DIP in from the sides and 10 from the
    /// top with 5 DIP top corners and a black 25 % shadow. 跟随系统 shows the
    /// dark panel with the light one over its left half.
    /// The Mac draws the panel off screen on its sample readings each time;
    /// here pictures of this panel on the same sample (the scene
    /// 「appearance-sample」) ship with the app (<c>Assets/AppearanceThumbnails</c>,
    /// from CI's <c>native-ui-results/appearance-thumbnails</c>): local files, no
    /// network, none of the user's own data. Until they are decoded, or if one
    /// is missing or unreadable, the picture is the ground alone.
    /// </summary>
    private static FrameworkElement AppearancePicture(AppearanceMode mode, bool classic)
    {
        const double height = 78;
        var picture = new Grid { Height = height, IsHitTestVisible = false };
        picture.Children.Add(AppearanceField(mode));
        // Shown only once every panel picture it needs has decoded: no shadow mask or empty frame before.
        var panels = new Grid { Opacity = 0 };
        if (classic)
        {
            panels.Margin = new Thickness(22, 10, 22, 0);
            var shadowHost = new Grid();
            // The shadow's shape, in the classic panel's own colour under each half (never a black
            // block, no fringe round the pictures' corners): rounded at the top only, as on the Mac,
            // its bottom corners below the picture's edge.
            var lightPanelColour = Theme.Hex(ClassicPalette.Light.Panel);
            var darkPanelColour = Theme.Hex(ClassicPalette.Dark.Panel);
            Brush fill;
            if (mode == AppearanceMode.System)
            {
                var halves = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 0) };
                halves.GradientStops.Add(new GradientStop { Color = lightPanelColour, Offset = 0 });
                halves.GradientStops.Add(new GradientStop { Color = lightPanelColour, Offset = 0.5 });
                halves.GradientStops.Add(new GradientStop { Color = darkPanelColour, Offset = 0.5 });
                halves.GradientStops.Add(new GradientStop { Color = darkPanelColour, Offset = 1 });
                fill = halves;
            }
            else fill = Theme.Solid(mode == AppearanceMode.Light ? lightPanelColour : darkPanelColour);
            var shape = new Rectangle { RadiusX = 5, RadiusY = 5, Margin = new Thickness(0, 0, 0, -12), Fill = fill };
            panels.Children.Add(shadowHost);
            panels.Children.Add(shape);
            BlackShadow(shadowHost, shape);
        }
        double radius = classic ? 5 : 7;
        var corners = classic ? new CornerRadius(radius, radius, 0, 0) : new CornerRadius(radius);
        string style = classic ? "classic" : "modern";
        Border Thumbnail() => new() { CornerRadius = corners };
        Border? dark = mode == AppearanceMode.Light ? null : Thumbnail();
        Border? lightPanel = mode == AppearanceMode.Dark ? null : Thumbnail();
        if (dark != null) panels.Children.Add(dark);
        if (lightPanel != null) panels.Children.Add(lightPanel);
        picture.Children.Add(panels);
        double shownWidth = 0;
        bool Show(ImageSource? darkSource, ImageSource? lightSource, double width)
        {
            if (dark != null && darkSource == null || lightPanel != null && lightSource == null) return false;
            if (dark != null) dark.Background = ThumbnailBrush(darkSource!);
            if (lightPanel != null) lightPanel.Background = ThumbnailBrush(lightSource!);
            if (mode == AppearanceMode.System)
            {
                // Each half rounds its own outer corners; the dark one stops 1 DIP under the light one's
                // edge, so no dark fringe shows round the light top-left corner (the Mac clips both as one).
                lightPanel!.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, width / 2, height) };
                dark!.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(width / 2 - 1, 0, width / 2 + 1, height) };
            }
            panels.Opacity = 1;
            return true;
        }
        // The page is built again on every change: the pictures decoded for the last width go up at once.
        if (thumbnailWidths.TryGetValue(style, out var last))
        {
            ImageSource? cachedDark = null, cachedLight = null;
            bool ready = (dark == null || Decoded(style, false, last.Pixels, out cachedDark))
                && (lightPanel == null || Decoded(style, true, last.Pixels, out cachedLight));
            if (ready && Show(cachedDark, cachedLight, last.Width)) shownWidth = last.Width;
        }
        picture.SizeChanged += async (_, e) =>
        {
            picture.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, height) };
            double width = e.NewSize.Width - (classic ? 44 : 0);
            if (width <= 0 || Math.Abs(width - shownWidth) < 0.5) return;
            shownWidth = width;
            int pixels = (int)Math.Round(width * (picture.XamlRoot?.RasterizationScale ?? 1));
            thumbnailWidths[style] = (width, pixels);
            var darkSource = dark == null ? null : await ThumbnailSource(style, false, pixels);
            var lightSource = lightPanel == null ? null : await ThumbnailSource(style, true, pixels);
            if (Math.Abs(width - shownWidth) >= 0.5) return; // a newer size is decoding
            Show(darkSource, lightSource, width);
        };
        return picture;
    }

    /// <summary>The width each style's pictures were last drawn at (DIPs, pixels).</summary>
    private static readonly Dictionary<string, (double Width, int Pixels)> thumbnailWidths = [];

    /// <summary>A picture already decoded at <paramref name="pixels"/> (null when its file could not be read).</summary>
    private static bool Decoded(string style, bool light, int pixels, out ImageSource? source)
    {
        source = null;
        if (!thumbnails.TryGetValue(ThumbnailKey(style, light, pixels), out var decoding) || !decoding.IsCompletedSuccessfully) return false;
        source = decoding.Result;
        return true;
    }

    /// <summary>The panel pictures decoded so far, by file and width in pixels (every page rebuild draws them again).</summary>
    private static readonly Dictionary<string, Task<ImageSource?>> thumbnails = [];

    private static string ThumbnailFile(string style, bool light) => $"{style}-{(light ? "light" : "dark")}.png";

    private static string ThumbnailKey(string style, bool light, int pixels) => $"{ThumbnailFile(style, light)}@{pixels}";

    private static Task<ImageSource?> ThumbnailSource(string style, bool light, int pixels)
    {
        string key = ThumbnailKey(style, light, pixels);
        if (!thumbnails.TryGetValue(key, out var decoding)) thumbnails[key] = decoding = DecodeThumbnail(ThumbnailFile(style, light), pixels);
        return decoding;
    }

    /// <summary>
    /// One of the shipped pictures (520 px wide, 1x) from the install folder,
    /// scaled once to the width it is drawn (Fant, like the Mac's high-quality
    /// downscale of its 1x render). Null when the file is missing or unreadable.
    /// </summary>
    private static async Task<ImageSource?> DecodeThumbnail(string file, int pixels)
    {
        try
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppearanceThumbnails", file);
            if (!File.Exists(path)) return null;
            using var stream = await FileRandomAccessStream.OpenAsync(path, FileAccessMode.Read);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            uint width = (uint)Math.Clamp(pixels, 1, (int)decoder.PixelWidth);
            var transform = new BitmapTransform
            {
                ScaledWidth = width,
                ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * (double)width / decoder.PixelWidth)),
                InterpolationMode = BitmapInterpolationMode.Fant,
            };
            var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap);
            return source;
        }
        catch (Exception ex)
        {
            ShellLog.Write($"appearance thumbnail {file}: {ex.GetType().Name}");
            return null;
        }
    }

    /// <summary>A decoded picture over its frame: filling the width, from the top, the rest cut off.</summary>
    private static ImageBrush ThumbnailBrush(ImageSource source) => new()
    {
        ImageSource = source,
        Stretch = Stretch.UniformToFill,
        AlignmentX = AlignmentX.Center,
        AlignmentY = AlignmentY.Top,
    };

    /// <summary>Mac <c>.shadow(color: .black.opacity(0.25), radius: 3, y: 1)</c>: a SwiftUI radius is half the composition blur.</summary>
    private static void BlackShadow(FrameworkElement host, Rectangle shape)
    {
        void Apply()
        {
            try
            {
                var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
                var shadow = compositor.CreateDropShadow();
                shadow.BlurRadius = 6;
                shadow.Offset = new Vector3(0, 1, 0);
                shadow.Color = Colors.Black;
                shadow.Opacity = 0.25f;
                shadow.Mask = shape.GetAlphaMask();
                var sprite = compositor.CreateSpriteVisual();
                sprite.RelativeSizeAdjustment = Vector2.One;
                sprite.Shadow = shadow;
                ElementCompositionPreview.SetElementChildVisual(host, sprite);
            }
            catch (Exception)
            {
                // A shadow is decoration; the picture reads fine without it.
            }
        }
        if (shape.IsLoaded) Apply();
        else shape.Loaded += (_, _) => Apply();
    }

    /// <summary>The picture's ground: the light or dark panel colour, 跟随系统 half of each (light on the left).</summary>
    private static FrameworkElement AppearanceField(AppearanceMode mode)
    {
        var light = Theme.Solid(Theme.FromArgb(Palette.Light.Panel));
        var dark = Theme.Solid(Theme.FromArgb(Palette.Dark.Panel));
        var field = new Grid { Height = 78, CornerRadius = new CornerRadius(7) };
        if (mode != AppearanceMode.System)
        {
            field.Background = mode == AppearanceMode.Light ? light : dark;
            return field;
        }
        field.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        field.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // A grid's corner radius does not clip its children: each half rounds its own outer corners.
        var left = new Border { Background = light, CornerRadius = new CornerRadius(7, 0, 0, 7) };
        var right = new Border { Background = dark, CornerRadius = new CornerRadius(0, 7, 7, 0) };
        Grid.SetColumn(right, 1);
        field.Children.Add(left);
        field.Children.Add(right);
        return field;
    }
}
