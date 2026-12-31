use super::*;
use crate::commands::{self, Setting};
use crate::services::{
    cursor_login::{LoginState, LoginStatus},
    device_link,
    sync_history::SyncOutcome,
};
use crate::{Host, Options};
use std::sync::{
    atomic::{AtomicBool, AtomicU64, Ordering},
    Arc, Mutex,
};
use tempfile::TempDir;
use tokio::sync::Notify;
use vibe_core::{
    config::{ConfigManager, VibeUsageConfig},
    RateLimitStatus,
};
use RateLimitProvider::{Cursor, Grok};

#[derive(Clone, Debug, PartialEq)]
enum Call {
    Proxy,
    Usage(UsageQuery),
    Activity(UsageQuery, ActivityFilters),
    Quotas(Vec<RateLimitProvider>),
    Sync,
    Update(UpdateChannel),
    Support,
    Diagnostics,
}

#[derive(Default)]
struct Fake {
    calls: Mutex<Vec<Call>>,
    wall_ms: AtomicU64,
    hold_quotas: AtomicBool,
    claude_user_refresh: AtomicBool,
    slow_quota: Mutex<Option<RateLimitProvider>>,
    fail_quota: Mutex<Option<RateLimitProvider>>,
    finish_quotas: Notify,
    proxy: Notify,
    success: AtomicBool,
    sync_paused: AtomicBool,
    hold_sync: AtomicBool,
    finish_sync: Notify,
    fail_query: Mutex<Option<UsageQuery>>,
    fail_activity: AtomicBool,
    hold_query: Mutex<Option<UsageQuery>>,
    finish_read: Notify,
    hold_update: AtomicBool,
    finish_update: Notify,
    update_offer: Mutex<Option<UpdateInfo>>,
}

impl Fake {
    fn record(&self, call: Call) {
        self.calls.lock().unwrap().push(call);
    }
    fn take(&self) -> Vec<Call> {
        std::mem::take(&mut *self.calls.lock().unwrap())
    }
}

#[async_trait]
impl Network for Fake {
    fn now_ms(&self) -> u64 {
        self.wall_ms.load(Ordering::SeqCst)
    }
    async fn proxy_ready(&self, _: &Backend) {
        self.record(Call::Proxy);
        self.proxy.notified().await;
    }
    async fn usage(
        &self,
        _: &Backend,
        _: &str,
        _: &str,
        query: &UsageQuery,
        filters: Option<&ActivityFilters>,
    ) -> Result<Value, String> {
        self.record(match filters {
            Some(filters) => Call::Activity(query.clone(), filters.clone()),
            None => Call::Usage(query.clone()),
        });
        if self.hold_query.lock().unwrap().as_ref() == Some(query) {
            self.finish_read.notified().await;
        }
        if filters.is_none() && self.fail_query.lock().unwrap().as_ref() == Some(query) {
            return Err("fixture".into());
        }
        if filters.is_some() && self.fail_activity.load(Ordering::SeqCst) {
            return Err("activity fixture".into());
        }
        if filters.is_some() {
            let sample: Value = serde_json::from_str(include_str!(
                "../../../../native/contract/events/activity-updated.json"
            ))
            .unwrap();
            return Ok(sample["payload"]["data"].clone());
        }
        Ok(serde_json::json!({"buckets":[]}))
    }
    async fn quotas(
        &self,
        _: &Backend,
        due: &[RateLimitProvider],
        round: Round,
    ) -> Vec<ProviderRateLimit> {
        self.record(Call::Quotas(due.to_vec()));
        if due == [RateLimitProvider::ClaudeCode] {
            self.claude_user_refresh.store(round.manual, Ordering::SeqCst);
        }
        let slow = *self.slow_quota.lock().unwrap();
        if self.hold_quotas.load(Ordering::SeqCst) && slow.is_none_or(|p| due.contains(&p)) {
            self.finish_quotas.notified().await;
        }
        // As `read_group` answers for a CLI run that failed.
        if self.fail_quota.lock().unwrap().is_some_and(|p| due.contains(&p)) {
            return due.iter().map(|p| ProviderRateLimit::empty(*p, RateLimitStatus::RetryableError)).collect();
        }
        due
            .iter()
            .map(|p| {
                let mut row = ProviderRateLimit::empty(*p, RateLimitStatus::Ok);
                row.five_hour = Some(vibe_core::RateLimitWindow {
                    utilization: 23.0,
                    resets_at: None,
                    window_duration: None,
                });
                row
            })
            .collect()
    }
    async fn sync(&self, _: &Backend) -> sync_engine::CliRun {
        self.record(Call::Sync);
        if self.hold_sync.load(Ordering::SeqCst) {
            self.finish_sync.notified().await;
        }
        let success = self.success.load(Ordering::SeqCst);
        sync_engine::CliRun {
            message: if success {
                Ok("ok".into())
            } else {
                Err("fixture".into())
            },
            outcome: if success {
                SyncOutcome::Success
            } else {
                SyncOutcome::Failed
            },
            reason: None,
            cli_fallback: None,
            paused: self.sync_paused.load(Ordering::SeqCst),
        }
    }
    async fn update(
        &self,
        _: &Backend,
        channel: UpdateChannel,
    ) -> Result<Option<UpdateInfo>, String> {
        self.record(Call::Update(channel));
        let offer = self.update_offer.lock().unwrap().clone();
        if self.hold_update.load(Ordering::SeqCst) {
            self.finish_update.notified().await;
        }
        Ok(offer)
    }
    fn cursor_support(&self, _: &Backend) {
        self.record(Call::Support);
    }
    async fn diagnostics(&self, _: &Backend) -> String {
        self.record(Call::Diagnostics);
        "synthetic report".into()
    }
}

#[derive(Default)]
struct TestHost {
    quota_events: Mutex<Vec<Value>>,
    update_events: Mutex<Vec<String>>,
    dashboard_events: Mutex<Vec<(String, Value)>>,
    link_events: Mutex<Vec<Value>>,
}
impl Host for TestHost {
    fn event(&self, name: &str, value: Value) {
        if name == "device-link" {
            self.link_events.lock().unwrap().push(value.clone());
        }
        if matches!(name, "update-available" | "update-cleared") {
            self.update_events.lock().unwrap().push(name.to_string());
        }
        if matches!(
            name,
            "usage-updated" | "usage-error" | "activity-updated" | "shortcut-ready"
        ) {
            self.dashboard_events
                .lock()
                .unwrap()
                .push((name.into(), value));
        }
    }
    fn rate_limits_updated(&self, payload: Value) {
        self.quota_events.lock().unwrap().push(payload);
    }
    fn request_exit(&self) {}
}

struct Fixture {
    dir: TempDir,
    app: Backend,
    net: Arc<Fake>,
    host: Arc<TestHost>,
}

impl Fixture {
    fn options(dir: &TempDir, autostart: bool, classic: bool) -> Options {
        Options {
            roaming_config: dir.path().join("roaming"),
            local_data: dir.path().join("local"),
            resources: dir.path().join("resources"),
            version: "1.0".into(),
            app_build: None,
            app_commit: None,
            autostart,
            classic,
        }
    }

    fn new(autostart: bool, linked: bool, selected: Vec<RateLimitProvider>) -> Self {
        Self::with_retirement(autostart, linked, selected, false, |_| {})
    }

    fn with_retirement(
        autostart: bool,
        linked: bool,
        selected: Vec<RateLimitProvider>,
        classic: bool,
        retire_legacy: impl FnOnce(&Backend) + Send + 'static,
    ) -> Self {
        let dir = tempfile::tempdir().unwrap();
        let config = ConfigManager::with_dir(dir.path().join("cli"), false);
        if linked {
            config
                .save(&VibeUsageConfig {
                    api_url: Some("https://example.invalid".into()),
                    api_key: Some("fixture".into()),
                    ..Default::default()
                })
                .unwrap();
        }
        let options = Self::options(&dir, autostart, classic);
        let net = Arc::new(Fake::default());
        let host = Arc::new(TestHost::default());
        let app = Backend::initialize_with(
            options,
            host.clone(),
            config,
            net.clone(),
            |app| {
                assert_eq!(app.ctx().launch_network_ready(), !autostart);
                app.ctx()
                    .settings
                    .lock()
                    .unwrap()
                    .set_quota_selection(selected);
            },
            retire_legacy,
        );
        Self {
            dir,
            app,
            net,
            host,
        }
    }
    fn reload(&self) -> crate::state::AppCtx {
        crate::state::AppCtx::new(self.dir.path().join("roaming"))
    }

    fn restart(&self, previous: &Backend) -> Backend {
        drop(previous.0.tasks.lock().unwrap().take());
        let app = Backend::new(
            Self::options(&self.dir, false, previous.options().classic),
            self.host.clone(),
            ConfigManager::with_dir(self.dir.path().join("cli"), false),
            self.net.clone(),
        );
        app.start_network();
        app
    }

    /// The panel opens and its reads finish.
    async fn open(&self) {
        self.app.panel_opened(today(), Default::default());
        settle().await;
    }

    fn quota_calls(&self) -> Vec<Vec<RateLimitProvider>> {
        self.net
            .take()
            .into_iter()
            .filter_map(|c| match c {
                Call::Quotas(due) => Some(due),
                _ => None,
            })
            .collect()
    }

    async fn advance(&self, seconds: u64) {
        self.net.wall_ms.fetch_add(seconds * 1000, Ordering::SeqCst);
        tokio::time::advance(Duration::from_secs(seconds)).await;
        settle().await;
    }
}

async fn settle() {
    // All fake operations complete on this runtime, apart from the explicit proxy wait.
    for _ in 0..8 {
        tokio::task::yield_now().await;
    }
}

/// The period both styles start on (24H): the start-up read is the one the panel opens with.
fn start() -> UsageQuery {
    UsageQuery::Days { days: 1 }
}

fn today() -> UsageQuery {
    use chrono::{Local, SecondsFormat, TimeZone};
    let midnight = Local
        .timestamp_opt(0, 0)
        .unwrap()
        .date_naive()
        .and_hms_opt(0, 0, 0)
        .unwrap();
    UsageQuery::From {
        from_iso: Local
            .from_local_datetime(&midnight)
            .earliest()
            .unwrap()
            .to_utc()
            .to_rfc3339_opts(SecondsFormat::Millis, true),
    }
}

#[test]
fn usage_error_matches_the_host_fixture() {
    let sample: Value = serde_json::from_str(include_str!(
        "../../../../native/contract/events/usage-error.json"
    ))
    .unwrap();
    let failure = UsageError {
        query: UsageQuery::Days { days: 1 },
        error: "未配置".into(),
    };
    assert_eq!(serde_json::to_value(failure).unwrap(), sample["payload"]);
}

#[tokio::test(start_paused = true)]
async fn switching_away_from_an_open_still_delivers_both_completed_reads_to_the_host() {
    let f = Fixture::new(false, true, vec![]);
    settle().await;
    let week = UsageQuery::Days { days: 7 };
    *f.net.hold_query.lock().unwrap() = Some(week.clone());
    f.app
        .panel_opened_for_host(week.clone(), Default::default(), Some(42), false);
    settle().await;
    f.app
        .select_period(start(), Default::default())
        .await
        .unwrap();
    f.host.dashboard_events.lock().unwrap().clear();
    f.net.take();
    f.net.finish_read.notify_waiters();
    settle().await;
    let query = serde_json::to_value(&week).unwrap();
    let events = f.host.dashboard_events.lock().unwrap();
    for part in ["usage", "activity"] {
        assert!(events.iter().any(|(name, e)| name == "shortcut-ready"
            && e["context"] == 42
            && e[part]["query"] == query));
    }
    // The open's normal prefetch reuses the just-finished week.
    let calls = f.net.take();
    assert_eq!(calls.len(), 6);
    for query in [today(), UsageQuery::Days { days: 30 }, UsageQuery::Days { days: 90 }] {
        assert!(calls.contains(&Call::Usage(query.clone())));
        assert!(calls.contains(&Call::Activity(query, Default::default())));
    }
}

#[tokio::test(start_paused = true)]
async fn prefetched_shortcut_is_delivered_before_selection_and_only_new_usage_crosses_again() {
    let f = Fixture::new(false, true, vec![]);
    settle().await;
    f.net.take();
    f.app
        .panel_opened_for_host(start(), Default::default(), Some(42), false);
    settle().await;
    assert_eq!(f.net.take().len(), 8);
    let thirty = UsageQuery::Days { days: 30 };
    let id = {
        let events = f.host.dashboard_events.lock().unwrap();
        let shortcuts: Vec<_> = events
            .iter()
            .filter(|(name, _)| name == "shortcut-ready")
            .collect();
        assert_eq!(shortcuts.len(), 8);
        assert!(shortcuts.iter().all(|(_, e)| e["context"] == 42));
        let q = serde_json::to_value(&thirty).unwrap();
        assert!(shortcuts.iter().any(|(_, e)| e["activity"]["query"] == q));
        shortcuts
            .iter()
            .find(|(_, e)| e["usage"]["query"] == q)
            .unwrap()
            .1["usage"]["data"]["desktopReadId"]
            .as_u64()
            .unwrap()
    };
    f.host.dashboard_events.lock().unwrap().clear();
    let select = || {
        f.app
            .select_period_for_host(thirty.clone(), Default::default(), Some(id), Some(42), false)
    };
    assert_eq!(select().await.unwrap(), Value::Null);
    assert!(f.net.take().is_empty());
    assert!(!f
        .host
        .dashboard_events
        .lock()
        .unwrap()
        .iter()
        .any(|(name, _)| name == "usage-updated"));

    f.advance(61).await;
    let updated = select().await.unwrap();
    assert!(updated["desktopReadId"].as_u64().unwrap() > id);
    assert_eq!(f.net.take().len(), 2);
    let events = f.host.dashboard_events.lock().unwrap();
    for event in ["usage-updated", "activity-updated"] {
        assert!(events
            .iter()
            .any(|(name, payload)| name == event && payload["context"] == 42));
    }
}

#[tokio::test(start_paused = true)]
async fn prefetch_shares_both_legs_with_the_foreground_and_keys_only_activity_by_filters() {
    let f = Fixture::new(false, true, vec![]);
    settle().await;
    f.net.take();
    let seven = UsageQuery::Days { days: 7 };
    *f.net.hold_query.lock().unwrap() = Some(seven.clone());
    f.app.panel_opened(start(), Default::default());
    settle().await;
    let calls = f.net.take();
    for query in std::iter::once(today()).chain([7, 30, 90].map(|days| UsageQuery::Days { days })) {
        assert!(calls.contains(&Call::Usage(query.clone())));
        assert!(calls.contains(&Call::Activity(query, Default::default())));
    }
    assert_eq!(calls.len(), 8);
    let read = tokio::spawn({
        let app = f.app.clone();
        let seven = seven.clone();
        async move { app.select_period(seven, Default::default()).await }
    });
    settle().await;
    assert!(!read.is_finished());
    assert!(f.net.take().is_empty());
    f.net.finish_read.notify_waiters();
    read.await.unwrap().unwrap();
    *f.net.hold_query.lock().unwrap() = None;
    for (sources, hostnames) in [
        (vec!["codex"], vec![]),
        (vec!["codex"], vec!["机器 A", "B"]),
    ] {
        let filters: ActivityFilters = serde_json::from_value(serde_json::json!({
            "sources": sources, "hostnames": hostnames
        }))
        .unwrap();
        f.app.change_filters(seven.clone(), filters.clone());
        settle().await;
        assert_eq!(
            f.net.take(),
            [Call::Activity(seven.clone(), filters.clone())]
        );
        f.advance(61).await;
        // Selecting a different model only changes the locally applied bucket filter.
        f.app.change_filters(seven.clone(), filters);
        settle().await;
        assert!(f.net.take().is_empty());
    }
}

#[tokio::test(start_paused = true)]
async fn failed_open_keeps_usage_and_debounces_without_prefetch_until_healthy() {
    let f = Fixture::new(false, true, vec![]);
    settle().await;
    f.net.take();
    f.advance(61).await;
    *f.net.fail_query.lock().unwrap() = Some(start());
    f.app.panel_opened(start(), Default::default());
    settle().await;
    assert_eq!(
        f.net.take(),
        [
            Call::Usage(start()),
            Call::Activity(start(), Default::default())
        ]
    );
    assert!(f.app.cached_usage().is_some());
    *f.net.fail_query.lock().unwrap() = None;
    f.advance(59).await;
    f.app.panel_opened(start(), Default::default());
    settle().await;
    assert!(f.net.take().is_empty());
    f.advance(2).await;
    f.app.panel_opened(start(), Default::default());
    settle().await;
    assert_eq!(f.net.take().len(), 10);
}

#[tokio::test(start_paused = true)]
async fn activity_failure_preserves_current_usage_and_prefetches_shortcuts() {
    let f = Fixture::new(false, true, vec![]);
    settle().await;
    f.net.take();
    f.advance(61).await;
    f.net.fail_activity.store(true, Ordering::SeqCst);
    f.app.panel_opened(start(), Default::default());
    settle().await;
    let calls = f.net.take();
    assert_eq!(calls.len(), 10);
    let shortcuts = [7, 30, 90].map(|days| UsageQuery::Days { days });
    for query in [start(), today()].into_iter().chain(shortcuts) {
        assert!(calls.contains(&Call::Usage(query.clone())));
        assert!(calls.contains(&Call::Activity(query, Default::default())));
    }
    assert_eq!(f.app.cached_usage().unwrap().query, start());
    let events = f.host.dashboard_events.lock().unwrap();
    let (_, activity) = events
        .iter()
        .rev()
        .find(|(name, _)| name == "activity-updated")
        .unwrap();
    assert!(activity["data"].is_null());
}

#[tokio::test(start_paused = true)]
async fn successful_sync_refreshes_other_activity_filters_only_when_reselected() {
    let f = Fixture::new(false, true, vec![]);
    settle().await;
    f.net.take();
    let filters = ActivityFilters {
        sources: ["codex".into()].into(),
        ..Default::default()
    };
    f.app.change_filters(start(), filters.clone());
    settle().await;
    assert_eq!(f.net.take(), [Call::Activity(start(), filters.clone())]);

    f.net.success.store(true, Ordering::SeqCst);
    commands::trigger_sync(f.app.clone());
    settle().await;
    assert_eq!(
        f.net.take(),
        [
            Call::Sync,
            Call::Usage(start()),
            Call::Activity(start(), filters.clone())
        ]
    );

    f.app.change_filters(start(), Default::default());
    settle().await;
    assert_eq!(f.net.take(), [Call::Activity(start(), Default::default())]);
    f.app.change_filters(start(), filters);
    settle().await;
    assert!(f.net.take().is_empty());
}

#[tokio::test(start_paused = true)]
async fn a_sync_after_the_cli_linked_another_account_drops_the_previous_filters() {
    let f = Fixture::new(false, true, vec![]);
    settle().await;
    f.app.change_filters(
        start(),
        ActivityFilters {
            sources: ["codex".into()].into(),
            hostnames: ["old-pc".into()].into(),
        },
    );
    settle().await;
    f.net.take();

    let config = &f.app.ctx().config;
    let mut linked = config.load().unwrap();
    linked.api_key = Some("new-fixture-key".into());
    config.save(&linked).unwrap();
    f.net.success.store(true, Ordering::SeqCst);
    commands::trigger_sync(f.app.clone());
    settle().await;
    let expected = [
        Call::Sync,
        Call::Usage(start()),
        Call::Activity(start(), Default::default()),
    ];
    assert_eq!(f.net.take(), expected);

    // The panel then takes the account up, on the same period without filters: no further request.
    let app = f.app.clone();
    tokio::spawn(async move { app.select_period(start(), Default::default()).await });
    settle().await;
    assert!(f.net.take().is_empty());
}

#[tokio::test(start_paused = true)]
async fn custom_open_caps_extra_reads_and_reuses_other_shortcuts_for_five_minutes() {
    let f = Fixture::new(false, true, vec![]);
    settle().await;
    f.net.take();
    f.advance(301).await;
    let custom = UsageQuery::Custom {
        from_iso: "2026-11-01T04:00:00.000Z".into(),
        to_iso: "2026-11-02T04:59:59.999Z".into(),
        tz: "America/New_York".into(),
    };
    let open = || f.app.panel_opened(custom.clone(), Default::default());
    open();
    settle().await;
    let first = f.net.take();
    assert_eq!(first.len(), 10);
    assert_eq!(
        first[..2],
        [
            Call::Usage(custom.clone()),
            Call::Activity(custom.clone(), Default::default())
        ]
    );
    let ninety = UsageQuery::Days { days: 90 };
    assert!(!first.contains(&Call::Usage(ninety.clone())));
    f.advance(61).await;
    open();
    settle().await;
    assert_eq!(
        f.net.take(),
        [
            Call::Usage(custom.clone()),
            Call::Activity(custom.clone(), Default::default()),
            Call::Usage(ninety.clone()),
            Call::Activity(ninety, Default::default())
        ]
    );
    f.advance(238).await;
    open();
    settle().await;
    assert_eq!(f.net.take().len(), 2);
    f.advance(61).await;
    open();
    settle().await;
    assert_eq!(f.net.take().len(), 10);
}

#[tokio::test(start_paused = true)]
async fn replacing_account_server_or_unlinking_drops_late_answers_and_queued_prefetch() {
    for change in ["key", "server", "unlink"] {
        let f = Fixture::new(false, true, vec![]);
        settle().await;
        f.net.take();
        f.advance(61).await;
        *f.net.hold_query.lock().unwrap() = Some(today());
        f.app.panel_opened(today(), Default::default());
        settle().await;
        assert_eq!(f.net.take().len(), 2);
        f.host.dashboard_events.lock().unwrap().clear();
        let config = &f.app.ctx().config;
        if change == "unlink" {
            commands::reset_config(f.app.clone()).unwrap();
        } else {
            let mut linked = config.load().unwrap();
            if change == "key" {
                linked.api_key = Some("new-fixture-key".into());
            } else {
                linked.api_url = Some("https://other.invalid".into());
            }
            config.save(&linked).unwrap();
        }
        f.net.finish_read.notify_waiters();
        settle().await;
        assert!(f.host.dashboard_events.lock().unwrap().is_empty());
        assert!(f.app.cached_usage().is_none());
        assert!(f.net.take().is_empty());
        if change == "unlink" {
            f.app.panel_opened(today(), Default::default());
            settle().await;
            assert!(f.net.take().is_empty());
        }
    }
}

#[tokio::test(start_paused = true)]
async fn linked_panel_preload_about_and_history_do_not_read_even_after_cache_expiry() {
    let f = Fixture::new(false, true, vec![]);
    settle().await;
    f.net.take();
    f.advance(301).await;
    f.app.cached_usage();
    commands::get_cached_rate_limits(f.app.clone());
    commands::get_app_status(f.app.clone());
    commands::get_settings(f.app.clone());
    commands::get_update_info(f.app.clone());
    commands::get_sync_history(f.app.clone());
    settle().await;
    assert!(f.net.take().is_empty());
}

#[tokio::test(start_paused = true)]
async fn midnight_invalidates_today_and_rolling_day_inside_both_cache_intervals() {
    use chrono::{Local, NaiveDate, SecondsFormat, TimeZone};
    let f = Fixture::new(false, true, vec![]);
    settle().await;
    let day = NaiveDate::from_ymd_opt(2026, 11, 28).unwrap();
    let midnight = Local
        .from_local_datetime(&day.and_hms_opt(0, 0, 0).unwrap())
        .earliest()
        .unwrap();
    let next = Local
        .from_local_datetime(&day.succ_opt().unwrap().and_hms_opt(0, 0, 0).unwrap())
        .earliest()
        .unwrap();
    f.net
        .wall_ms
        .store((next.timestamp_millis() - 1000) as u64, Ordering::SeqCst);
    let from = |start: chrono::DateTime<Local>| UsageQuery::From {
        from_iso: start.to_utc().to_rfc3339_opts(SecondsFormat::Millis, true),
    };
    f.app.panel_opened(from(midnight), Default::default());
    settle().await;
    f.net.take();
    f.advance(2).await;
    assert!(f.app.cached_usage().is_none());
    f.app.panel_opened(from(next), Default::default());
    settle().await;
    let calls = f.net.take();
    assert_eq!(calls.len(), 4);
    for q in [from(next), UsageQuery::Days { days: 1 }] {
        assert!(calls.contains(&Call::Usage(q.clone())));
        assert!(calls.contains(&Call::Activity(q, Default::default())));
    }
}

#[tokio::test(start_paused = true)]
async fn completed_codex_quota_is_visible_while_the_reader_still_owes_claude() {
    use RateLimitProvider::{ClaudeCode, Codex};
    let f = Fixture::new(false, false, vec![Codex, ClaudeCode]);
    f.net.hold_quotas.store(true, Ordering::SeqCst);
    *f.net.slow_quota.lock().unwrap() = Some(ClaudeCode);
    f.open().await;

    let current = serde_json::to_value(commands::get_cached_rate_limits(f.app.clone())).unwrap();
    assert_eq!(f.host.quota_events.lock().unwrap().last(), Some(&current));
    assert_eq!(current["refreshing"], true);
    assert_eq!(current["providers"], serde_json::json!(["claudeCode"]));
    assert!(current["snapshots"][1].get("fiveHour").is_none());
    assert_eq!(current["snapshots"][0]["fiveHour"]["utilization"], 23.0);

    // An early publication must not make the next panel open refresh Codex early.
    f.advance(65).await;
    f.net.hold_quotas.store(false, Ordering::SeqCst);
    f.net.finish_quotas.notify_one();
    settle().await;
    let events = f.host.quota_events.lock().unwrap().clone();
    let finished = events.last().unwrap();
    assert_eq!(finished["refreshing"], false);
    assert_eq!(finished["snapshots"][1]["fiveHour"]["utilization"], 23.0);
    f.net.take();
    commands::get_rate_limits(f.app.clone(), false, None).await;
    assert!(f.net.take().is_empty());
}

/// Antigravity takes 4 to 20 s: the other CLI products are read before it, in
/// a run of their own, and are done on the panel while it is still being read.
#[tokio::test(start_paused = true)]
async fn antigravity_is_read_last_and_alone_and_the_others_do_not_wait_for_it() {
    use RateLimitProvider::{Antigravity, KimiCode};
    for first_run_fails in [false, true] {
        let f = Fixture::new(false, false, vec![Antigravity, KimiCode, Grok]);
        f.net.hold_quotas.store(true, Ordering::SeqCst);
        *f.net.slow_quota.lock().unwrap() = Some(Antigravity);
        *f.net.fail_quota.lock().unwrap() = first_run_fails.then_some(KimiCode);
        let kinds = |event: &Value| {
            event["snapshots"].as_array().unwrap().iter()
                .map(|row| row["status"]["kind"].as_str().unwrap().to_string()).collect::<Vec<_>>()
        };
        let others = if first_run_fails { "retryableError" } else { "ok" };
        f.open().await;
        assert_eq!(f.quota_calls(), [vec![KimiCode, Grok], vec![Antigravity]]);
        let during = f.host.quota_events.lock().unwrap().last().unwrap().clone();
        assert_eq!(during["refreshing"], true);
        assert_eq!(during["providers"], serde_json::json!(["antigravity"]));
        assert_eq!(kinds(&during), ["noData", others, others]);
        f.net.finish_quotas.notify_one();
        settle().await;
        let after = f.host.quota_events.lock().unwrap().last().unwrap().clone();
        assert_eq!(after["refreshing"], false);
        assert_eq!(kinds(&after), ["ok", others, others]);
    }
    // Only one of the two due: one run.
    let f = Fixture::new(false, false, vec![Antigravity, KimiCode]);
    commands::refresh_quota(f.app.clone(), KimiCode).await;
    assert_eq!(f.quota_calls(), [[KimiCode]]);
    f.open().await;
    assert_eq!(f.quota_calls(), [[Antigravity]]);
    f.advance(31).await;
    commands::refresh_quota(f.app.clone(), Antigravity).await;
    f.net.take();
    f.advance(30).await;
    f.open().await;
    assert_eq!(f.quota_calls(), [[KimiCode]]);
}

/// The readers are told whether the user asked for this read: Claude Code is
/// left alone for a while after some answers, but not then (`claude_usage`).
#[tokio::test(start_paused = true)]
async fn only_a_user_refresh_can_bypass_claudes_wait() {
    use RateLimitProvider::ClaudeCode;
    let f = Fixture::new(false, false, vec![ClaudeCode, Grok]);
    let manual = || f.net.claude_user_refresh.load(Ordering::SeqCst);
    commands::refresh_quota(f.app.clone(), ClaudeCode).await;
    assert!(manual());
    f.advance(65).await;
    commands::get_rate_limits(f.app.clone(), false, None).await;
    assert!(!manual(), "the panel opened");
    commands::get_rate_limits(f.app.clone(), true, None).await;
    assert!(manual());
    f.net.take();
    commands::refresh_quota(f.app.clone(), Grok).await;
    assert_eq!(f.net.take(), [Call::Quotas(vec![Grok])]);

    // Classic retries other than Codex still reread every card.
    for target in [ClaudeCode, Grok] {
        commands::get_rate_limits(f.app.clone(), true, Some(target)).await;
        assert_eq!(f.net.take(), [Call::Quotas(vec![ClaudeCode]), Call::Quotas(vec![Grok])]);
        assert_eq!(manual(), target == ClaudeCode, "classic retry of {target:?}");
    }
}

#[tokio::test(start_paused = true)]
async fn closing_claude_drops_the_wait_and_reopening_discards_the_old_read() {
    use RateLimitProvider::ClaudeCode;
    let f = Fixture::new(false, false, vec![ClaudeCode]);
    settle().await;
    f.app.ctx().save_settings();
    let file = f.app.options().local_data.join("claude-wait-until.json");
    std::fs::create_dir_all(file.parent().unwrap()).unwrap();
    let until = f.net.now_ms() + 900_000;
    std::fs::write(&file, until.to_string()).unwrap();
    let app = f.restart(&f.app);
    settle().await;
    assert!(file.exists());
    f.net.take();

    f.net.hold_quotas.store(true, Ordering::SeqCst);
    let read = tokio::spawn(commands::refresh_quota(app.clone(), ClaudeCode));
    settle().await;
    assert_eq!(f.net.take(), [Call::Quotas(vec![ClaudeCode])]);
    commands::set_quota_product_selected(app.clone(), ClaudeCode, false).await.unwrap();
    assert!(!file.exists());
    let reopen = tokio::spawn(commands::set_quota_product_selected(app, ClaudeCode, true));
    settle().await;
    assert!(f.net.take().is_empty());
    f.net.hold_quotas.store(false, Ordering::SeqCst);
    f.net.finish_quotas.notify_one();
    assert!(read.await.unwrap()[0].five_hour.is_none());
    assert!(reopen.await.unwrap().unwrap()[0].five_hour.is_some());
    assert_eq!(f.net.take(), [Call::Quotas(vec![ClaudeCode])]);
    assert!(!f.net.claude_user_refresh.load(Ordering::SeqCst));
    assert!(!file.exists());
}

#[tokio::test(start_paused = true)]
async fn closing_cursor_while_codex_is_reading_omits_it_from_the_cli_batch() {
    use RateLimitProvider::Codex;
    let f = Fixture::new(false, false, vec![Codex, Cursor, Grok]);
    settle().await;
    f.net.take();
    f.net.hold_quotas.store(true, Ordering::SeqCst);
    *f.net.slow_quota.lock().unwrap() = Some(Codex);
    let round = tokio::spawn(commands::get_rate_limits(f.app.clone(), true, None));
    settle().await;
    assert_eq!(f.net.take(), [Call::Quotas(vec![Codex])]);
    let disable = tokio::spawn(commands::set_quota_product_selected(f.app.clone(), Cursor, false));
    settle().await;
    assert!(disable.is_finished());
    let remaining = disable.await.unwrap().unwrap();
    assert_eq!(remaining.iter().map(|row| row.provider).collect::<Vec<_>>(), [Codex, Grok]);
    f.net.finish_quotas.notify_one();
    round.await.unwrap();
    settle().await;
    assert_eq!(f.net.take(), [Call::Quotas(vec![Grok])]);
}

#[tokio::test(start_paused = true)]
async fn enabling_during_a_round_waits_and_reads_only_the_new_card() {
    use RateLimitProvider::Codex;
    let f = Fixture::new(false, false, vec![Codex, Grok]);
    f.net.hold_quotas.store(true, Ordering::SeqCst);
    *f.net.slow_quota.lock().unwrap() = Some(Codex);
    f.open().await;
    assert_eq!(f.quota_calls(), [vec![Codex]]);
    let enable = tokio::spawn(commands::set_quota_product_selected(f.app.clone(), Cursor, true));
    settle().await;
    assert!(f.net.take().is_empty());
    f.net.finish_quotas.notify_one();
    enable.await.unwrap().unwrap();
    assert_eq!(f.net.take(), [Call::Quotas(vec![Grok]), Call::Quotas(vec![Cursor])]);

    f.advance(301).await;
    commands::set_quota_product_selected(f.app.clone(), Cursor, false).await.unwrap();
    settle().await;
    assert!(f.net.take().is_empty());
}

#[tokio::test(start_paused = true)]
async fn reopening_an_in_flight_card_discards_its_old_answer_and_reads_it_once() {
    let f = Fixture::new(false, false, vec![Cursor, Grok]);
    f.open().await;
    f.advance(31).await;
    commands::refresh_quota(f.app.clone(), Grok).await;
    f.net.take();
    f.advance(30).await;
    f.net.hold_quotas.store(true, Ordering::SeqCst);
    let reading = tokio::spawn(commands::get_rate_limits(f.app.clone(), false, None));
    settle().await;
    assert_eq!(f.net.take(), [Call::Quotas(vec![Cursor])]);
    commands::set_quota_product_selected(f.app.clone(), Cursor, false).await.unwrap();
    let cache = serde_json::to_value(commands::get_cached_rate_limits(f.app.clone())).unwrap();
    assert_eq!(cache["refreshing"], true);
    assert_eq!(cache["providers"], serde_json::json!(["cursor"]));
    let reopen = tokio::spawn(commands::set_quota_product_selected(f.app.clone(), Cursor, true));
    settle().await;
    f.net.hold_quotas.store(false, Ordering::SeqCst);
    f.net.finish_quotas.notify_one();
    let first = reading.await.unwrap();
    assert!(first.iter().find(|q| q.provider == Cursor).unwrap().five_hour.is_none());
    let next = reopen.await.unwrap().unwrap();
    assert!(next.iter().find(|q| q.provider == Cursor).unwrap().five_hour.is_some());
    assert_eq!(f.net.take(), [Call::Quotas(vec![Cursor])]);
}

#[tokio::test(start_paused = true)]
async fn refresh_events_name_only_the_products_due_in_this_read() {
    let f = Fixture::new(false, false, vec![Cursor, Grok]);
    f.open().await;
    f.advance(31).await;
    commands::refresh_quota(f.app.clone(), Grok).await;
    settle().await;
    f.host.quota_events.lock().unwrap().clear();
    // Cursor was read a minute ago, Grok's own refresh half a minute ago.
    f.advance(30).await;
    f.net.hold_quotas.store(true, Ordering::SeqCst);
    let read = tokio::spawn(commands::get_rate_limits(f.app.clone(), false, None));
    settle().await;
    let current = serde_json::to_value(commands::get_cached_rate_limits(f.app.clone())).unwrap();
    assert_eq!(current["providers"], serde_json::json!(["cursor"]));
    assert_eq!(current["refreshing"], true);
    f.net.finish_quotas.notify_one();
    read.await.unwrap();
    settle().await;
    let events = f.host.quota_events.lock().unwrap();
    assert_eq!(events.len(), 2);
    assert_eq!(events[0], current);
    assert_eq!(events[0].get("scope"), Some(&Value::Null));
    assert_eq!(events[1].get("scope"), Some(&Value::Null));
    assert_eq!(events[1]["providers"], current["providers"]);
    assert_eq!(events[1]["refreshing"], false);
    assert_eq!(events[1]["snapshots"].as_array().unwrap().len(), 2);
}

#[tokio::test]
async fn initialization_and_task_shutdown_do_not_wait_for_hook_retirement() {
    let (started, ready) = tokio::sync::oneshot::channel();
    let (release, wait) = std::sync::mpsc::channel();
    let (finished, outcome) = tokio::sync::oneshot::channel();
    let f = Fixture::with_retirement(false, false, vec![], false, move |_| {
        started.send(()).unwrap();
        let after_return = wait.recv_timeout(Duration::from_secs(2)).is_ok();
        finished.send(after_return).unwrap();
    });
    ready.await.unwrap();
    let mut tasks = f.app.0.tasks.lock().unwrap().take().unwrap();
    tasks.shutdown().await;
    let _ = release.send(());
    assert!(outcome.await.unwrap());
}

#[tokio::test(start_paused = true)]
async fn autostart_blocks_every_reader_and_manual_sync_but_not_updates() {
    let f = Fixture::new(true, true, vec![Cursor]);
    let app = &f.app;
    assert!(!app.ctx().launch_network_ready());
    commands::trigger_sync(app.clone());
    app.panel_opened(today(), Default::default());
    app.settings_shown();
    commands::update_setting(app.clone(), Setting::ShowCostInTray(false)).unwrap();
    let doctor = tokio::spawn(commands::collect_diagnostics(app.clone()));
    let quota = tokio::spawn(commands::get_rate_limits(app.clone(), false, None));
    let detail = tokio::spawn(commands::refresh_quota(app.clone(), Cursor));
    let usage = tokio::spawn(commands::fetch_usage(app.clone(), today()));
    f.advance(90).await;
    let calls = f.net.take();
    assert!(calls.contains(&Call::Proxy));
    assert_eq!(
        calls.contains(&Call::Update(UpdateChannel::Stable)),
        updater::available()
    );
    assert!(calls
        .iter()
        .all(|c| matches!(c, Call::Proxy | Call::Update(_))));
    assert!(!doctor.is_finished() && !quota.is_finished() && !detail.is_finished() && !usage.is_finished());
    f.net.proxy.notify_one();
    doctor.await.unwrap();
    quota.await.unwrap();
    assert_eq!(detail.await.unwrap()[0].status, RateLimitStatus::Ok);
    usage.await.unwrap().unwrap();
    settle().await;
    let calls = f.net.take();
    assert!(
        calls.contains(&Call::Sync)
            && calls.contains(&Call::Support)
            && calls.contains(&Call::Diagnostics)
    );
    assert_eq!(
        calls.iter().filter(|c| matches!(c, Call::Usage(_))).count(),
        5
    );
    assert_eq!(
        calls
            .iter()
            .filter(|c| matches!(c, Call::Quotas(_)))
            .count(),
        1
    );
}

#[tokio::test(start_paused = true)]
async fn classic_reads_only_selected_usage_at_start_open_selection_and_sync() {
    let f = Fixture::with_retirement(false, true, vec![], true, |_| {});
    let rolling = UsageQuery::Days { days: 1 };
    let week = UsageQuery::Days { days: 7 };
    settle().await;
    let startup: Vec<_> = f.net.take().into_iter()
        .filter(|c| matches!(c, Call::Usage(_) | Call::Activity(..)))
        .collect();
    assert_eq!(startup, [Call::Usage(rolling.clone())]);
    f.advance(61).await;
    f.app.panel_opened_for_host(rolling.clone(), Default::default(), Some(1), true);
    settle().await;
    assert_eq!(f.net.take(), [Call::Usage(rolling)]);
    f.advance(5 * 60).await;
    assert!(f.net.take().is_empty());
    f.app.select_period_for_host(week.clone(), Default::default(), None, Some(1), true)
        .await.unwrap();
    assert_eq!(f.net.take(), [Call::Usage(week.clone())]);
    f.app.change_filters(week.clone(), ActivityFilters {
        sources: ["codex".into()].into(), ..Default::default()
    });
    settle().await;
    assert!(f.net.take().is_empty());
    f.net.success.store(true, Ordering::SeqCst);
    commands::trigger_sync(f.app.clone());
    settle().await;
    assert_eq!(f.net.take(), [Call::Sync, Call::Usage(week)]);
    f.app.panel_opened(today(), Default::default());
    settle().await;
    assert!(f.net.take().contains(&Call::Activity(today(), Default::default())));
}

#[tokio::test(start_paused = true)]
async fn startup_reads_usage_once_and_only_panel_opening_reads_quotas() {
    let f = Fixture::new(false, true, vec![Cursor, Grok]);
    settle().await;
    let mut calls = f.net.take();
    calls.retain(|c| !matches!(c, Call::Update(_)));
    assert_eq!(calls.len(), 3);
    assert!(calls.contains(&Call::Sync) && calls.contains(&Call::Usage(start())));
    f.app.panel_opened(start(), Default::default());
    settle().await;
    let calls = f.net.take();
    assert_eq!(calls.len(), 9);
    assert!(calls.contains(&Call::Quotas(vec![Cursor, Grok])));
    f.advance(61).await;
    assert!(f.net.take().is_empty());
    f.app.panel_opened(start(), Default::default());
    settle().await;
    let calls = f.net.take();
    assert_eq!(calls.len(), 3);
    assert!(calls.contains(&Call::Usage(start())) && calls.contains(&Call::Quotas(vec![Cursor, Grok])));
    f.advance(1738).await;
    assert!(f.net.take().is_empty());
    f.advance(1).await;
    assert_eq!(f.net.take(), [Call::Sync]);
    f.app.panel_opened(start(), Default::default());
    settle().await;
    assert!(f.net.take().contains(&Call::Quotas(vec![Cursor, Grok])));
}

/// One rule for every product (maintainer, 2026-12-31): opening the panel
/// reads, a click reads, nothing reads while nobody looks.
#[tokio::test(start_paused = true)]
async fn a_start_into_the_tray_reads_no_quota_until_the_panel_opens() {
    use RateLimitProvider::*;
    let all = [vec![Codex], vec![ClaudeCode], vec![Cursor, KimiCode, ZCode, Grok, OpenCodeGo], vec![Antigravity]];
    let f = Fixture::new(true, true, all.concat());
    f.net.proxy.notify_one();
    settle().await;
    f.advance(1).await;
    assert!(f.app.ctx().launch_network_ready());
    // Hours in the tray: the scheduled syncs run, no quota is read, and the host is not told one is.
    for _ in 0..4 {
        f.advance(1800).await;
        assert!(f.net.calls.lock().unwrap().contains(&Call::Sync));
        assert!(f.quota_calls().is_empty());
    }
    assert!(f.host.quota_events.lock().unwrap().is_empty());
    let state = || serde_json::to_value(commands::get_cached_rate_limits(f.app.clone())).unwrap();
    assert_eq!(state()["refreshing"], false);

    f.open().await;
    assert_eq!(f.quota_calls(), all, "the first open");
    assert_eq!(state()["refreshing"], false);
    f.advance(59).await;
    f.open().await;
    assert!(f.quota_calls().is_empty(), "opened again within the minute");
    commands::get_rate_limits(f.app.clone(), true, None).await;
    assert_eq!(f.quota_calls(), all, "clicked right after");
    commands::refresh_quota(f.app.clone(), Antigravity).await;
    assert_eq!(f.quota_calls(), [[Antigravity]]);
    // The panel left open reads nothing by itself.
    f.advance(600).await;
    assert!(f.quota_calls().is_empty());
    f.open().await;
    assert_eq!(f.quota_calls(), all, "opened later");
}

#[tokio::test(start_paused = true)]
async fn opening_before_the_proxy_is_ready_loads_the_cards_and_reads_once() {
    let f = Fixture::new(true, false, vec![Cursor, Grok]);
    let state = || serde_json::to_value(commands::get_cached_rate_limits(f.app.clone())).unwrap();
    settle().await;
    assert_eq!(state()["refreshing"], false, "nobody asked yet");
    f.open().await;
    assert_eq!(f.host.quota_events.lock().unwrap().as_slice(), [state()]);
    assert_eq!(state()["refreshing"], true);
    assert_eq!(state()["providers"], serde_json::json!([]));
    // Closed and opened again, and a click: they wait for the same read.
    f.open().await;
    let click = tokio::spawn(commands::get_rate_limits(f.app.clone(), true, None));
    f.advance(60).await;
    assert_eq!(f.net.take().iter().filter(|c| !matches!(c, Call::Update(_))).collect::<Vec<_>>(), [&Call::Proxy]);
    f.net.proxy.notify_one();
    assert!(click.await.unwrap().iter().all(|row| row.five_hour.is_some()));
    settle().await;
    assert_eq!(f.quota_calls(), [[Cursor, Grok]]);
    assert_eq!(state()["refreshing"], false);
    assert_eq!(f.host.quota_events.lock().unwrap().last().unwrap()["refreshing"], false);
}

/// A card turned on in Settings, or one card's retry, is still being read when
/// the panel opens: that read joins it, then the others are read.
#[tokio::test(start_paused = true)]
async fn opening_during_a_one_product_read_still_reads_the_others() {
    let f = Fixture::new(false, false, vec![Grok]);
    f.net.hold_quotas.store(true, Ordering::SeqCst);
    let enable = tokio::spawn(commands::set_quota_product_selected(f.app.clone(), Cursor, true));
    settle().await;
    assert_eq!(f.quota_calls(), [[Cursor]]);
    f.open().await;
    f.open().await;
    assert!(f.quota_calls().is_empty());
    f.net.hold_quotas.store(false, Ordering::SeqCst);
    f.net.finish_quotas.notify_one();
    enable.await.unwrap().unwrap();
    settle().await;
    assert_eq!(f.quota_calls(), [[Grok]]);
}

#[tokio::test(start_paused = true)]
async fn resume_after_a_missed_interval_syncs_once_at_the_next_heartbeat() {
    let f = Fixture::new(false, true, vec![Cursor]);
    f.net.success.store(true, Ordering::SeqCst);
    settle().await;
    f.app.panel_opened(today(), Default::default());
    settle().await;
    f.net.take();
    // During Windows sleep the wall clock advances while the timer does not.
    f.net.wall_ms.fetch_add(3_600_000, Ordering::SeqCst);
    f.advance(15).await;
    assert_eq!(
        f.net.take(),
        [
            Call::Sync,
            Call::Usage(today()),
            Call::Activity(today(), Default::default())
        ]
    );
    f.advance(15).await;
    assert!(f.net.take().is_empty());
}

#[tokio::test(start_paused = true)]
async fn clicks_while_the_panel_reads_join_the_read_without_another_round() {
    let f = Fixture::new(false, false, vec![Cursor]);
    f.net.hold_quotas.store(true, Ordering::SeqCst);
    f.open().await;
    assert_eq!(f.quota_calls(), [vec![Cursor]]);
    let first = tokio::spawn(commands::get_rate_limits(f.app.clone(), true, None));
    let second = tokio::spawn(commands::refresh_quota(f.app.clone(), Cursor));
    settle().await;
    assert!(f.net.take().is_empty());
    f.net.finish_quotas.notify_one();
    settle().await;
    assert!(f.net.take().is_empty(), "a click queued a second read");
    for waiter in [first, second] {
        assert_eq!(waiter.await.unwrap()[0].provider, Cursor);
    }
    assert!(f.net.take().is_empty());
}

#[tokio::test(start_paused = true)]
async fn detail_reads_only_its_provider_and_overview_still_reads_all() {
    let f = Fixture::new(false, false, vec![Cursor, Grok]);
    f.open().await;
    f.net.take();
    f.host.quota_events.lock().unwrap().clear();
    let cursor_time = || f.app.ctx().rate_limits.lock().unwrap().snapshots[&Cursor].1;
    let before = cursor_time();
    f.advance(301).await;
    f.net.hold_quotas.store(true, Ordering::SeqCst);
    let detail = tokio::spawn(commands::refresh_quota(f.app.clone(), Grok));
    settle().await;
    assert_eq!(f.net.take(), [Call::Quotas(vec![Grok])]);
    let current = serde_json::to_value(commands::get_cached_rate_limits(f.app.clone())).unwrap();
    let other = tokio::spawn(commands::refresh_quota(f.app.clone(), Cursor));
    let all = tokio::spawn(commands::get_rate_limits(f.app.clone(), true, None));
    settle().await;
    f.net.hold_quotas.store(false, Ordering::SeqCst);
    f.net.finish_quotas.notify_one();
    for waiter in [detail, other, all] {
        assert_eq!(waiter.await.unwrap().len(), 2);
    }
    assert_eq!(before, cursor_time());
    assert!(f.net.take().is_empty());
    // A stale detail for a disabled provider also leaves every reader alone.
    commands::refresh_quota(f.app.clone(), RateLimitProvider::Codex).await;
    assert!(f.net.take().is_empty());
    commands::get_rate_limits(f.app.clone(), true, None).await;
    assert_eq!(f.net.take(), [Call::Quotas(vec![Cursor, Grok])]);
    settle().await;
    let events = f.host.quota_events.lock().unwrap();
    assert_eq!(events.len(), 4);
    assert_eq!(events[0], current);
    for (pair, (scope, providers)) in events.chunks_exact(2).zip([
        (serde_json::json!("grok"), serde_json::json!(["grok"])),
        (Value::Null, serde_json::json!(["cursor", "grok"])),
    ]) {
        for (event, refreshing) in pair.iter().zip([true, false]) {
            assert_eq!(event.get("scope"), Some(&scope));
            assert_eq!(event["providers"], providers);
            assert_eq!(event["refreshing"], refreshing);
            assert_eq!(event["snapshots"].as_array().unwrap().len(), 2);
        }
    }
}

#[tokio::test(start_paused = true)]
async fn the_selected_period_answers_while_the_scheduled_cli_sync_is_pending() {
    let f = Fixture::new(false, true, vec![]);
    f.net.hold_sync.store(true, Ordering::SeqCst);
    settle().await;
    assert!(f.net.take().contains(&Call::Sync));
    let week = UsageQuery::Days { days: 7 };
    let filters = ActivityFilters {
        sources: ["codex".into()].into(),
        hostnames: ["demo".into()].into(),
    };
    let app = f.app.clone();
    let query = week.clone();
    let scope = filters.clone();
    let read = tokio::spawn(async move { app.select_period(query, scope).await });
    settle().await;
    assert!(read.is_finished());
    assert!(read.await.unwrap().unwrap()["buckets"].is_array());
    assert_eq!(f.net.take(), [Call::Usage(week.clone()), Call::Activity(week, filters)]);
    assert_eq!(commands::get_sync_state(f.app.clone()).status, crate::SyncStatus::Syncing);
    f.net.finish_sync.notify_one();
}

#[tokio::test(start_paused = true)]
async fn success_rereads_usage_only_and_survives_restart_until_reset() {
    let f = Fixture::new(false, true, vec![Cursor]);
    settle().await;
    f.net.take();
    assert!(f.reload().sync_state.lock().unwrap().last_sync_at.is_none());
    f.net.success.store(true, Ordering::SeqCst);
    commands::trigger_sync(f.app.clone());
    settle().await;
    assert_eq!(
        f.net.take(),
        [
            Call::Sync,
            Call::Usage(start()),
            Call::Activity(start(), Default::default())
        ]
    );
    let last = commands::get_sync_state(f.app.clone())
        .last_sync_at
        .unwrap();
    assert_eq!(
        f.reload().sync_state.lock().unwrap().last_sync_at,
        Some(last)
    );
    assert_eq!(commands::get_sync_history(f.app.clone()).len(), 2);
    commands::reset_config(f.app.clone()).unwrap();
    assert_eq!(f.reload().sync_state.lock().unwrap().last_sync_at, None);
    assert!(commands::get_sync_history(f.app.clone()).is_empty());
    assert!(f.app.cached_usage().is_none());
    f.advance(1800).await;
    assert!(f.net.take().is_empty());
}

/// The pause is one run's: the scheduler tries again on its usual interval,
/// and the next run that starts, then succeeds, clears it.
#[tokio::test(start_paused = true)]
async fn a_sync_paused_for_the_proxy_clears_itself_on_the_next_run() {
    let f = Fixture::new(false, true, vec![]);
    let state = || commands::get_sync_state(f.app.clone());
    f.net.sync_paused.store(true, Ordering::SeqCst);
    settle().await;
    assert!(f.net.take().contains(&Call::Sync));
    assert_eq!((state().status, state().paused), (crate::SyncStatus::Error, true));
    assert_eq!(
        serde_json::to_value(state()).unwrap(),
        serde_json::json!({"status": "error", "message": "fixture", "paused": true})
    );
    f.advance(29 * 60).await;
    assert!(!f.net.take().contains(&Call::Sync));
    f.net.sync_paused.store(false, Ordering::SeqCst);
    f.net.success.store(true, Ordering::SeqCst);
    f.net.hold_sync.store(true, Ordering::SeqCst);
    f.advance(75).await;
    assert!(f.net.take().contains(&Call::Sync));
    assert_eq!((state().status, state().paused), (crate::SyncStatus::Syncing, false));
    f.net.finish_sync.notify_one();
    settle().await;
    assert!(state().last_sync_at.is_some());
    assert!(!state().paused && serde_json::to_value(state()).unwrap().get("paused").is_none());
}

#[tokio::test(start_paused = true)]
async fn manual_sync_across_a_scheduled_tick_does_not_queue_another_upload() {
    let f = Fixture::new(false, true, vec![]);
    settle().await;
    f.net.take();
    f.advance(1799).await;
    f.net.hold_sync.store(true, Ordering::SeqCst);
    f.net.success.store(true, Ordering::SeqCst);
    commands::trigger_sync(f.app.clone());
    settle().await;
    assert_eq!(f.net.take(), [Call::Sync]);
    f.advance(1).await;
    f.net.hold_sync.store(false, Ordering::SeqCst);
    f.net.finish_sync.notify_one();
    settle().await;
    f.advance(15).await;
    assert_eq!(
        f.net.take(),
        [
            Call::Usage(start()),
            Call::Activity(start(), Default::default())
        ]
    );
}

#[tokio::test(start_paused = true)]
async fn display_patches_do_not_read_even_when_selected_quotas_are_stale() {
    let f = Fixture::new(false, false, vec![Cursor]);
    settle().await;
    f.net.take();
    f.advance(61).await;
    commands::update_setting(
        f.app.clone(),
        Setting::QuotaProductOrder(vec![Grok, Cursor, Grok]),
    )
    .unwrap();
    commands::update_setting(f.app.clone(), Setting::QuotaSelectedTabId(Some(Cursor))).unwrap();
    commands::update_setting(
        f.app.clone(),
        Setting::RecentUsageMetric(crate::state::RecentUsageMetric::Token),
    )
    .unwrap();
    settle().await;
    assert!(f.net.take().is_empty());
    commands::update_setting(f.app.clone(), Setting::ShowCostInTray(false)).unwrap();
    commands::update_setting(f.app.clone(), Setting::ShowTokensInTray(true)).unwrap();
    settle().await;
    assert!(f.net.take().is_empty());
    let saved = f.reload().settings.into_inner().unwrap();
    assert!(!saved.show_cost_in_tray);
    assert!(saved.show_tokens_in_tray);
    assert_eq!(saved.quota_product_order, [Grok, Cursor]);
    assert_eq!(saved.quota_selected_tab_id, Some(Cursor));
    assert_eq!(saved.recent_usage_metric, crate::state::RecentUsageMetric::Token);
}

#[tokio::test(start_paused = true)]
async fn recent_usage_metric_defaults_for_legacy_settings_and_survives_restart() {
    let f = Fixture::new(false, false, vec![]);
    let dir = &f.app.options().roaming_config;
    std::fs::create_dir_all(dir).unwrap();
    std::fs::write(
        dir.join("settings.json"),
        r#"{"quotaSelectionInitialized":true,"showTokensInTray":true}"#,
    )
    .unwrap();
    let mut app = f.restart(&f.app);
    let read = |app| serde_json::to_value(commands::get_settings(app)).unwrap();
    assert_eq!(read(app.clone())["recentUsageMetric"], "cost");
    for metric in ["token", "cached", "activeTime", "cost"] {
        let change = serde_json::from_value(serde_json::json!({"recentUsageMetric": metric}))
            .unwrap();
        commands::update_setting(app.clone(), change).unwrap();
        app = f.restart(&app);
        let settings = read(app.clone());
        assert_eq!(settings["recentUsageMetric"], metric);
        assert_eq!(settings["showTokensInTray"], true);
    }
}

#[tokio::test(start_paused = true)]
async fn changed_egress_selection_and_cursor_login_refresh_selected_cards() {
    let f = Fixture::new(false, false, vec![Cursor]);
    settle().await;
    f.net.take();
    f.advance(61).await;
    commands::update_setting(f.app.clone(), Setting::EgressMode(crate::EgressMode::Pause)).unwrap();
    settle().await;
    assert_eq!(f.net.take(), [Call::Quotas(vec![Cursor])]);
    f.advance(61).await;
    commands::update_setting(f.app.clone(), Setting::EgressMode(crate::EgressMode::Pause)).unwrap();
    settle().await;
    assert!(f.net.take().is_empty());
    cursor_login::after_change(
        &f.app,
        LoginStatus {
            state: LoginState::SignedOut,
            email: None,
            error: None,
            supported: Some(true),
        },
    );
    settle().await;
    assert_eq!(f.net.take(), [Call::Quotas(vec![Cursor])]);
    commands::set_quota_product_selected(f.app.clone(), Grok, true)
        .await
        .unwrap();
    assert_eq!(f.net.take(), [Call::Quotas(vec![Grok])]);
    commands::get_rate_limits(f.app.clone(), true, None).await;
    assert_eq!(f.net.take(), [Call::Quotas(vec![Cursor, Grok])]);
}

#[tokio::test(start_paused = true)]
async fn cursor_sign_in_ending_during_its_detail_read_does_not_read_another_stale_card() {
    let f = Fixture::new(false, false, vec![Cursor, Grok]);
    f.open().await;
    f.net.take();
    f.advance(301).await;
    f.net.hold_quotas.store(true, Ordering::SeqCst);
    let read = tokio::spawn(commands::refresh_quota(f.app.clone(), Cursor));
    settle().await;
    assert_eq!(f.net.take(), [Call::Quotas(vec![Cursor])]);
    let expired = || cursor_login::after_end(&f.app, LoginStatus {
        state: LoginState::Expired,
        email: None,
        error: None,
        supported: Some(true),
    });
    expired();
    f.net.hold_quotas.store(false, Ordering::SeqCst);
    f.net.finish_quotas.notify_one();
    read.await.unwrap();
    settle().await;
    assert_eq!(f.net.take(), [Call::Quotas(vec![Cursor])]);
    // Found by a background sync: nobody is looking. The old numbers go, and
    // the next open reads, within the minute as well.
    expired();
    settle().await;
    assert!(f.net.take().is_empty());
    let shown = f.host.quota_events.lock().unwrap().last().unwrap().clone();
    assert_eq!(shown["snapshots"][0]["status"]["kind"], "noData");
    assert_eq!(shown["snapshots"][1]["status"]["kind"], "ok");
    f.advance(301).await;
    f.open().await;
    assert_eq!(f.net.take(), [Call::Quotas(vec![Cursor, Grok])]);
    expired();
    f.open().await;
    assert_eq!(f.net.take(), [Call::Quotas(vec![Cursor])]);
}

/// Antigravity can hold a round for 20 s: the numbers of an account signed out
/// of or replaced meanwhile do not stay on the panel, nor Settings waiting,
/// until it is done. Then only the changed product is read again.
#[tokio::test(start_paused = true)]
async fn an_account_changed_during_a_round_clears_its_card_at_once() {
    use RateLimitProvider::{Antigravity, ZCode};
    let f = Fixture::new(false, false, vec![Cursor, ZCode, Antigravity]);
    f.net.hold_quotas.store(true, Ordering::SeqCst);
    *f.net.slow_quota.lock().unwrap() = Some(Antigravity);
    let shown = || {
        let event = f.host.quota_events.lock().unwrap().last().unwrap().clone();
        assert_eq!((&event["refreshing"], &event["providers"]), (&true.into(), &serde_json::json!(["antigravity"])));
        event["snapshots"].as_array().unwrap().iter().map(|row| row["status"]["kind"] == "ok").collect::<Vec<_>>()
    };
    f.open().await;
    assert_eq!(shown(), [true, true, false]);
    cursor_login::after_change(&f.app, LoginStatus {
        state: LoginState::SignedOut, email: None, error: None, supported: Some(true),
    });
    settle().await;
    assert_eq!(shown(), [false, true, false]);
    f.app.ctx().rate_limits.lock().unwrap().invalidate_zcode();
    assert!(rate_limits::after_zcode_change(&f.app)[1].five_hour.is_none());
    settle().await;
    assert_eq!(shown(), [false, false, false]);
    assert_eq!(f.quota_calls(), [vec![Cursor, ZCode], vec![Antigravity]]);
    f.net.finish_quotas.notify_one();
    settle().await;
    assert_eq!(f.quota_calls(), [[Cursor], [ZCode]]);
    let done = f.host.quota_events.lock().unwrap().last().unwrap().clone();
    assert_eq!(done["refreshing"], false);
    assert!(done["snapshots"].as_array().unwrap().iter().all(|row| row["status"]["kind"] == "ok"));
}

#[tokio::test(start_paused = true)]
async fn a_new_zcode_key_reads_zcode_alone_and_again_after_a_read_with_the_old_one() {
    use RateLimitProvider::{Codex, ZCode};
    let f = Fixture::new(false, false, vec![Codex, Grok, ZCode]);
    f.open().await;
    f.advance(301).await;
    f.net.take();
    let change = || {
        f.app.ctx().rate_limits.lock().unwrap().invalidate_zcode();
        rate_limits::after_zcode_change(&f.app);
    };
    change();
    settle().await;
    assert_eq!(f.quota_calls(), [[ZCode]]);
    // Once more while that key is being read: its answer is dropped.
    f.net.hold_quotas.store(true, Ordering::SeqCst);
    change();
    settle().await;
    assert_eq!(f.quota_calls(), [[ZCode]]);
    change();
    f.net.hold_quotas.store(false, Ordering::SeqCst);
    f.net.finish_quotas.notify_one();
    settle().await;
    assert_eq!(f.quota_calls(), [[ZCode]]);
    assert!(f.app.ctx().rate_limits.lock().unwrap().snapshots.contains_key(&ZCode));
}

#[tokio::test(start_paused = true)]
async fn quota_display_mode_is_local_and_survives_restart() {
    let f = Fixture::new(false, true, vec![Cursor]);
    settle().await;
    f.net.take();
    let settings = || serde_json::to_value(commands::get_settings(f.app.clone())).unwrap();
    assert_eq!(settings()["quotaDisplayMode"], "used");
    let change =
        serde_json::from_value(serde_json::json!({"quotaDisplayMode":"remaining"})).unwrap();
    commands::update_setting(f.app.clone(), change).unwrap();
    assert_eq!(settings()["quotaDisplayMode"], "remaining");
    assert_eq!(
        f.reload().settings.lock().unwrap().quota_display_mode,
        crate::state::QuotaDisplayMode::Remaining
    );
    settle().await;
    assert!(f.net.take().is_empty());
}

#[tokio::test(start_paused = true)]
async fn hiding_the_quota_section_is_local_and_survives_restart() {
    let f = Fixture::new(false, true, vec![Cursor]);
    settle().await;
    f.net.take();
    let settings = || serde_json::to_value(commands::get_settings(f.app.clone())).unwrap();
    assert_eq!(settings()["showQuotaSection"], true);
    let change = serde_json::from_value(serde_json::json!({"showQuotaSection":false})).unwrap();
    commands::update_setting(f.app.clone(), change).unwrap();
    assert_eq!(settings()["showQuotaSection"], false);
    assert!(!f.reload().settings.lock().unwrap().show_quota_section);
    settle().await;
    assert!(f.net.take().is_empty());
}

/// 「显示订阅配额」 off: no panel shows a quota, so opening and refreshing read
/// none. Settings still answers the one card changed there.
#[tokio::test(start_paused = true)]
async fn hidden_quotas_are_not_read_until_they_are_shown_and_the_panel_opens() {
    use RateLimitProvider::{Codex, ZCode};
    let f = Fixture::new(false, false, vec![Codex, Cursor, Grok]);
    let all = [vec![Codex], vec![Cursor, Grok]];
    let state = || serde_json::to_value(commands::get_cached_rate_limits(f.app.clone())).unwrap();
    let kinds = || {
        state()["snapshots"].as_array().unwrap().iter()
            .map(|row| row["status"]["kind"].as_str().unwrap().to_string()).collect::<Vec<_>>()
    };
    let show = |on| commands::update_setting(f.app.clone(), Setting::ShowQuotaSection(on)).unwrap();
    let egress = |mode| commands::update_setting(f.app.clone(), Setting::EgressMode(mode)).unwrap();
    f.open().await;
    assert_eq!(f.quota_calls(), all);
    show(false);
    settle().await;
    // Settings names no earlier result: nothing will correct it now.
    assert_eq!(kinds(), ["noData"; 3]);
    assert_eq!(f.host.quota_events.lock().unwrap().last(), Some(&state()));
    f.host.quota_events.lock().unwrap().clear();
    f.advance(301).await;
    f.open().await;
    commands::get_rate_limits(f.app.clone(), true, None).await;
    assert!(f.quota_calls().is_empty(), "opened and refreshed");
    assert!(f.host.quota_events.lock().unwrap().is_empty(), "the host is told of no read");
    assert_eq!(state()["refreshing"], false);

    // One card changed in Settings, and only it.
    commands::set_quota_product_selected(f.app.clone(), ZCode, true).await.unwrap();
    assert_eq!(f.quota_calls(), [[ZCode]]);
    cursor_login::after_change(&f.app, LoginStatus {
        state: LoginState::SignedOut, email: None, error: None, supported: Some(true),
    });
    settle().await;
    assert_eq!(f.quota_calls(), [[Cursor]]);
    // Two results stand in the status column; a new egress choice outdates them.
    assert_eq!(kinds().iter().filter(|kind| *kind == "ok").count(), 2);
    egress(crate::EgressMode::Pause);
    settle().await;
    assert!(f.quota_calls().is_empty());
    assert_eq!(kinds(), ["noData"; 4]);

    f.app.ctx().rate_limits.lock().unwrap().invalidate_zcode();
    rate_limits::after_zcode_change(&f.app);
    settle().await;
    assert_eq!(f.quota_calls(), [[ZCode]]);

    commands::set_quota_product_selected(f.app.clone(), ZCode, false).await.unwrap();
    show(true);
    settle().await;
    assert!(f.quota_calls().is_empty(), "Settings has no panel open");
    f.open().await;
    assert_eq!(f.quota_calls(), all);
}

#[tokio::test(start_paused = true)]
async fn hiding_quotas_stops_a_round_and_a_wait_for_the_proxy() {
    use RateLimitProvider::Codex;
    let hide = |f: &Fixture| commands::update_setting(f.app.clone(), Setting::ShowQuotaSection(false)).unwrap();
    let refreshing = |f: &Fixture| f.host.quota_events.lock().unwrap().last().unwrap()["refreshing"].clone();
    let f = Fixture::new(false, false, vec![Codex, Cursor]);
    f.net.hold_quotas.store(true, Ordering::SeqCst);
    f.open().await;
    hide(&f);
    f.net.finish_quotas.notify_one();
    settle().await;
    assert_eq!(f.quota_calls(), [[Codex]]);
    assert_eq!(refreshing(&f), false);

    let f = Fixture::new(true, false, vec![Codex, Cursor]);
    f.open().await;
    assert_eq!(refreshing(&f), true);
    hide(&f);
    f.net.proxy.notify_one();
    settle().await;
    assert!(f.quota_calls().is_empty());
    assert_eq!(refreshing(&f), false);
    assert!(f.app.ctx().rate_limits.lock().unwrap().snapshots.is_empty());
}

#[tokio::test(start_paused = true)]
#[cfg(not(feature = "external-test-diagnostics"))]
async fn disabling_background_updates_survives_switching_channels_and_restart() {
    let f = Fixture::new(false, false, vec![]);
    settle().await;
    assert_eq!(f.net.take(), [Call::Update(UpdateChannel::Stable)]);
    for change in [
        serde_json::json!({"autoCheckUpdates":false}),
        serde_json::json!({"updateChannel":"preview"}),
    ] {
        commands::update_setting(f.app.clone(), serde_json::from_value(change).unwrap()).unwrap();
    }
    f.advance(86400).await;
    assert!(f.net.take().is_empty());
    // Rewriting the settings file leaves both preferences intact.
    let old = br#"{"quotaSelectionInitialized":true,"showCostInTray":false}"#;
    std::fs::write(f.dir.path().join("roaming/settings.json"), old).unwrap();
    let restarted = f.restart(&f.app);
    settle().await;
    f.advance(86400).await;
    assert!(f.net.take().is_empty());
    let settings = serde_json::to_value(commands::get_settings(restarted.clone())).unwrap();
    assert_eq!(settings["updateChannel"], "preview");
    assert_eq!(settings["autoCheckUpdates"], false);
    commands::check_for_update(restarted.clone()).await.unwrap();
    assert_eq!(f.net.take(), [Call::Update(UpdateChannel::Preview)]);
    commands::update_setting(restarted.clone(), Setting::AutoCheckUpdates(true)).unwrap();
    assert_eq!(
        std::fs::read(f.dir.path().join("roaming/settings.json")).unwrap(),
        old
    );
    let reopened = f.restart(&restarted);
    settle().await;
    assert_eq!(f.net.take(), [Call::Update(UpdateChannel::Preview)]);
    commands::get_settings(reopened.clone());
    commands::get_update_info(reopened);
    f.advance(86399).await;
    assert!(f.net.take().is_empty());
    f.advance(1).await;
    assert_eq!(f.net.take(), [Call::Update(UpdateChannel::Preview)]);
}

#[cfg(not(feature = "external-test-diagnostics"))]
#[tokio::test(start_paused = true)]
async fn switching_discards_offer_and_late_response_even_after_switching_back() {
    let f = Fixture::new(false, false, vec![]);
    settle().await;
    let switch =
        |channel| commands::update_setting(f.app.clone(), Setting::UpdateChannel(channel)).unwrap();
    switch(UpdateChannel::Preview);
    *f.net.update_offer.lock().unwrap() = Some(UpdateInfo {
        version: "0.8.2".into(),
        url: "https://example.invalid/preview.exe".into(),
        notes: None,
        sha256: None,
    });
    commands::check_for_update(f.app.clone())
        .await
        .unwrap()
        .unwrap();
    f.net.hold_update.store(true, Ordering::SeqCst);
    let late = tokio::spawn(commands::check_for_update(f.app.clone()));
    settle().await;
    assert!(commands::get_update_info(f.app.clone()).is_some());
    switch(UpdateChannel::Stable);
    assert_eq!(
        commands::install_update(f.app.clone()).await.unwrap_err(),
        "没有可安装的更新"
    );
    switch(UpdateChannel::Preview);
    f.net.finish_update.notify_one();
    assert!(late.await.unwrap().unwrap().is_none());
    assert!(commands::get_update_info(f.app.clone()).is_none());
    settle().await;
    assert_eq!(
        *f.host.update_events.lock().unwrap(),
        [
            "update-cleared",
            "update-available",
            "update-cleared",
            "update-cleared"
        ]
    );
    assert_eq!(
        f.net.take(),
        [
            Call::Update(UpdateChannel::Stable),
            Call::Update(UpdateChannel::Preview),
            Call::Update(UpdateChannel::Preview)
        ]
    );
}

#[tokio::test(start_paused = true)]
#[cfg(not(feature = "external-test-diagnostics"))]
async fn install_owns_its_channel_until_failure_then_user_can_switch() {
    let f = Fixture::new(false, false, vec![]);
    settle().await;
    f.app.ctx().launch_network.send_replace(false);
    let offer = UpdateInfo {
        version: "0.8.2".into(),
        url: "https://example.invalid/unused".into(),
        notes: None,
        sha256: None,
    };
    f.app.ctx().updates.lock().unwrap().offer = Some(offer);
    let install = tokio::spawn(commands::install_update(f.app.clone()));
    settle().await;
    let switch = || {
        commands::update_setting(
            f.app.clone(),
            Setting::UpdateChannel(UpdateChannel::Preview),
        )
    };
    assert!(switch().is_err());
    assert!(commands::get_update_info(f.app.clone()).is_some());
    f.app.ctx().launch_network.send_replace(true);
    assert!(install.await.unwrap().is_err());
    switch().unwrap();
    assert!(commands::get_update_info(f.app.clone()).is_none());
}

#[tokio::test(start_paused = true)]
async fn legacy_install_defaults_to_stable_and_external_build_cannot_enable_updates() {
    let f = Fixture::new(false, false, vec![]);
    let dir = &f.app.options().roaming_config;
    std::fs::create_dir_all(dir).unwrap();
    std::fs::write(
        dir.join("settings.json"),
        r#"{"showTokensInTray":true,"codexRateLimitEnabled":false}"#,
    )
    .unwrap();
    let mut app = f.restart(&f.app);
    let read = serde_json::to_value(commands::get_settings(app.clone())).unwrap();
    assert_eq!(read["showTokensInTray"], true);
    assert_eq!(read["updateChannel"], "stable");
    assert_eq!(read["autoCheckUpdates"], true);
    if !updater::available() {
        for channel in ["stable", "preview"] {
            std::fs::write(
                dir.join("update-preferences.json"),
                serde_json::json!({"updateChannel":channel}).to_string(),
            )
            .unwrap();
            app = f.restart(&app);
            assert!(
                commands::update_setting(app.clone(), Setting::AutoCheckUpdates(true)).is_err()
            );
            assert!(commands::update_setting(
                app.clone(),
                Setting::UpdateChannel(UpdateChannel::Preview)
            )
            .is_err());
            let disabled = "外测版不检查或安装正式版更新";
            assert_eq!(commands::check_for_update(app.clone()).await.unwrap_err(), disabled);
            assert_eq!(commands::install_update(app.clone()).await.unwrap_err(), disabled);
            f.advance(86400).await;
            assert!(f.net.take().is_empty());
        }
    }
}

#[tokio::test(start_paused = true)]
async fn preloading_panels_about_history_and_settings_snapshots_are_offline() {
    let f = Fixture::new(true, false, vec![]);
    settle().await;
    let updates: Vec<_> = updater::available()
        .then_some(Call::Update(UpdateChannel::Stable))
        .into_iter()
        .collect();
    assert_eq!(f.net.take(), updates);
    assert!(f.app.ctx().launch_network_ready());
    commands::get_cached_rate_limits(f.app.clone());
    f.app.cached_usage();
    commands::get_settings(f.app.clone());
    commands::get_update_info(f.app.clone());
    commands::get_sync_history(f.app.clone());
    commands::get_sync_state(f.app.clone());
    f.advance(86399).await;
    assert!(f.net.take().is_empty());
    f.advance(1).await;
    assert_eq!(f.net.take(), updates);
    assert_eq!(
        commands::check_for_update(f.app.clone()).await.is_ok(),
        updater::available()
    );
    assert_eq!(f.net.take(), updates);
    f.app.settings_shown();
    settle().await;
    assert_eq!(f.net.take(), [Call::Support]);
    assert_eq!(
        commands::collect_diagnostics(f.app.clone()).await,
        "synthetic report"
    );
    assert_eq!(f.net.take(), [Call::Diagnostics]);
}

// vibe-cafe/vibe-usage#163: 重置配置 through the native command keeps this
// machine's upload hostname and the Magpie / Kiki cuts, and removes the key.
// Calling `reset()` here instead would fail this test.
#[tokio::test(start_paused = true)]
async fn reset_config_keeps_the_upload_hostname_and_cuts() {
    let f = Fixture::new(false, true, vec![]);
    settle().await;
    let config = &f.app.ctx().config;
    let path = config.config_path();
    let mut linked: Value = serde_json::from_str(&std::fs::read_to_string(&path).unwrap()).unwrap();
    linked["hostname"] = "kept-host".into();
    linked["magpieStartAt"] = "none".into();
    linked["kikiStartAt"] = "2026-11-20T08:30:00.000Z".into();
    std::fs::write(&path, linked.to_string()).unwrap();
    std::fs::write(config.state_path(), "{}").unwrap();

    commands::reset_config(f.app.clone()).unwrap();

    let kept: Value = serde_json::from_str(&std::fs::read_to_string(&path).unwrap()).unwrap();
    assert_eq!(
        kept,
        serde_json::json!({
            "hostname": "kept-host",
            "magpieStartAt": "none",
            "kikiStartAt": "2026-11-20T08:30:00.000Z",
        })
    );
    assert!(!config.is_configured());
    assert!(!config.state_path().exists());
}

/// The app's own settings.json can no longer be written: a folder has its place.
fn block_settings(f: &Fixture) {
    let path = &f.app.ctx().settings_path;
    let _ = std::fs::remove_file(path);
    std::fs::create_dir_all(path.join("folder")).unwrap();
}

/// What the app holds of the account it synced last.
fn synced_account(f: &Fixture) -> [bool; 3] {
    let ctx = f.app.ctx();
    let settings = ctx.settings.lock().unwrap().last_successful_sync_at;
    let state = ctx.sync_state.lock().unwrap().clone();
    [
        settings.is_some(),
        state.last_sync_at.is_some(),
        f.app.cached_usage().is_some(),
    ]
}

#[tokio::test(start_paused = true)]
async fn a_login_stands_when_the_apps_own_settings_cannot_be_written() {
    let f = Fixture::new(false, true, vec![]);
    f.net.success.store(true, Ordering::SeqCst);
    settle().await;
    assert_eq!(synced_account(&f), [true; 3]);
    f.net.take();
    crate::services::scheduler::stop(&f.app);
    block_settings(&f);

    device_link::finish(&f.app, "vbu_new".into(), "https://example.invalid".into());

    assert_eq!(synced_account(&f), [false; 3]);
    let saved = f.app.ctx().config.load().unwrap();
    assert_eq!(saved.api_key.as_deref(), Some("vbu_new"));
    // A sync still running for the old account no longer counts.
    assert_eq!(*f.app.ctx().account_generation.lock().unwrap(), 1);
    f.net.success.store(false, Ordering::SeqCst);
    settle().await;
    assert_eq!(
        *f.host.link_events.lock().unwrap(),
        [serde_json::json!({"status": "success"})]
    );
    // The scheduler is running: it syncs the new account at once.
    assert_eq!(f.net.take(), [Call::Sync]);
}

#[tokio::test(start_paused = true)]
async fn a_reset_stands_when_the_apps_own_settings_cannot_be_written() {
    let f = Fixture::new(false, true, vec![]);
    f.net.success.store(true, Ordering::SeqCst);
    settle().await;
    assert_eq!(synced_account(&f), [true; 3]);
    block_settings(&f);

    commands::reset_config(f.app.clone()).unwrap();

    assert_eq!(synced_account(&f), [false; 3]);
    assert!(!f.app.ctx().config.is_configured());
    assert_eq!(*f.app.ctx().account_generation.lock().unwrap(), 1);
}

/// config.json can be read, but neither replaced nor written.
#[cfg(windows)]
fn while_config_is_held(path: &std::path::Path, run: impl FnOnce()) {
    use std::os::windows::fs::OpenOptionsExt;
    const FILE_SHARE_READ: u32 = 1;
    let held = std::fs::OpenOptions::new()
        .read(true)
        .share_mode(FILE_SHARE_READ)
        .open(path)
        .unwrap();
    run();
    drop(held);
}

#[cfg(unix)]
fn while_config_is_held(path: &std::path::Path, run: impl FnOnce()) {
    use std::os::unix::fs::PermissionsExt;
    let mode = |path: &std::path::Path, bits| {
        std::fs::set_permissions(path, std::fs::Permissions::from_mode(bits)).unwrap();
    };
    mode(path, 0o444);
    mode(path.parent().unwrap(), 0o555);
    run();
    mode(path.parent().unwrap(), 0o755);
    mode(path, 0o644);
}

#[tokio::test(start_paused = true)]
async fn a_relink_that_cannot_be_saved_leaves_the_old_account_syncing() {
    let f = Fixture::new(false, true, vec![]);
    f.net.success.store(true, Ordering::SeqCst);
    settle().await;
    assert_eq!(synced_account(&f), [true; 3]);
    f.net.take();

    let config = &f.app.ctx().config;
    while_config_is_held(&config.config_path(), || {
        device_link::finish(&f.app, "vbu_new".into(), "https://example.invalid".into());
    });
    settle().await;

    assert_eq!(f.host.link_events.lock().unwrap()[0]["status"], "notSaved");
    assert_eq!(synced_account(&f), [true; 3]);
    let saved = config.load().unwrap();
    assert_eq!(saved.api_key.as_deref(), Some("fixture"));
    assert_eq!(*f.app.ctx().account_generation.lock().unwrap(), 0);
    f.advance(1800).await;
    assert!(f.net.take().contains(&Call::Sync));
}

#[tokio::test(start_paused = true)]
async fn a_login_this_computer_cannot_save_names_the_file_and_the_reason() {
    let f = Fixture::new(false, false, vec![]);
    let config = &f.app.ctx().config;
    // A file where ~/.vibe-usage belongs.
    std::fs::write(&config.config_dir, "").unwrap();
    let reason = std::fs::create_dir_all(&config.config_dir).unwrap_err();

    device_link::finish(&f.app, "vbu_new".into(), "https://example.invalid".into());
    settle().await;

    assert_eq!(
        *f.host.link_events.lock().unwrap(),
        [serde_json::json!({
            "status": "notSaved",
            "path": config.config_path().to_str().unwrap(),
            "message": reason.to_string(),
        })]
    );
    assert!(reason.raw_os_error().is_some(), "{reason}");
    assert_eq!(*f.app.ctx().account_generation.lock().unwrap(), 0);
    assert!(f.app.ctx().scheduler_task.lock().unwrap().is_none());
    assert!(!f.net.take().contains(&Call::Sync));
}
