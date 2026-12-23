//! How the Claude probe treats Claude Code's "nonessential traffic" switch
//! (`CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC`) — network-privacy principle,
//! rules 4 and 6 (keep what the user switched off off, without losing the
//! quota card). Mirrors macOS `ClaudeNonessentialTraffic`.
//!
//! What the switch does, read from Claude Code 2.1.330 and measured with a
//! host-logging proxy (2026-11-24): it blocks every request Claude Code calls
//! nonessential, the usage read (`/api/oauth/usage`) included — with it on,
//! `get_usage` only answers from Claude Code's own snapshot, which nothing
//! refreshes. The documented equivalents (telemetry, error reporting, the
//! auto-updater, the bug command) and every other such feature that has a
//! switch of its own can be turned off one by one.
//!
//! So the probe always runs with the master switch cleared and all those
//! separate switches on (`QUIET_ENVIRONMENT`, passed both in the environment
//! and in an in-memory `--settings`, which outranks the user's files): every
//! feature with a switch of its own stays off. Measured through a proxy, only
//! connections to `api.anthropic.com` showed up, matching in the code the
//! usage read plus the start-up configuration (`/api/claude_cli/bootstrap`),
//! which no separate switch covers. From the code, Claude Code may also
//! preconnect, refresh the account profile, read a Team / Enterprise
//! organization's remote settings and policy limits, refresh an eligible
//! Pro / Max account's invite eligibility, and renew an expired login (see
//! PRIVACY.md). Set up for Bedrock / Vertex, it may also check model
//! availability with the user's cloud account at start.
//!
//! Cleared only for the probe's own process and never written anywhere. An
//! organization's managed settings outrank `--settings`; when those force the
//! switch on (`is_forced_by_policy`), Claude Code cannot read the quota and
//! the app does not start it. A managed `env` merges key by key: the HKLM
//! registry policy, then the managed settings files (merged in order), and
//! the user-writable HKCU policy only as a fallback.
//!
//! Only that key and the proxy variables (`managed_env`) are read from policy
//! documents. Each is parsed in memory and everything else in it is dropped
//! right away — never kept, logged, or put in diagnostics.

use serde_json::Value;
use std::ffi::OsStr;
use std::path::{Path, PathBuf};

pub const VARIABLE: &str = "CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC";

/// The probe's Claude Code environment: the master switch cleared (empty
/// string — Claude Code counts any non-empty value as on, `"0"` included) and
/// each separate off switch on. `CLAUDE_CODE_MODEL_CATALOG` is off with `"0"`.
pub const QUIET_ENVIRONMENT: [(&str, &str); 16] = [
    (VARIABLE, ""),
    ("CLAUDE_CODE_DISABLE_FAST_MODE", "1"),
    ("DISABLE_TELEMETRY", "1"),
    ("DISABLE_ERROR_REPORTING", "1"),
    ("DISABLE_AUTOUPDATER", "1"),
    ("DISABLE_UPDATES", "1"),
    ("DISABLE_BUG_COMMAND", "1"),
    ("DISABLE_FEEDBACK_COMMAND", "1"),
    ("CLAUDE_CODE_DISABLE_FEEDBACK_SURVEY", "1"),
    ("DISABLE_GROWTHBOOK", "1"),
    ("CLAUDE_CODE_DISABLE_FEATURE_FLAGS", "1"),
    ("CLAUDE_CODE_DISABLE_VITALS_EMITTER", "1"),
    ("CLAUDE_CODE_MODEL_CATALOG", "0"),
    ("DISABLE_INSTALLATION_CHECKS", "1"),
    ("CLAUDE_CODE_DISABLE_OFFICIAL_MARKETPLACE_AUTOINSTALL", "1"),
    ("DO_NOT_TRACK", "1"),
];

/// `--settings` for the probe: `{"env": QUIET_ENVIRONMENT}`. Claude Code
/// re-applies `env` from the user's settings files after start, so the
/// process environment alone is not enough; flag settings outrank those files
/// (not managed settings) and are never written to disk.
pub fn probe_settings() -> String {
    let env: serde_json::Map<String, Value> = QUIET_ENVIRONMENT
        .iter()
        .map(|(key, value)| ((*key).to_string(), Value::String((*value).to_string())))
        .collect();
    serde_json::json!({ "env": env }).to_string()
}

/// The managed directory's `managed-settings.json`, then its
/// `managed-settings.d` drop-ins (`*.json`, sorted, hidden files skipped) — the
/// order Claude Code merges them in.
pub fn managed_settings_files(managed: &Path) -> Vec<PathBuf> {
    let mut files = vec![managed.join("managed-settings.json")];
    let mut drop_ins: Vec<PathBuf> = std::fs::read_dir(managed.join("managed-settings.d"))
        .map(|entries| {
            entries
                .filter_map(Result::ok)
                .map(|entry| entry.path())
                .filter(|path| path.extension().is_some_and(|extension| extension == "json"))
                .filter(|path| {
                    !path
                        .file_name()
                        .and_then(OsStr::to_str)
                        .is_some_and(|name| name.starts_with('.'))
                })
                .collect()
        })
        .unwrap_or_default();
    drop_ins.sort();
    files.extend(drop_ins);
    files
}

/// Whether the organization's managed settings force the switch on, read the
/// way Claude Code 2.1.330 merges a managed `env` — key by key, the highest
/// source that sets the key winning, `""` included: the HKLM policy
/// document, then the managed settings files merged in order (a later file
/// that sets the key wins), and the user-writable HKCU document only when
/// neither holds a policy. Those outrank the probe's `--settings`, so Claude Code could not
/// read the quota. The user's own files and environment do not count here:
/// the probe handles those. Server-managed settings from the claude.ai
/// console are fetched by Claude Code and are not visible here; with those,
/// the probe runs and Claude Code may answer from a recent snapshot of its
/// own or without windows.
pub fn is_forced_by_policy(hklm: Option<&str>, files: &[PathBuf], hkcu: Option<&str>) -> bool {
    is_on(managed_env(hklm, files, hkcu, VARIABLE).as_ref())
}

/// The value the managed settings give the variable `name`, if any of them
/// sets it (sources and order as in `is_forced_by_policy`).
pub fn managed_env(hklm: Option<&str>, files: &[PathBuf], hkcu: Option<&str>, name: &str) -> Option<Value> {
    // A managed `env` is merged key by key: the highest source that sets
    // this key decides (an explicit "" included); one that does not set it
    // leaves the decision to the next. HKCU is only a fallback, used when no
    // machine source holds a policy at all.
    let hklm = hklm.and_then(policy_object);
    if let Some(set) = hklm.as_ref().and_then(|policy| env_value(policy, name)) {
        return Some(set.clone());
    }
    let mut files_hold_policy = false;
    let mut value = None;
    for policy in files
        .iter()
        .filter_map(|file| std::fs::read_to_string(file).ok())
        .filter_map(|text| policy_object(&text))
    {
        files_hold_policy = true;
        if let Some(set) = env_value(&policy, name) {
            value = Some(set.clone());
        }
    }
    if value.is_some() || files_hold_policy || hklm.is_some() {
        return value;
    }
    env_value(&hkcu.and_then(policy_object)?, name).cloned()
}

/// A policy document as a non-empty JSON object. A leading UTF-8 byte-order
/// mark (Notepad writes one) is ignored.
fn policy_object(text: &str) -> Option<serde_json::Map<String, Value>> {
    let text = text.strip_prefix('\u{feff}').unwrap_or(text);
    match serde_json::from_str::<Value>(text).ok()? {
        Value::Object(map) if !map.is_empty() => Some(map),
        _ => None,
    }
}

/// The key as Claude Code reads a managed `env` on Windows: the name in any
/// case (it upper-cases names when merging).
fn env_value<'a>(policy: &'a serde_json::Map<String, Value>, name: &str) -> Option<&'a Value> {
    let env = policy.get("env").and_then(Value::as_object)?;
    env.get(name).or_else(|| {
        env.iter()
            .find(|(key, _)| key.eq_ignore_ascii_case(name))
            .map(|(_, value)| value)
    })
}

/// Claude Code treats any non-empty value as set. A non-string value is not
/// valid in `env`; it counts as set too.
pub fn is_on(value: Option<&Value>) -> bool {
    match value {
        None | Some(Value::Null) => false,
        Some(Value::String(text)) => !text.is_empty(),
        Some(_) => true,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;

    fn settings(value: &str) -> String {
        format!(r#"{{"model":"x","env":{{"ANTHROPIC_API_KEY":"secret","{VARIABLE}":{value}}}}}"#)
    }

    fn write(path: &Path, text: &str) {
        fs::create_dir_all(path.parent().unwrap()).unwrap();
        fs::write(path, text).unwrap();
    }

    fn forced(managed: &Path) -> bool {
        is_forced_by_policy(None, &managed_settings_files(managed), None)
    }

    #[test]
    fn quiet_environment_clears_only_the_master_switch() {
        let empty: Vec<_> = QUIET_ENVIRONMENT.iter().filter(|(_, v)| v.is_empty()).collect();
        assert_eq!(empty, vec![&(VARIABLE, "")]);
        for key in [
            "CLAUDE_CODE_DISABLE_FAST_MODE",
            "DISABLE_TELEMETRY",
            "DISABLE_ERROR_REPORTING",
            "DISABLE_AUTOUPDATER",
            "DISABLE_BUG_COMMAND",
        ] {
            assert!(QUIET_ENVIRONMENT.contains(&(key, "1")), "{key}");
        }
        assert!(QUIET_ENVIRONMENT.contains(&("CLAUDE_CODE_MODEL_CATALOG", "0")));
    }

    #[test]
    fn probe_settings_carry_exactly_the_quiet_environment() {
        let settings: Value = serde_json::from_str(&probe_settings()).unwrap();
        let object = settings.as_object().unwrap();
        assert_eq!(object.len(), 1);
        let env = object["env"].as_object().unwrap();
        assert_eq!(env.len(), QUIET_ENVIRONMENT.len());
        for (key, value) in QUIET_ENVIRONMENT {
            assert_eq!(env[key], Value::String(value.into()), "{key}");
        }
    }

    #[test]
    fn no_policy_by_default() {
        let root = tempfile::tempdir().unwrap();
        let managed = root.path().join("managed");
        assert!(!forced(&managed));
        write(&managed.join("managed-settings.json"), r#"{"env":{"OTHER":"1"}}"#);
        assert!(!forced(&managed));
    }

    #[test]
    fn managed_file_and_json_drop_ins_force_it() {
        let root = tempfile::tempdir().unwrap();
        let managed = root.path().join("managed");
        write(&managed.join("managed-settings.json"), &settings(r#""1""#));
        assert!(forced(&managed));

        let root = tempfile::tempdir().unwrap();
        let managed = root.path().join("managed");
        write(&managed.join("managed-settings.d/10-base.json"), r#"{"env":{}}"#);
        write(&managed.join("managed-settings.d/notes.txt"), &settings(r#""1""#));
        write(&managed.join("managed-settings.d/15-other.JSON"), &settings(r#""1""#));
        assert!(!forced(&managed));
        write(&managed.join("managed-settings.d/20-privacy.json"), &settings(r#""1""#));
        assert!(forced(&managed));
    }

    /// Claude Code merges the files in order: a later drop-in that clears the
    /// key undoes the base file.
    #[test]
    fn a_later_drop_in_can_clear_it() {
        let root = tempfile::tempdir().unwrap();
        let managed = root.path().join("managed");
        write(&managed.join("managed-settings.json"), &settings(r#""1""#));
        write(&managed.join("managed-settings.d/50-lift.json"), &settings(r#""""#));
        assert!(!forced(&managed));
        write(&managed.join("managed-settings.d/90-again.json"), &settings(r#""0""#));
        assert!(forced(&managed));
    }

    /// One managed source: HKLM when it holds a policy, then the files, then
    /// the user-writable HKCU fallback.
    #[test]
    fn registry_policy_follows_claude_codes_source_order() {
        let root = tempfile::tempdir().unwrap();
        let managed = root.path().join("managed");
        let files = managed_settings_files(&managed);
        let on = settings(r#""1""#);
        assert!(is_forced_by_policy(Some(&on), &files, None));
        // An HKLM policy without the key wins over a stale HKCU value.
        assert!(!is_forced_by_policy(Some(r#"{"model":"x"}"#), &files, Some(&on)));
        // `env` merges key by key: HKLM that sets only other keys leaves the
        // decision to the files; an explicit "" in HKLM lifts the files' "1".
        write(&managed.join("managed-settings.json"), &on);
        let with_file = managed_settings_files(&managed);
        assert!(is_forced_by_policy(Some(r#"{"env":{"HTTPS_PROXY":"http://p:1"}}"#), &with_file, None));
        assert!(!is_forced_by_policy(Some(&settings(r#""""#)), &with_file, None));
        std::fs::remove_file(managed.join("managed-settings.json")).unwrap();
        // No HKLM policy, no files: HKCU applies.
        assert!(is_forced_by_policy(None, &files, Some(&on)));
        assert!(is_forced_by_policy(Some("not json"), &files, Some(&on)));
        assert!(!is_forced_by_policy(Some("{}"), &files, Some(&settings(r#""""#))));
        // Files with a policy outrank HKCU.
        write(&managed.join("managed-settings.json"), r#"{"model":"x"}"#);
        assert!(!is_forced_by_policy(None, &managed_settings_files(&managed), Some(&on)));
    }

    #[test]
    fn the_probe_environment_is_exactly_the_master_switch_cleared_and_fifteen_switches_off() {
        let expected = [
            ("CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC", ""),
            ("CLAUDE_CODE_DISABLE_FAST_MODE", "1"),
            ("DISABLE_TELEMETRY", "1"),
            ("DISABLE_ERROR_REPORTING", "1"),
            ("DISABLE_AUTOUPDATER", "1"),
            ("DISABLE_UPDATES", "1"),
            ("DISABLE_BUG_COMMAND", "1"),
            ("DISABLE_FEEDBACK_COMMAND", "1"),
            ("CLAUDE_CODE_DISABLE_FEEDBACK_SURVEY", "1"),
            ("DISABLE_GROWTHBOOK", "1"),
            ("CLAUDE_CODE_DISABLE_FEATURE_FLAGS", "1"),
            ("CLAUDE_CODE_DISABLE_VITALS_EMITTER", "1"),
            ("CLAUDE_CODE_MODEL_CATALOG", "0"),
            ("DISABLE_INSTALLATION_CHECKS", "1"),
            ("CLAUDE_CODE_DISABLE_OFFICIAL_MARKETPLACE_AUTOINSTALL", "1"),
            ("DO_NOT_TRACK", "1"),
        ];
        assert_eq!(QUIET_ENVIRONMENT, expected);
    }

    #[test]
    fn the_variable_name_counts_in_any_case() {
        let root = tempfile::tempdir().unwrap();
        let managed = root.path().join("managed");
        std::fs::create_dir_all(&managed).unwrap();
        write(&managed.join("managed-settings.json"), r#"{"env":{"CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC":"1"}}"#);
        let files = managed_settings_files(&managed);
        // HKLM lifts it with a lower-case name: lifted, as in Claude Code.
        assert!(!is_forced_by_policy(Some(r#"{"env":{"claude_code_disable_nonessential_traffic":""}}"#), &files, None));
        // Forced with a lower-case name only.
        assert!(is_forced_by_policy(Some(r#"{"env":{"Claude_Code_Disable_Nonessential_Traffic":"1"}}"#), &[], None));
    }

    #[test]
    fn empty_missing_or_unreadable_values_do_not_count() {
        let forced = |text: &str| is_forced_by_policy(Some(text), &[], None);
        assert!(!forced(&settings(r#""""#)));
        assert!(!forced(&settings("null")));
        assert!(!forced("{ not json"));
        assert!(!forced(r#"{"env":"not an object"}"#));
        assert!(!forced("[]"));
    }

    #[test]
    fn byte_order_mark_and_non_string_values() {
        let forced = |text: &str| is_forced_by_policy(Some(text), &[], None);
        assert!(forced(&format!("\u{feff}{}", settings(r#""1""#))));
        assert!(forced(&settings(r#""0""#)));
        assert!(forced(&settings("1")));
        assert!(forced(&settings("true")));
    }
}
