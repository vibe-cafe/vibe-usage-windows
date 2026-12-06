using Microsoft.UI.Xaml;
using VibeUsage.App.State;
using VibeUsage.Backend;

namespace VibeUsage.App.Settings;

/// <summary>
/// 外观 (Mac <c>SettingsAppearancePage</c>, modern, without skins): one 面板
/// card with 样式, 订阅额度显示 and 显示订阅配额. Both panel styles read
/// these. The 浅色 / 深色 / 跟随系统 choice is not here yet.
/// </summary>
internal sealed partial class SettingsWindow
{
    private void AppearancePage()
    {
        page.Children.Add(PageHeader("外观"));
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
}
