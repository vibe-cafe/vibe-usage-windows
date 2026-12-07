namespace VibeUsage.Display.Tests;

public class ModernPanelTests
{
    /// <summary>「刷新额度」 always reads every enabled subscription, whichever row is picked (Mac #258).</summary>
    [Fact]
    public void refreshReadsEveryEnabledSubscription()
    {
        static QuotaPanelDisplay Panel(Provider[] enabled, Provider? selected = null) =>
            new([], enabled, selected, DateTimeOffset.UnixEpoch);
        Assert.Empty(Panel([]).RefreshTargets);
        Assert.Equal([Provider.Cursor], Panel([Provider.Cursor]).RefreshTargets);
        Provider[] both = [Provider.Codex, Provider.ClaudeCode];
        Assert.Equal(both, Panel(both).RefreshTargets);
        Assert.Equal(both, Panel(both, Provider.ClaudeCode).RefreshTargets);
        Assert.Equal(both, Panel(both, Provider.Grok).RefreshTargets);
    }

    [Fact]
    public void refreshSpinnerTurnsWhileAnyEnabledSubscriptionReads()
    {
        QuotaPanelDisplay Panel(Provider? selected, params Provider[] reading) => new([], [Provider.Codex, Provider.KimiCode], selected,
            DateTimeOffset.UnixEpoch, reading.ToHashSet());
        Assert.True(Panel(null, Provider.KimiCode).IsRefreshing);
        Assert.True(Panel(Provider.Codex, Provider.KimiCode).IsRefreshing);
        Assert.False(Panel(Provider.Codex, Provider.Grok).IsRefreshing);
        Assert.False(Panel(null).IsRefreshing);
    }

    [Fact]
    public void clickingARowFiltersToItAndClickingItAgainShowsEverything()
    {
        Provider[] enabled = [Provider.Codex, Provider.ClaudeCode];
        var state = new UsagePanelState();
        Assert.True(state.ToggleSubscription(Provider.Codex, enabled));
        Assert.Equal(Provider.Codex, state.SelectedSubscription);
        Assert.Equal("codex", Assert.Single(state.EffectiveFilters(enabled).Sources));
        Assert.True(state.ToggleSubscription(Provider.ClaudeCode, enabled));
        Assert.Equal(Provider.ClaudeCode, state.SelectedSubscription);
        Assert.True(state.ToggleSubscription(Provider.ClaudeCode, enabled));
        Assert.Null(state.SelectedSubscription);
        // One subscription has nothing to choose; a disabled one cannot be picked.
        Assert.False(state.ToggleSubscription(Provider.Codex, [Provider.Codex]));
        Assert.False(state.ToggleSubscription(Provider.Grok, enabled));
        Assert.Null(state.SelectedSubscription);
    }

    [Fact]
    public void realOpenReturnsToOverviewAndCollapsesDetails()
    {
        var state = new UsagePanelState { SelectedSubscription = Provider.Cursor, Hero = Hero.ActiveTime, DetailsExpanded = true };
        state.PanelDidOpen();
        Assert.Null(state.SelectedSubscription);
        Assert.Equal(Hero.ActiveTime, state.Hero);
        Assert.False(state.DetailsExpanded);
        Assert.Equal(1, state.Presentation);
    }
}
