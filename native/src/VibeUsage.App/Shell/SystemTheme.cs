using Microsoft.Win32;

namespace VibeUsage.App.Shell;

/// <summary>
/// Windows' app mode (Settings → 个性化 → 颜色 → 「选择默认应用模式」):
/// <c>AppsUseLightTheme</c>, not the taskbar's <c>SystemUsesLightTheme</c>.
/// A missing value is Windows' default, light. Changes arrive as the
/// WM_SETTINGCHANGE 「ImmersiveColorSet」 broadcast the tray window gets.
/// </summary>
internal static class SystemTheme
{
    public static bool AppsUseLight() => Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
        "AppsUseLightTheme", 1) is not int v || v != 0;
}
