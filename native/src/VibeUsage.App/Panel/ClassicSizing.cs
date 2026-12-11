using System;

namespace VibeUsage.App.Panel;

/// <summary>
/// The classic panel's height (Mac <c>ClassicPanelSizing</c>, vibe-usage-app#303 and #304): the
/// dashboard is 620 DIP; signed out, the panel is as tall as what it shows, from the header through
/// the sign-in to the footer, which stays signed out on Windows (「更新数据」 refreshes the quotas;
/// the Mac's sign-in view has no footer). Until 2026-12-11 the signed-out panel was 620 like the
/// dashboard, as the frozen Tauri window, with a stretch of empty panel between the sign-in and the
/// footer. Where the panel goes is <c>FlyoutController</c>'s, as for the new panel: the edge against
/// the taskbar stays and the other one follows the height.
/// </summary>
public static class ClassicSizing
{
    public const double DashboardDip = 620;

    /// <summary>
    /// The panel's height in DIPs: the dashboard's 620 when signed in (nothing measured), else
    /// what <paramref name="measureContent"/> gives at the panel's width (header, cards and footer),
    /// rounded up to a whole DIP.
    /// </summary>
    public static double HeightDip(bool configured, Func<double> measureContent) =>
        configured ? DashboardDip : Math.Ceiling(measureContent());
}
