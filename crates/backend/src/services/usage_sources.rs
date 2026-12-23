//! 「用量来源」 in Settings (vibe-usage-windows#227, Mac vibe-usage-app#282 and
//! #318): `source discover --json`, which finds the tools' data on this
//! computer without a request, and the local facts 「反馈问题」 puts into the
//! GitHub issue the user reviews and submits.
//!
//! The CLI starts like for any other settings page: same runtime, directories
//! and proxy as a sync, after a login launch's proxy is up. What it prints
//! goes to the host as it is; reading the document and choosing the words is
//! the host's (`UsageSources.cs`). Its stderr may name a local path, so the
//! host only looks for a fixed message in it, and nothing here logs it.

use crate::services::diagnostics::{self, RuntimeInfo, SystemInfo};
use crate::services::{sync_engine, sync_history};
use crate::Backend;
use serde::Serialize;
use std::future::Future;
use std::path::Path;
use std::time::Duration;
use tokio::sync::watch;

/// The Mac's limit (`CLIBridge.runCLI`), the same as a config command's.
const TIMEOUT: Duration = Duration::from_secs(30);
/// The CLI's record of its last ten syncs, next to its `state.json` and with
/// the same dev split (`src/sync-history.js`).
const CLI_SYNC_HISTORY: &str = if crate::state::IS_DEV {
    "sync-history.dev.json"
} else {
    "sync-history.json"
};
/// Under the 8 s after which the host opens the page with what it has.
const RUNTIME_TIMEOUT: Duration = Duration::from_secs(7);

#[derive(Debug, Clone, PartialEq, Serialize)]
#[serde(tag = "kind", rename_all = "camelCase")]
pub enum Discovery {
    /// Exit 0; `output` is stdout.
    Ok {
        output: String,
    },
    /// No runtime or launcher script.
    RuntimeMissing,
    TimedOut,
    /// `error` is stderr without the launcher's cached-CLI notice.
    Failed {
        error: String,
    },
    /// A newer request or a closed window ended it.
    Cancelled,
}

pub async fn discover(app: &Backend) -> Discovery {
    newest(&app.ctx().source_request, run(app))
        .await
        .unwrap_or(Discovery::Cancelled)
}

pub fn cancel(app: &Backend) {
    app.ctx()
        .source_request
        .send_modify(|request| *request += 1);
}

/// Runs `work` as the newest request, or until one replaces it: dropping it
/// ends the CLI it started, so at most one is running.
async fn newest<T>(requests: &watch::Sender<u64>, work: impl Future<Output = T>) -> Option<T> {
    let mut current = requests.subscribe();
    let mut mine = 0;
    requests.send_modify(|request| {
        *request += 1;
        mine = *request;
    });
    let replaced = async {
        let _ = current.wait_for(|request| *request != mine).await;
    };
    tokio::select! {
        biased;
        () = replaced => None,
        value = work => Some(value),
    }
}

async fn run(app: &Backend) -> Discovery {
    app.ctx().wait_launch_network().await;
    let Ok(mut command) = sync_engine::source_discover_command(app) else {
        return Discovery::RuntimeMissing;
    };
    match tokio::time::timeout(TIMEOUT, crate::process_lifecycle::output(&mut command)).await {
        Err(_) => Discovery::TimedOut,
        Ok(Err(_)) => Discovery::Failed {
            error: String::new(),
        },
        Ok(Ok(output)) => interpret(output.status.success(), &output.stdout, &output.stderr),
    }
}

fn interpret(success: bool, stdout: &[u8], stderr: &[u8]) -> Discovery {
    if success {
        return Discovery::Ok {
            output: String::from_utf8_lossy(stdout).into_owned(),
        };
    }
    Discovery::Failed {
        error: sync_history::without_launcher_notice(&String::from_utf8_lossy(stderr)),
    }
}

/// What 「反馈问题」 reads on this computer. No request, no `doctor` (which
/// sends two).
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Facts {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub app_build: Option<String>,
    pub system: SystemInfo,
    pub runtime: RuntimeReading,
    /// The newest complete version in the launcher's cache, the one it runs.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub cached_cli_version: Option<String>,
    /// `CLI_SYNC_HISTORY` as it is (the host keeps codes and counts only);
    /// absent when it cannot be read.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub cli_sync_history: Option<String>,
}

#[derive(Debug, Clone, Serialize)]
#[serde(tag = "state", rename_all = "camelCase")]
pub enum RuntimeReading {
    Found(RuntimeInfo),
    Unavailable,
    /// `node -v` was still running at the limit.
    Unread,
}

pub async fn facts(app: &Backend) -> Facts {
    let worker = app.clone();
    let runtime = tokio::task::spawn_blocking(move || diagnostics::runtime_info(&worker));
    let runtime = match tokio::time::timeout(RUNTIME_TIMEOUT, runtime).await {
        Ok(Ok(Some(found))) => RuntimeReading::Found(found),
        Ok(Ok(None)) => RuntimeReading::Unavailable,
        _ => RuntimeReading::Unread,
    };
    let config_dir = &app.ctx().config.config_dir;
    Facts {
        app_build: app.options().app_build.clone(),
        system: diagnostics::system_info(),
        runtime,
        cached_cli_version: diagnostics::cached_cli_version(&config_dir.join("cli-cache")),
        cli_sync_history: cli_sync_history(config_dir),
    }
}

/// An empty record while nothing has synced yet.
fn cli_sync_history(config_dir: &Path) -> Option<String> {
    match std::fs::read_to_string(config_dir.join(CLI_SYNC_HISTORY)) {
        Ok(text) => Some(text),
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => {
            Some(r#"{"schemaVersion":1,"entries":[]}"#.into())
        }
        Err(_) => None,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn a_finished_cli_is_passed_on_without_the_launchers_notice() {
        assert_eq!(
            interpret(true, b"{\"schemaVersion\":1,\"sources\":[]}\n", b"ignored"),
            Discovery::Ok {
                output: "{\"schemaVersion\":1,\"sources\":[]}\n".into()
            }
        );
        let stderr = "vibe-usage launcher notice: stage=network; running cached @vibe-cafe/vibe-usage@0.15.18 because latest is unavailable (fetch failed)\nUnknown command: source\n";
        assert_eq!(
            interpret(false, b"", stderr.as_bytes()),
            Discovery::Failed {
                error: "Unknown command: source".into()
            }
        );
        assert_eq!(
            serde_json::to_value(Discovery::RuntimeMissing).unwrap(),
            json!({"kind": "runtimeMissing"})
        );
    }

    #[tokio::test]
    async fn a_newer_request_or_a_cancel_ends_the_running_one() {
        let requests = watch::channel(0).0;
        let (first, second) = tokio::join!(
            newest(&requests, std::future::pending::<()>()),
            newest(&requests, async { 2 })
        );
        assert_eq!((first, second), (None, Some(2)));

        let (cancelled, ()) =
            tokio::join!(newest(&requests, std::future::pending::<()>()), async {
                requests.send_modify(|request| *request += 1);
            });
        assert_eq!(cancelled, None);
        // Nothing carries over to the next one.
        assert_eq!(newest(&requests, async { 3 }).await, Some(3));
    }

    #[test]
    fn a_missing_sync_record_is_empty_and_an_unreadable_one_absent() {
        let dir = tempfile::tempdir().unwrap();
        assert_eq!(
            cli_sync_history(dir.path()).as_deref(),
            Some(r#"{"schemaVersion":1,"entries":[]}"#)
        );
        let file = dir.path().join(CLI_SYNC_HISTORY);
        std::fs::write(&file, "{\"schemaVersion\":1}").unwrap();
        assert_eq!(
            cli_sync_history(dir.path()).as_deref(),
            Some("{\"schemaVersion\":1}")
        );
        std::fs::write(&file, [0xff, 0xfe]).unwrap();
        assert_eq!(cli_sync_history(dir.path()), None);
    }

    #[test]
    fn the_runtime_reads_as_one_object_with_its_state() {
        let found = RuntimeReading::Found(RuntimeInfo {
            kind: diagnostics::RuntimeName::BundledNode,
            version: Some("22.23.1".into()),
        });
        assert_eq!(
            serde_json::to_value(found).unwrap(),
            json!({"state": "found", "kind": "bundledNode", "version": "22.23.1"})
        );
        assert_eq!(
            serde_json::to_value(RuntimeReading::Unread).unwrap(),
            json!({"state": "unread"})
        );
    }
}
