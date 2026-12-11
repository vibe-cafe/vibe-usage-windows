using System;

namespace VibeUsage.App.Panel;

/// <summary>
/// The classic panel's height (Mac <c>ClassicPanelSizing</c>, vibe-usage-app#303 and #304): the
/// dashboard is 620 DIP; signed out, the panel is its content's own height, from the header to
/// the sign-in's last line, and has no footer (Mac <c>PopoverView.unconfiguredView</c> has none).
/// Until 2026-12-11 the signed-out panel was 620 like the dashboard, as the frozen Tauri window,
/// with a stretch of empty panel under the sign-in. Where the panel goes is <c>FlyoutController</c>'s,
/// as for the new panel: the edge against the taskbar stays and the other one follows the height.
/// </summary>
public static class ClassicSizing
{
    public const double DashboardDip = 620;

    /// <summary>The footer (the sync line, 「更新数据」, 「关闭」) comes with the dashboard only.</summary>
    public static bool ShowsFooter(bool configured) => configured;

    /// <summary>
    /// The panel's height in DIPs: the dashboard's 620 when signed in (nothing measured), else
    /// what <paramref name="measureContent"/> gives at the panel's width, rounded up to a whole DIP.
    /// </summary>
    public static double HeightDip(bool configured, Func<double> measureContent) =>
        configured ? DashboardDip : Math.Ceiling(measureContent());
}
