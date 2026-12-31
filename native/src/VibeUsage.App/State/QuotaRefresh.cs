using System.Collections.Generic;
using System.Linq;
using VibeUsage.Backend;

namespace VibeUsage.App.State;

/// <summary>
/// The backend admits one quota read at a time. The card shows progress for the products being read.
/// </summary>
public static class QuotaRefresh
{
    /// <summary>A read is running somewhere, including one the panel's open asked for that waits for the proxy at start-up.</summary>
    public static bool Busy(QuotaCache? cache) => cache?.Refreshing == true;

    /// <summary>
    /// The subscriptions being read. The backend names them, except while an
    /// open waits for the proxy at start-up (<c>refreshing</c> with no
    /// providers): then every enabled subscription is about to be read.
    /// </summary>
    public static IReadOnlySet<Provider>? Reading(QuotaCache? cache, IReadOnlyList<Provider> enabled)
    {
        if (cache is not { Refreshing: true }) return null;
        if (cache.Scope is { } provider) return new HashSet<Provider> { provider };
        return (cache.Providers.Length > 0 ? cache.Providers : enabled).ToHashSet();
    }

    /// <summary>
    /// The state the panel opens with. Opening reads what is due, so a card never read yet (the app
    /// started into the tray) loads from the first frame; the backend's own events follow.
    /// </summary>
    public static QuotaCache? Opening(QuotaCache? cache)
    {
        if (cache is not { Refreshing: false }) return cache;
        var unread = cache.Snapshots.Where(NeverRead).Select(q => q.Provider).ToArray();
        return unread.Length == 0 ? cache : cache with { Refreshing = true, Providers = unread, Scope = null };
    }

    /// <summary>The backend's row for a subscription not read since the start (the Mac has no snapshot then).</summary>
    public static bool NeverRead(Quota quota) => quota is
        { Status.Kind: "noData", FetchedAt: null, LiveFailure: null, EmptyReason: null, SignIn: null };
}
