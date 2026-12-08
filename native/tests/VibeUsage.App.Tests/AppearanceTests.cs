using System;
using System.IO;
using VibeUsage.App.Shell;
using VibeUsage.App.State;
using Xunit;

namespace VibeUsage.App.Tests;

/// <summary>
/// Settings → 外观 → 浅色 / 深色 / 跟随系统: the default for an upgrade and a
/// new install (Mac AppearancePreference / appearanceUpgrade), the saved
/// choice, and following Windows' app mode.
/// </summary>
public sealed class AppearanceTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    private string Local => Path.Combine(root, "local");
    private string Saved => Path.Combine(root, "appearance.txt");
    private bool systemLight;

    public AppearanceTests() => ShellLog.UseDirectory(Path.Combine(Path.GetTempPath(), "vu-app-tests"));

    public void Dispose() => Directory.Delete(root, recursive: true);

    private AppearancePreference Launch() =>
        new(root, StylePreference.EarlierInstall(root, Local), () => systemLight);

    [Fact]
    public void ANewInstallFollowsTheSystemAndRemembersIt()
    {
        var first = Launch();
        Assert.Equal(AppearanceMode.System, first.Mode);
        Assert.Equal("System", File.ReadAllText(Saved));
        systemLight = true;
        Assert.True(Launch().Light);
    }

#if !EXTERNAL_TEST
    [Theory]
    [InlineData("interface-style.txt")]
    [InlineData("settings.json")]
    [InlineData("sync-history.json")]
    public void AnEarlierInstallStaysDark(string left)
    {
        File.WriteAllText(Path.Combine(root, left), "Modern");
        systemLight = true;
        var first = Launch();
        Assert.Equal(AppearanceMode.Dark, first.Mode);
        Assert.False(first.Light);
        Assert.Equal("Dark", File.ReadAllText(Saved));
    }

    [Fact]
    public void TheDefaultIsJudgedBeforeTheStyleSavesItsFirstChoice()
    {
        // App start: the evidence is read first; a new install's style then writes interface-style.txt.
        bool earlier = StylePreference.EarlierInstall(root, Local);
        _ = new StylePreference(root, Local);
        Assert.False(earlier);
        Assert.True(StylePreference.EarlierInstall(root, Local));
        Assert.Equal(AppearanceMode.System, new AppearancePreference(root, earlier, () => systemLight).Mode);
    }
#else
    [Fact]
    public void TheExternalTestBuildFollowsTheSystemEvenAfterAnEarlierInstall()
    {
        File.WriteAllText(Path.Combine(root, "interface-style.txt"), "Modern");
        Assert.Equal(AppearanceMode.System, Launch().Mode);
    }
#endif

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    [InlineData("System")]
    public void ASavedChoiceWinsOverTheDefault(string saved)
    {
        File.WriteAllText(Path.Combine(root, "interface-style.txt"), "Modern");
        File.WriteAllText(Saved, saved);
        Assert.Equal(saved, Launch().Mode.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("Sepia")]
    [InlineData("7")]
    public void AnUnreadableChoiceIsReplacedByTheDefault(string saved)
    {
        File.WriteAllText(Saved, saved);
        Assert.Equal(AppearanceMode.System, Launch().Mode);
        Assert.Equal("System", File.ReadAllText(Saved));
    }

    [Fact]
    public void ChoosingSavesAndRepaintsOnlyWhenTheLookChanges()
    {
        var appearance = Launch();
        int repaints = 0;
        appearance.Changed += () => repaints++;
        appearance.Select(AppearanceMode.Dark);   // system is dark: same look
        Assert.Equal(0, repaints);
        Assert.Equal("Dark", File.ReadAllText(Saved));
        appearance.Select(AppearanceMode.Light);
        Assert.Equal(1, repaints);
        Assert.True(appearance.Light);
        Assert.Equal(AppearanceMode.Light, Launch().Mode);
    }

    [Fact]
    public void FollowingTheSystemTracksItsAppModeLive()
    {
        var appearance = Launch();
        int repaints = 0;
        appearance.Changed += () => repaints++;
        systemLight = true;
        appearance.SystemChanged();
        Assert.True(appearance.Light);
        Assert.Equal(1, repaints);
        appearance.SystemChanged();   // a broadcast with no change
        Assert.Equal(1, repaints);
        appearance.Select(AppearanceMode.Dark);
        Assert.Equal(2, repaints);
        systemLight = false;
        appearance.SystemChanged();   // not following: nothing to repaint
        Assert.Equal(2, repaints);
        Assert.False(appearance.Light);
    }

    [Fact]
    public void ChoosingToFollowTheSystemReadsItAgain()
    {
        var appearance = Launch();
        appearance.Select(AppearanceMode.Dark);
        int repaints = 0;
        appearance.Changed += () => repaints++;
        systemLight = true;   // changed with no broadcast seen
        appearance.Select(AppearanceMode.System);
        Assert.True(appearance.SystemLight);
        Assert.True(appearance.Light);
        Assert.Equal(1, repaints);
    }

    [Fact]
    public void TheFakeBackendIsDarkUnlessToldOtherwise()
    {
        Assert.Equal(AppearanceMode.Dark, AppearancePreference.Parse(null));
        Assert.Equal(AppearanceMode.Light, AppearancePreference.Parse("light"));
        Assert.Equal(AppearanceMode.System, AppearancePreference.Parse("system"));
        Assert.Equal(AppearanceMode.Dark, AppearancePreference.Parse("sepia"));
        var demo = new AppearancePreference(AppearancePreference.Parse("system"), () => true);
        Assert.True(demo.Light);
        Assert.False(File.Exists(Saved));
    }

    [Fact]
    public void TheTestSwitchIsRead()
    {
        Assert.Equal("light", LaunchOptions.Parse(["--test-appearance=light"]).Appearance);
        Assert.Null(LaunchOptions.Parse([]).Appearance);
    }

    [Fact]
    public void TheThumbnailsCanAskForTheClassicPanelOnScene01()
    {
        var options = LaunchOptions.Parse(["--fake-backend", "--test-demo=01", "--test-style=classic"]);
        Assert.True(options.ClassicStyle);
        Assert.False(options.Demo.Classic);
        Assert.False(LaunchOptions.Parse(["--test-demo=01"]).ClassicStyle);
        Assert.True(DemoSettings.Find("appearance-picker-classic")!.Classic);
        Assert.False(DemoSettings.Find("appearance-picker")!.Classic);
    }
}
