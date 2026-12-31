//! Subscription-quota coordination. Native Codex/Claude readers stay in
//! place; Kimi/ZCode/Grok use the versioned vendored-CLI contract.

use crate::services::{claude_usage, codex_usage, quota_cli, test_diagnostics};
use crate::state::{AppSettings, RateLimitCache};
use crate::Backend;
use serde::Serialize;
use std::time::Duration;
use vibe_core::statusline_hook::StatuslineHook;
use vibe_core::{ProviderRateLimit, RateLimitLiveFailure, RateLimitProvider, RateLimitStatus};

/// One rule for every product (maintainer, 2026-12-31): opening the panel reads
/// it, unless it was read within this time, and a click on refresh always does.
/// Nothing reads while nobody looks (`shown_providers`).
const MAX_AGE: Duration = Duration::from_secs(60);

pub fn statusline_hook(app: &Backend) -> StatuslineHook {
    StatuslineHook::new(crate::services::sync_engine::node_for_statusline(app))
}

fn selected_providers(settings: &AppSettings) -> Vec<RateLimitProvider> {
    if settings.quota_selection_initialized {
        return settings.selected_quota_product_ids.clone();
    }
    [
        settings
            .codex_rate_limit_enabled
            .then_some(RateLimitProvider::Codex),
        settings
            .claude_rate_limit_enabled
            .then_some(RateLimitProvider::ClaudeCode),
    ]
    .into_iter()
    .flatten()
    .collect()
}

/// What the panel's open and refresh read: nothing while 「显示订阅配额」 is
/// off, when no panel shows a quota.
fn shown_providers(settings: &AppSettings) -> Vec<RateLimitProvider> {
    if settings.show_quota_section { selected_providers(settings) } else { Vec::new() }
}

/// Forgets every reading. With 「显示订阅配额」 off no read follows that could
/// correct it, so the status column in Settings must not go on naming an old
/// failure. A round under way stops before its next product.
pub(crate) fn forget(app: &Backend) {
    {
        let mut cache = app.ctx().rate_limits.lock().unwrap();
        cache.refreshing_providers.clear();
        cache.snapshots.clear();
    }
    let _ = app.emit("rate-limits-updated", cached_rate_limits(app));
}

fn needs_refresh(cache: &RateLimitCache, provider: RateLimitProvider, force: bool) -> bool {
    // A read the egress check paused is tried again at the next refresh (the
    // check keeps its own one-minute answer, so nothing extra goes out while
    // the route stays direct).
    force
        || cache
            .snapshots
            .get(&provider)
            .map(|(snapshot, at)| at.elapsed() > MAX_AGE || recheck_egress(snapshot))
            .unwrap_or(true)
}

/// A card on the panel has not been read within the interval.
fn overdue(app: &Backend) -> bool {
    let ctx = app.ctx();
    let settings = ctx.settings.lock().unwrap();
    let cache = ctx.rate_limits.lock().unwrap();
    shown_providers(&settings)
        .iter()
        .any(|p| cache.snapshots.get(p).is_none_or(|(_, at)| at.elapsed() > MAX_AGE))
}

// A switch turned off removes the product from this round even if it is
// turned back on before the reader reaches it.
pub(super) fn pending(app: &Backend, provider: RateLimitProvider) -> bool {
    let ctx = app.ctx();
    let settings = ctx.settings.lock().unwrap();
    selected_providers(&settings).contains(&provider)
        && ctx.rate_limits.lock().unwrap().refreshing_providers.contains(&provider)
}

// A read the egress check paused is read again at the next refresh, whatever
// its status (numbers kept from a local record included). `ProxyUnsupported`
// and `ProxyUnresolved` are pauses too, but keep the interval their read had
// before it was named (#190, #210): Claude's `ProxyUnsupported` comes from the
// egress check, the other products' from the CLI.
fn recheck_egress(snapshot: &ProviderRateLimit) -> bool {
    match snapshot.live_failure {
        Some(
            RateLimitLiveFailure::EgressRegionUnsupported { .. }
            | RateLimitLiveFailure::EgressUnconfirmed
            | RateLimitLiveFailure::ProxyNotDetected,
        ) => true,
        Some(RateLimitLiveFailure::ProxyUnsupported) => snapshot.provider == RateLimitProvider::ClaudeCode,
        _ => false,
    }
}

pub async fn get_rate_limits(
    app: &Backend,
    force: bool,
    scope: Option<RateLimitProvider>,
    retry_provider: Option<RateLimitProvider>,
) -> Vec<ProviderRateLimit> {
    let ctx = app.ctx();
    if scope.is_none() && shown_providers(&ctx.settings.lock().unwrap()).is_empty() {
        return cached_rate_limits(app).snapshots;
    }
    let _reading = match ctx.rate_limit_refresh.try_lock() {
        Ok(reading) => reading,
        Err(_) => {
            // Join the current read even if its start event hasn't reached the UI.
            let reading = ctx.rate_limit_refresh.lock().await;
            // It may have read one product only: the panel's open still owes the rest.
            if force || !overdue(app) {
                return cached_rate_limits(app).snapshots;
            }
            reading
        }
    };
    if scope.is_none() && !ctx.launch_network_ready() {
        // The panel was opened before a login launch's proxy is up: its cards load until then.
        ctx.rate_limits.lock().unwrap().refreshing = true;
        let _ = app.emit("rate-limits-updated", cached_rate_limits(app));
    }
    ctx.wait_launch_network().await;
    let refresh = if force { Refresh::Manual(retry_provider) } else { Refresh::IfDue };
    read_selected(app, refresh, scope).await
}

// A changed selection, credential or route must be evaluated after an older
// read releases the lock: it may have used settings that are no longer valid.
pub(crate) async fn read_after_change(
    app: &Backend,
    force: bool,
    scope: Option<RateLimitProvider>,
) -> Vec<ProviderRateLimit> {
    let ctx = app.ctx();
    ctx.wait_launch_network().await;
    // Only a forced read completed while we waited can satisfy another
    // forced request. A panel read may have skipped fresh cards.
    let requested_after = ctx.rate_limits.lock().unwrap().completed_forced_reads;
    let _refresh_guard = ctx.rate_limit_refresh.lock().await;
    let effective_force = {
        let cache = ctx.rate_limits.lock().unwrap();
        force && cache.completed_forced_reads == requested_after
    };
    let refresh = if effective_force { Refresh::SettingsChanged } else { Refresh::IfDue };
    read_selected(app, refresh, scope).await
}

// A settings change and a classic retry can require every card to be read
// again. Only an explicit refresh of Claude or all cards bypasses Claude's wait.
enum Refresh {
    IfDue,
    SettingsChanged,
    Manual(Option<RateLimitProvider>),
}

/// What one round of reads was asked for, and has read so far.
#[derive(Clone, Copy)]
pub(crate) struct Round {
    pub region: vibe_core::quota_product::ZCodeQuotaRegion,
    pub manual: bool,
    /// Codex was read in this round (`display_rate_limits`).
    pub fresh_codex: bool,
}

async fn read_selected(
    app: &Backend,
    refresh: Refresh,
    scope: Option<RateLimitProvider>,
) -> Vec<ProviderRateLimit> {
    let ctx = app.ctx();
    let force = !matches!(refresh, Refresh::IfDue);
    // Lock order is settings -> cache, also used by credential mutation commands.
    let (region, generation, due) = {
        let settings = ctx.settings.lock().unwrap();
        let mut selected = match scope {
            None => shown_providers(&settings),
            Some(_) => selected_providers(&settings),
        };
        selected.retain(|p| scope.is_none_or(|one| one == *p));
        if scope.is_some() && selected.is_empty() {
            drop(settings);
            return cached_rate_limits(app).snapshots;
        }
        test_diagnostics::record_refresh_started(app.options(), selected.clone());
        let mut cache = ctx.rate_limits.lock().unwrap();
        let due: Vec<_> = selected.into_iter()
            .filter(|p| needs_refresh(&cache, *p, force))
            .collect();
        cache.refreshing = true;
        cache.refresh_scope = scope;
        cache.refreshing_providers = due.clone();
        (settings.z_code_quota_region, cache.generation(), due)
    };
    let _ = app.emit("rate-limits-updated", cached_rate_limits(app));
    use RateLimitProvider::{Antigravity, ClaudeCode, Codex};
    let mut fresh_codex = false;
    // Antigravity takes 4 to 20 s: last and in a CLI run of its own, so the
    // other products' numbers do not wait for it.
    let (antigravity, cli): (Vec<_>, Vec<_>) =
        due.iter().copied().filter(|p| quota_cli::uses_cli(*p)).partition(|p| *p == Antigravity);
    for group in [&[Codex][..], &[ClaudeCode], &cli, &antigravity] {
        let requested: Vec<_> = group.iter().copied().filter(|p| pending(app, *p)).collect();
        if requested.is_empty() {
            continue;
        }
        ctx.rate_limits.lock().unwrap().active_group.clone_from(&requested);
        let manual = match refresh {
            Refresh::Manual(target) => target.is_none_or(|p| requested.contains(&p)),
            _ => false,
        };
        let round = Round { region, manual, fresh_codex };
        let snapshots = app.0.network.quotas(app, &requested, round).await;
        let mut cache = ctx.rate_limits.lock().unwrap();
        for row in snapshots {
            if cache.refreshing_providers.contains(&row.provider) {
                fresh_codex |= row.provider == Codex;
                cache.store(row, generation);
            }
        }
        // The completion event publishes the last group.
        cache.refreshing_providers.retain(|p| !requested.contains(p));
        let partial = !cache.refreshing_providers.is_empty();
        drop(cache);
        if partial {
            let _ = app.emit("rate-limits-updated", display_rate_limits(app, fresh_codex));
        }
    }

    let result = display_rate_limits(app, fresh_codex).snapshots;
    {
        let mut cache = ctx.rate_limits.lock().unwrap();
        // Keep the existing refresh intervals measured from the end of the round.
        let finished = tokio::time::Instant::now();
        for provider in &due {
            if let Some((_, at)) = cache.snapshots.get_mut(provider) {
                *at = finished;
            }
        }
        cache.refreshing = false;
        cache.refresh_scope = None;
        cache.refreshing_providers.clear();
        cache.active_group.clear();
        if force && scope.is_none() {
            cache.completed_forced_reads += 1;
        }
    }
    let _ = app.emit("rate-limits-updated", CachedRateLimits {
        snapshots: result.clone(),
        refreshing: false,
        scope,
        providers: due,
    });
    for snapshot in result
        .iter()
        .filter(|row| scope.is_none_or(|p| p == row.provider))
    {
        test_diagnostics::record_result(app.options(), snapshot);
    }
    result
}

pub(crate) async fn read_group(
    app: &Backend,
    due: &[RateLimitProvider],
    round: Round,
) -> Vec<ProviderRateLimit> {
    // Read egress settings immediately before each provider's request.
    let egress = || app.ctx().settings.lock().unwrap().egress();
    if due == [RateLimitProvider::Codex] {
        let pending = || pending(app, RateLimitProvider::Codex);
        return vec![codex_usage::read(&app.ctx().http, egress(), &app.0.codex_cache, pending).await];
    }

    if due == [RateLimitProvider::ClaudeCode] {
        let pending = || pending(app, RateLimitProvider::ClaudeCode);
        let painted = || {
            let _ = app.emit("rate-limits-updated", display_rate_limits(app, round.fresh_codex));
        };
        let cards = &app.ctx().rate_limits;
        let wait = &app.0.claude_wait;
        return vec![claude_usage::fetch(egress(), round.manual, cards, wait, pending, painted).await];
    }

    match quota_cli::fetch(app, due, round.region).await {
        Ok(snapshots) => snapshots,
        Err(error) => {
            log::debug!("CLI quota unavailable: {error}");
            test_diagnostics::record_failure(app.options(), due.to_vec(), error.diagnostic_code());
            let cache = app.ctx().rate_limits.lock().unwrap();
            let shown = |p| cache.snapshots.get(p).map(|(snapshot, _)| snapshot);
            due.iter().map(|p| after_call_failure(error, *p, shown(p), vibe_core::rate_limit::now_epoch())).collect()
        }
    }
}

/// A card after the whole CLI call failed. A pause keeps the numbers it shows,
/// as the CLI does from its own cache when it still answers.
fn after_call_failure(
    error: quota_cli::FetchError,
    provider: RateLimitProvider,
    shown: Option<&ProviderRateLimit>,
    now: f64,
) -> ProviderRateLimit {
    let failure = error.live_failure();
    match shown.filter(|shown| failure.is_pause() && shown.status == RateLimitStatus::Ok) {
        Some(shown) => claude_usage::keep_numbers(shown, failure, now),
        None => error.snapshot(provider),
    }
}

#[derive(Serialize)]
pub struct CachedRateLimits {
    pub(crate) snapshots: Vec<ProviderRateLimit>,
    refreshing: bool,
    providers: Vec<RateLimitProvider>,
    // null = all selected subscriptions; otherwise the requested provider.
    scope: Option<RateLimitProvider>,
}

/// Local-only card state, including the scoped live cache on a cold open.
pub fn cached_rate_limits(app: &Backend) -> CachedRateLimits {
    display_rate_limits(app, false)
}

fn display_rate_limits(app: &Backend, fresh_codex: bool) -> CachedRateLimits {
    let ctx = app.ctx();
    let selected = selected_providers(&ctx.settings.lock().unwrap());
    let cache = ctx.rate_limits.lock().unwrap();
    let snapshots = selected
        .into_iter()
        .map(|provider| {
            let mut snapshot = cache
                .snapshots
                .get(&provider)
                .map(|(snapshot, _)| snapshot.clone());
            if provider == RateLimitProvider::Codex {
                snapshot = app.0.codex_cache.for_display(
                    &codex_usage::codex_home(),
                    vibe_core::rate_limit::now_epoch(),
                    snapshot,
                    fresh_codex,
                );
            }
            snapshot.unwrap_or_else(|| ProviderRateLimit::empty(provider, RateLimitStatus::NoData))
        })
        .collect();
    CachedRateLimits {
        snapshots,
        refreshing: cache.refreshing,
        // Busy with no providers means the startup proxy wait to the host.
        // If the user closed the last outstanding card, only its dispatched
        // group is finishing; the other enabled cards must not start spinning.
        providers: if cache.refreshing_providers.is_empty() {
            cache.active_group.clone()
        } else {
            cache.refreshing_providers.clone()
        },
        scope: cache.refresh_scope,
    }
}

/// A newly enabled card or changed credential is read even if the panel is
/// hidden. While startup waits for a proxy, return the current cards at once.
pub async fn after_settings_change(
    app: &Backend,
    scope: Option<RateLimitProvider>,
) -> Vec<ProviderRateLimit> {
    if !app.ctx().launch_network_ready() {
        app.refresh_quotas_after_change(scope);
        return cached_rate_limits(app).snapshots;
    }
    // Turning a card off dropped its snapshot. A concurrent read after it
    // was enabled can satisfy it; a credential/region change stays forced.
    read_after_change(app, scope.is_none(), scope).await
}

#[cfg(test)]
mod tests {
    use super::*;

    /// The three egress pauses keep a card's numbers, as macOS keeps them
    /// (`EgressCheck` pauses read as absent, then `markLiveFailure`): nothing is
    /// sent, the card names the pause, and the next refresh checks again.
    #[test]
    fn an_egress_pause_keeps_the_numbers_and_is_checked_again() {
        use vibe_core::{EgressRegion, RateLimitWindow};
        let mut shown = ProviderRateLimit::empty(RateLimitProvider::ClaudeCode, RateLimitStatus::Ok);
        shown.five_hour = Some(RateLimitWindow { utilization: 70.0, resets_at: None, window_duration: None });
        shown.data_as_of = Some(100.0);
        for pause in [
            RateLimitLiveFailure::EgressRegionUnsupported { region: EgressRegion::CN },
            RateLimitLiveFailure::EgressUnconfirmed,
            RateLimitLiveFailure::ProxyNotDetected,
        ] {
            let kept = claude_usage::after_live_failure(pause, claude_usage::LocalRecord::default(), None, Some(&shown), 200.0);
            assert_eq!(kept.status, RateLimitStatus::Ok);
            assert_eq!(kept.five_hour.as_ref().unwrap().utilization, 70.0);
            assert_eq!(kept.live_failure, Some(pause));
            assert!(recheck_egress(&kept));
        }
    }

    #[test]
    fn egress_pauses_are_reread_at_the_next_refresh_whatever_their_status() {
        use RateLimitLiveFailure::{EgressUnconfirmed, ProxyUnsupported};
        let snapshot =
            |provider, status, reason| ProviderRateLimit::failed(provider, status, None, reason);
        assert!(recheck_egress(&snapshot(
            RateLimitProvider::ClaudeCode,
            RateLimitStatus::Ok,
            EgressUnconfirmed
        )));
        assert!(recheck_egress(&snapshot(
            RateLimitProvider::Antigravity,
            RateLimitStatus::NoData,
            EgressUnconfirmed
        )));
        assert!(recheck_egress(&snapshot(
            RateLimitProvider::Grok,
            RateLimitStatus::Ok,
            EgressUnconfirmed
        )));
        assert!(!recheck_egress(&snapshot(
            RateLimitProvider::Antigravity,
            RateLimitStatus::NoData,
            ProxyUnsupported
        )));
        // Claude's own pause for a SOCKS proxy, read again as before it was named.
        assert!(recheck_egress(&snapshot(
            RateLimitProvider::ClaudeCode,
            RateLimitStatus::NoData,
            ProxyUnsupported
        )));
    }

    #[tokio::test(start_paused = true)]
    async fn every_product_is_reread_after_the_same_minute_and_a_click_does_not_wait() {
        use RateLimitProvider::*;
        for provider in [Codex, ClaudeCode, Cursor, KimiCode, ZCode, Grok, OpenCodeGo, Antigravity] {
            let mut cache = RateLimitCache::default();
            assert!(needs_refresh(&cache, provider, false), "{provider:?} was never read");
            let row = ProviderRateLimit::empty(provider, RateLimitStatus::Ok);
            cache.store(row, cache.generation());
            tokio::time::advance(Duration::from_secs(60)).await;
            assert!(!needs_refresh(&cache, provider, false), "{provider:?} within the minute");
            assert!(needs_refresh(&cache, provider, true), "{provider:?} clicked");
            tokio::time::advance(Duration::from_secs(1)).await;
            assert!(needs_refresh(&cache, provider, false), "{provider:?} after it");
        }
    }

    /// The whole CLI call failed: without a route the card pauses and keeps
    /// its numbers; any other failure shows as before.
    #[test]
    fn a_call_without_a_route_keeps_the_numbers_other_failures_do_not() {
        use quota_cli::FetchError;
        use vibe_core::RateLimitMeter;
        let mut shown = ProviderRateLimit::empty(RateLimitProvider::KimiCode, RateLimitStatus::Ok);
        shown.meters = vec![RateLimitMeter {
            id: "weekly".into(),
            label: "7d".into(),
            utilization: 40.0,
            resets_at: None,
            window_duration: None,
            breakdown: Vec::new(),
        }];
        let after = |error, shown| after_call_failure(error, RateLimitProvider::KimiCode, shown, 200.0);
        let paused = Some(RateLimitLiveFailure::ProxyUnresolved);
        let kept = after(FetchError::ProxyUnresolved, Some(&shown));
        assert_eq!((kept.status.clone(), kept.live_failure), (RateLimitStatus::Ok, paused));
        assert_eq!(kept.meters, shown.meters);
        // Read again at the normal interval, not sooner than before it was named.
        assert!(!recheck_egress(&kept));
        let empty = after(FetchError::ProxyUnresolved, None);
        assert_eq!((empty.status, empty.live_failure), (RateLimitStatus::NoData, paused));
        for error in [FetchError::Timeout, FetchError::ProcessFailure, FetchError::RuntimeUnavailable] {
            let failed = after(error, Some(&shown));
            assert_eq!((failed.status, failed.live_failure), (RateLimitStatus::RetryableError, Some(error.live_failure())));
            assert!(failed.meters.is_empty());
        }
    }
}
