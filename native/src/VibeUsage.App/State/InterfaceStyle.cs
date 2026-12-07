using System;
using System.IO;
using VibeUsage.App.Shell;

namespace VibeUsage.App.State;

internal enum InterfaceStyle { Modern, Classic }

// Each persisted value describes one reachable combination of skin and reminder.
internal sealed class StylePreference
{
    private readonly string? file;
    private enum Choice { Modern, Classic, Invite, SwitchBack }
    private Choice choice;

    // The classic panel's 「有新版皮肤了」 banner, paused 2026-12-01 like the Mac
    // (maintainer): upgraded users are no longer nudged toward the new panel.
    // The saved choice still records the pending invite, so turning this back on
    // shows it to users who never answered it.
    public static bool InviteBannerEnabled => false;

    public InterfaceStyle Style => choice is Choice.Classic or Choice.Invite ? InterfaceStyle.Classic : InterfaceStyle.Modern;
    public bool Invite => choice == Choice.Invite;
    public bool SwitchBack => choice == Choice.SwitchBack;

    public StylePreference(bool classic = false) => choice = classic ? Choice.Classic : Choice.Modern;

    // Inspect legacy markers before the backend initializes settings on first launch.
    public StylePreference(string roaming, string local)
    {
        file = Path.Combine(roaming, "interface-style.txt");
        try
        {
            if (File.Exists(file) && Enum.TryParse(File.ReadAllText(file).Trim(), out choice) && Enum.IsDefined(choice)) return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShellLog.Write("interface style: cannot read the saved choice");
        }
#if EXTERNAL_TEST
        Save(Choice.Modern);
#else
        Save(LegacyInstall(roaming, local) ? Choice.Invite : Choice.Modern);
#endif
    }

    /// <summary>What the Tauri app left behind: its settings, sync records, panel size or WebView data.</summary>
    private static bool LegacyInstall(string roaming, string local) =>
        File.Exists(Path.Combine(roaming, "settings.json"))
        || File.Exists(Path.Combine(roaming, "sync-history.json"))
        || File.Exists(Path.Combine(roaming, "window-size.json"))
        || Directory.Exists(Path.Combine(local, "EBWebView"));

    /// <summary>
    /// An earlier install of the release app: a saved style (any native build
    /// so far) or the Tauri app's files (Mac <c>appearanceUpgrade</c>: legacy
    /// keys or a saved interface style). Read before the first choice is
    /// written. The external test build is never an upgrade.
    /// </summary>
    public static bool EarlierInstall(string roaming, string local)
    {
#if EXTERNAL_TEST
        return false;
#else
        return File.Exists(Path.Combine(roaming, "interface-style.txt")) || LegacyInstall(roaming, local);
#endif
    }

    public void Select(InterfaceStyle next)
    {
        if (next != Style) Save(next == InterfaceStyle.Classic ? Choice.Classic : Choice.Modern);
    }

    public void TryModern() { if (Invite) Save(Choice.SwitchBack); }
    public void Dismiss()
    {
        if (Invite || SwitchBack) Save(Invite ? Choice.Classic : Choice.Modern);
    }

    private void Save(Choice next)
    {
        choice = next;
        if (file == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", next.ToString());
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShellLog.Write("interface style: cannot save the choice");
        }
    }
}
