using System.Collections.Frozen;
using System.Globalization;

namespace VibeUsage.Display;

/// <summary>The curve 近期消耗 draws, in strip order (Mac <c>RecentUsageMetric</c>); saved as <c>recentUsageMetric</c>.</summary>
public enum Hero { Cost, Token, Cached, ActiveTime }
public enum Metric { Tokens, Cost }
public enum Dimension { Model, Terminal, Tool }

public sealed class UsageFilters
{
    public IReadOnlySet<string> Sources { get; }
    public IReadOnlySet<string> Models { get; }
    public IReadOnlySet<string> Hostnames { get; }

    public UsageFilters(IEnumerable<string>? sources = null, IEnumerable<string>? models = null, IEnumerable<string>? hostnames = null)
    {
        Sources = (sources ?? []).ToFrozenSet(StringComparer.Ordinal);
        Models = (models ?? []).ToFrozenSet(StringComparer.Ordinal);
        Hostnames = (hostnames ?? []).ToFrozenSet(StringComparer.Ordinal);
    }

    internal bool IncludesActivity(UsageBucket b) => (Sources.Count == 0 || Sources.Contains(b.Source))
        && (Hostnames.Count == 0 || Hostnames.Contains(b.Hostname));

    public bool SameActivityConditions(UsageFilters other) =>
        Sources.SetEquals(other.Sources) && Hostnames.SetEquals(other.Hostnames);
}

public sealed record FilterChip(Dimension Dimension, string Title);
public sealed record FilterChips(IReadOnlyList<FilterChip> Chips, string? LockedTool);

public sealed class UsagePanelState
{
    public Provider? SelectedSubscription { get; set; }
    public Hero Hero { get; set; } = Hero.Cost;
    public bool DetailsExpanded { get; set; }
    public bool FilterMenuOpen { get; set; }
    public int Presentation { get; private set; }
    public bool UsesCny { get; private set; }
    public bool UsesChineseTokens { get; private set; }
    /// <summary>Both styles start on the rolling 24 hours (Mac 12-04).</summary>
    public UsageRange Range { get; set; } = new(Period.RollingDay);
    public UsageFilters Filters { get; set; } = new();
    /// <summary>
    /// The one Token / 费用 switch on 「› 详情」, shared by the three distributions
    /// (Mac <c>distributionMetric</c>, 12-04 design): it lasts for this run of the
    /// app, through closing and opening the panel.
    /// </summary>
    public Metric DistributionMetric { get; set; } = Metric.Tokens;

    public void PanelDidOpen()
    {
        SelectedSubscription = null;
        DetailsExpanded = false;
        FilterMenuOpen = false;
        Presentation++;
    }

    /// <summary>
    /// A click on a 订阅配额 row: 近期消耗 counts only that subscription; the
    /// same row again shows everything. Nothing to choose with one
    /// subscription (Mac <c>toggleSubscription</c>). True when the selection changed.
    /// </summary>
    public bool ToggleSubscription(Provider provider, IReadOnlyList<Provider> enabled)
    {
        if (enabled.Count <= 1 || !enabled.Contains(provider)) return false;
        SelectedSubscription = SelectedSubscription == provider ? null : provider;
        return true;
    }

    public void ToggleHeroUnit()
    {
        if (Hero == Hero.Cost) UsesCny = !UsesCny;
        if (Hero == Hero.Token) UsesChineseTokens = !UsesChineseTokens;
    }

    public void ClearFilters()
    {
        Filters = new();
        FilterMenuOpen = false;
    }

    private Provider? LockedSubscription(IReadOnlyList<Provider> enabled) =>
        enabled.Count > 1 && SelectedSubscription is { } p && enabled.Contains(p) ? p : null;

    public UsageFilters EffectiveFilters(IReadOnlyList<Provider> enabled) =>
        LockedSubscription(enabled) is { } p ? new([p.UsageSource()], Filters.Models, Filters.Hostnames) : Filters;

    public FilterChips Chips(IReadOnlyList<Provider> enabled, UsageNames? names = null)
    {
        string ToolName(string id) => names?.ToolName(id) ?? id;
        var locked = LockedSubscription(enabled);
        string? lockedName = null;
        if (locked is { } p)
        {
            var name = ToolName(p.UsageSource());
            lockedName = name == p.UsageSource() ? p.DisplayName() : name;
        }
        var chips = new List<FilterChip>();
        void Add(Dimension d, IEnumerable<string> names)
        {
            var sorted = names.Order(Comparer<string>.Create((a, b) => CultureInfo.CurrentCulture.CompareInfo.Compare(
                a, b, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase))).ToArray();
            if (sorted.Length > 0) chips.Add(new(d, sorted.Length == 1 ? sorted[0] : $"{sorted[0]} +{sorted.Length - 1}"));
        }
        Add(Dimension.Terminal, Filters.Hostnames);
        if (locked == null) Add(Dimension.Tool, Filters.Sources.Select(ToolName));
        Add(Dimension.Model, Filters.Models);
        return new(chips, lockedName);
    }
}
