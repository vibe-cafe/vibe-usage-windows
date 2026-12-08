using System;
using System.IO;
using VibeUsage.App.Shell;

namespace VibeUsage.App.State;

/// <summary>Settings → 外观 → 浅色 / 深色 / 跟随系统 (Mac <c>AppearanceMode</c>).</summary>
internal enum AppearanceMode { System, Light, Dark }

/// <summary>
/// The appearance the panel, in either style, and the settings window draw in (Mac
/// <c>AppearancePreference</c>). The choice lives in the shell's own
/// <c>appearance.txt</c> next to <c>interface-style.txt</c>, outside
/// <c>settings.json</c>, so neither a Tauri rollback nor an older native
/// build rewrites it. With no saved choice, an earlier install (the same
/// evidence the panel style uses, read before anything is written) keeps
/// dark, the only appearance it knew; a new install and the external test
/// build follow the system. 跟随系统 reads Windows' app mode
/// (<c>AppsUseLightTheme</c>), not the taskbar's.
/// </summary>
internal sealed class AppearancePreference
{
    private readonly string? file;
    private readonly Func<bool> systemLight;

    public AppearanceMode Mode { get; private set; }

    /// <summary>Windows' app mode is light (read when following it starts and on every theme broadcast).</summary>
    public bool SystemLight { get; private set; }

    /// <summary>What the panel and the settings window draw in now.</summary>
    public bool Light => Mode == AppearanceMode.Light || Mode == AppearanceMode.System && SystemLight;

    /// <summary>The resolved appearance changed (a new choice, or the system's while following it).</summary>
    public event Action? Changed;

    /// <summary>In memory only (the fake backend, tests).</summary>
    public AppearancePreference(AppearanceMode mode, Func<bool> systemLight)
    {
        this.systemLight = systemLight;
        Mode = mode;
        SystemLight = systemLight();
    }

    public AppearancePreference(string roaming, bool earlierInstall, Func<bool> systemLight)
    {
        this.systemLight = systemLight;
        file = Path.Combine(roaming, "appearance.txt");
        SystemLight = systemLight();
        try
        {
            if (File.Exists(file) && Enum.TryParse(File.ReadAllText(file).Trim(), out AppearanceMode saved) && Enum.IsDefined(saved))
            {
                Mode = saved;
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShellLog.Write("appearance: cannot read the saved choice");
        }
        Mode = earlierInstall ? AppearanceMode.Dark : AppearanceMode.System;
        Save();
    }

    public void Select(AppearanceMode next)
    {
        if (next == Mode) return;
        bool light = Light;
        Mode = next;
        // Following the system starts from what it says now, not from the last broadcast seen.
        if (next == AppearanceMode.System) SystemLight = systemLight();
        Save();
        // Like every setting, the log names what happened, not the value.
        ShellLog.Write("appearance: changed");
        if (Light != light) Changed?.Invoke();
    }

    /// <summary>Windows broadcast a theme change: read the app mode again.</summary>
    public void SystemChanged()
    {
        bool now = systemLight();
        if (now == SystemLight) return;
        bool light = Light;
        SystemLight = now;
        ShellLog.Write("appearance: system theme changed");
        if (Light != light) Changed?.Invoke();
    }

    public static string Key(AppearanceMode mode) => mode switch
    {
        AppearanceMode.Light => "light",
        AppearanceMode.Dark => "dark",
        _ => "system",
    };

    /// <summary>The CI switch <c>--test-appearance=</c>; anything else is dark, like the screenshots before the choice existed.</summary>
    public static AppearanceMode Parse(string? key) => key switch
    {
        "light" => AppearanceMode.Light,
        "system" => AppearanceMode.System,
        _ => AppearanceMode.Dark,
    };

    private void Save()
    {
        if (file == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", Mode.ToString());
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShellLog.Write("appearance: cannot save the choice");
        }
    }
}
