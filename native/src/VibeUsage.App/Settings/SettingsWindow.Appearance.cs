using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using VibeUsage.App.Panel;
using VibeUsage.App.State;
using VibeUsage.Backend;

namespace VibeUsage.App.Settings;

/// <summary>
/// 外观 (Mac <c>SettingsAppearancePage</c>, modern, without skins): the
/// 浅色 / 深色 / 跟随系统 choice, then one 面板 card with 样式, 订阅额度显示
/// and 显示订阅配额. Both panel styles read the 面板 card. The choice's
/// pictures are the panel colours only for now; the panel thumbnails come
/// later (#145 W7).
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
    /// ring when chosen, its name 5 DIP under it. A radio group for Narrator.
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
            framed.Children.Add(AppearanceField(mode));
            framed.Children.Add(new Border { Height = 78, CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1), BorderBrush = Theme.Solid(Theme.TextC(0.12)) });
            if (on) framed.Children.Add(new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(2), BorderBrush = Theme.Text, Margin = new Thickness(-3) });
            var name = TextLine(Theme.T(title, 11, Face.Text, on ? Wt.SemiBold : Wt.Regular, Theme.Text), (11, Face.Text));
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
