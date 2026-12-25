//! `~/.vibe-usage/config.json` IO — port of Models/Config.swift + AppConfig.swift.
//! Shared contract with the CLI: both read/write the same file.

use serde::{Deserialize, Serialize};
use std::fs;
use std::path::{Path, PathBuf};

pub const RELEASE_API_URL: &str = "https://vibefriends.com";
pub const DEV_API_URL: &str = "http://localhost:3000";

/// Match the complete legacy HTTPS origin, keeping any path, query and fragment verbatim.
fn legacy_origin_suffix(url: &str) -> Option<&str> {
    for origin in ["https://vibecafe.ai", "https://www.vibecafe.ai"] {
        if let Some((prefix, suffix)) = url.split_at_checked(origin.len()) {
            if prefix.eq_ignore_ascii_case(origin)
                && (suffix.is_empty() || suffix.starts_with(['/', '?', '#']))
            {
                return Some(suffix);
            }
        }
    }
    None
}

/// A configured base can include a deployment path. Only the old site root is an alias.
pub fn resolve_api_url<'a>(configured: Option<&'a str>, fallback: &'a str) -> &'a str {
    let Some(url) = configured.filter(|s| !s.is_empty()) else {
        return fallback;
    };
    if legacy_origin_suffix(url.trim().trim_end_matches('/')) == Some("") {
        RELEASE_API_URL
    } else {
        url
    }
}

/// Respect a custom server's chosen approval page, including delegated login.
pub fn verification_url(base_url: &str, uri: &str) -> String {
    let origin = base_url.trim_end_matches('/');
    if !origin.eq_ignore_ascii_case(RELEASE_API_URL) {
        return uri.to_owned();
    }
    match legacy_origin_suffix(uri) {
        Some(suffix) => format!("{RELEASE_API_URL}{suffix}"),
        None => uri.to_owned(),
    }
}

#[derive(Debug, Clone, Default, Serialize, Deserialize, PartialEq)]
pub struct VibeUsageConfig {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub api_key: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub api_url: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub hostname: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub last_sync: Option<String>,
}

// The CLI writes camelCase keys; keep byte-compatible.
impl VibeUsageConfig {
    fn to_json(&self) -> serde_json::Value {
        let mut obj = serde_json::Map::new();
        if let Some(v) = &self.api_key {
            obj.insert("apiKey".into(), v.clone().into());
        }
        if let Some(v) = &self.api_url {
            obj.insert("apiUrl".into(), v.clone().into());
        }
        if let Some(v) = &self.hostname {
            obj.insert("hostname".into(), v.clone().into());
        }
        if let Some(v) = &self.last_sync {
            obj.insert("lastSync".into(), v.clone().into());
        }
        serde_json::Value::Object(obj)
    }

    fn from_json(v: &serde_json::Value) -> Self {
        let s = |k: &str| v.get(k).and_then(|x| x.as_str()).map(String::from);
        VibeUsageConfig {
            api_key: s("apiKey"),
            api_url: s("apiUrl"),
            hostname: s("hostname"),
            last_sync: s("lastSync"),
        }
    }
}

#[derive(Debug, Clone)]
pub struct ConfigManager {
    pub config_dir: PathBuf,
    pub is_dev: bool,
}

impl ConfigManager {
    pub fn new(is_dev: bool) -> Self {
        let home = dirs::home_dir().unwrap_or_else(|| PathBuf::from("."));
        Self {
            config_dir: home.join(".vibe-usage"),
            is_dev,
        }
    }

    pub fn with_dir(config_dir: PathBuf, is_dev: bool) -> Self {
        Self { config_dir, is_dev }
    }

    pub fn config_file_name(&self) -> &'static str {
        if self.is_dev {
            "config.dev.json"
        } else {
            "config.json"
        }
    }

    pub fn config_path(&self) -> PathBuf {
        self.config_dir.join(self.config_file_name())
    }

    /// Mirrors the CLI's state.js dev split (state.dev.json under
    /// VIBE_USAGE_DEV) — reset in a dev build must never touch prod state.
    pub fn state_path(&self) -> PathBuf {
        self.config_dir
            .join(if self.is_dev { "state.dev.json" } else { "state.json" })
    }

    pub fn default_api_url(&self) -> &'static str {
        if self.is_dev {
            DEV_API_URL
        } else {
            RELEASE_API_URL
        }
    }

    pub fn effective_api_url(&self, config: &VibeUsageConfig) -> String {
        resolve_api_url(config.api_url.as_deref(), self.default_api_url()).to_owned()
    }

    pub fn load_api_url(&self) -> String {
        self.effective_api_url(&self.load().unwrap_or_default())
    }

    pub fn load(&self) -> Option<VibeUsageConfig> {
        let raw = fs::read_to_string(self.config_path()).ok()?;
        let value: serde_json::Value = serde_json::from_str(&raw).ok()?;
        Some(VibeUsageConfig::from_json(&value))
    }

    /// Merge-save: only fields that are `Some` are written; every other key
    /// in the existing file (including ones this app doesn't know about —
    /// the file is shared with the CLI, which may add fields) is preserved.
    /// The macOS app rewrites the file with its known-field whitelist and
    /// silently drops `hostname` — we deliberately do NOT replicate that bug.
    ///
    /// It saves wherever the CLI's `saveConfig` can: past a folder in the
    /// file's place, and in place when the file cannot be replaced.
    pub fn save(&self, config: &VibeUsageConfig) -> std::io::Result<()> {
        fs::create_dir_all(&self.config_dir)?;
        let path = self.config_path();
        move_directory_aside(&path)?;

        let mut root = fs::read_to_string(&path)
            .ok()
            .and_then(|raw| serde_json::from_str::<serde_json::Value>(&raw).ok())
            .and_then(|v| match v {
                serde_json::Value::Object(map) => Some(map),
                _ => None,
            })
            .unwrap_or_default();

        if let serde_json::Value::Object(ours) = config.to_json() {
            for (k, v) in ours {
                root.insert(k, v);
            }
        }

        let data = serde_json::to_string_pretty(&serde_json::Value::Object(root))?;
        match atomic_write(&path, data.as_bytes()) {
            // Writing in place empties the file first: on a full disk the
            // login already in it would be lost.
            Err(e) if e.kind() != std::io::ErrorKind::StorageFull => fs::write(&path, data),
            done => done,
        }
    }

    pub fn is_configured(&self) -> bool {
        self.load().and_then(|c| c.api_key).is_some()
    }

    /// 重置配置: delete config AND state.json so the CLI re-uploads from
    /// scratch on next link (state holds incremental-sync hashes; leaving it
    /// behind means a re-linked account would upload nothing).
    pub fn reset(&self) -> std::io::Result<()> {
        let _ = fs::remove_file(self.config_path());
        let _ = fs::remove_file(self.state_path());
        Ok(())
    }

    /// 重置配置 in the native app: like [`reset`](Self::reset), but config.json
    /// keeps [`KEYS_KEPT_ON_RESET`] — this machine's upload hostname and the
    /// Magpie / Kiki cuts. The CLI's `init` keeps these three as well (and
    /// more: `codexExtraHome`, `extraRoots`, which a reset removes). Deleting
    /// them let the next link pick a new hostname or cut and upload part of the
    /// history a second time under other names (vibe-cafe/vibe-usage#163).
    /// The file is deleted when none of them is there, when it cannot be read,
    /// or when the smaller file cannot be written; only if that delete fails
    /// too can the old file, key included, remain.
    /// The frozen Tauri app keeps calling `reset`.
    pub fn reset_keeping_upload_identity(&self) -> std::io::Result<()> {
        let path = self.config_path();
        let kept = fs::read_to_string(&path)
            .ok()
            .and_then(|raw| kept_on_reset(&raw));
        match kept {
            Some(data) => {
                if atomic_write(&path, data.as_bytes()).is_err() {
                    let _ = fs::remove_file(&path);
                }
            }
            None => {
                let _ = fs::remove_file(&path);
            }
        }
        let _ = fs::remove_file(self.state_path());
        Ok(())
    }
}

/// What 重置配置 keeps in config.json (see
/// [`ConfigManager::reset_keeping_upload_identity`]). A per-machine key the CLI
/// adds to config.json later belongs here, and in the Mac app's
/// `ConfigManager.keysKeptOnReset`.
pub const KEYS_KEPT_ON_RESET: [&str; 3] = ["hostname", "kikiStartAt", "magpieStartAt"];

/// The config a reset leaves, or `None` when nothing is to be kept.
fn kept_on_reset(raw: &str) -> Option<String> {
    let serde_json::Value::Object(existing) = serde_json::from_str::<serde_json::Value>(raw).ok()?
    else {
        return None;
    };
    let kept: serde_json::Map<String, serde_json::Value> = existing
        .into_iter()
        .filter(|(key, value)| KEYS_KEPT_ON_RESET.contains(&key.as_str()) && !value.is_null())
        .collect();
    if kept.is_empty() {
        return None;
    }
    serde_json::to_string_pretty(&serde_json::Value::Object(kept)).ok()
}

/// A folder where a file belongs is renamed out of the way as the CLI does it
/// (`moveDirectoryOutOfFilePath`), never deleted: it may hold the user's files.
fn move_directory_aside(path: &Path) -> std::io::Result<()> {
    if !path.is_dir() {
        return Ok(());
    }
    let now = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .unwrap_or_default()
        .as_millis();
    let mut aside = path.as_os_str().to_owned();
    aside.push(format!(".directory-backup-{now}"));
    fs::rename(path, aside)
}

/// Write beside the destination, then replace it in one rename. After a
/// failure the temporary file goes again: the data can hold the API key.
pub fn atomic_write(path: &Path, data: &[u8]) -> std::io::Result<()> {
    let parent = path
        .parent()
        .ok_or_else(|| std::io::Error::other("no parent dir"))?;
    fs::create_dir_all(parent)?;
    let tmp = parent.join(format!(
        ".{}.tmp-{}",
        path.file_name().and_then(|s| s.to_str()).unwrap_or("file"),
        std::process::id()
    ));
    let written = fs::write(&tmp, data).and_then(|()| fs::rename(&tmp, path));
    if written.is_err() {
        let _ = fs::remove_file(&tmp);
    }
    written
}

#[cfg(test)]
mod tests {
    use super::*;
    use tempfile::tempdir;

    #[test]
    fn atomic_write_replaces_an_existing_file() {
        let dir = tempdir().unwrap();
        let path = dir.path().join("settings.json");
        fs::write(&path, br#"{"enabled":false}"#).unwrap();

        atomic_write(&path, br#"{"enabled":true}"#).unwrap();

        assert_eq!(fs::read(&path).unwrap(), br#"{"enabled":true}"#);
    }

    fn names_in(dir: &Path) -> Vec<String> {
        let mut names: Vec<_> = fs::read_dir(dir)
            .unwrap()
            .map(|entry| entry.unwrap().file_name().into_string().unwrap())
            .collect();
        names.sort();
        names
    }

    #[test]
    fn atomic_write_that_fails_leaves_no_temporary_file() {
        let dir = tempdir().unwrap();
        // Written beside it, then the rename is refused: a folder is in the way.
        let path = dir.path().join("settings.json");
        fs::create_dir(&path).unwrap();
        fs::write(path.join("kept.txt"), "kept").unwrap();

        atomic_write(&path, b"vbu_secret").unwrap_err();

        assert_eq!(names_in(dir.path()), ["settings.json"]);
    }

    /// A login the CLI saved, with a field of its own.
    fn save_cli_login(mgr: &ConfigManager) {
        let json = r#"{"apiKey":"vbu_old","codexExtraHome":"D:\\codex"}"#;
        fs::write(mgr.config_path(), json).unwrap();
    }

    fn cli_field(mgr: &ConfigManager) -> String {
        let root: serde_json::Value =
            serde_json::from_slice(&fs::read(mgr.config_path()).unwrap()).unwrap();
        root["codexExtraHome"].as_str().unwrap().into()
    }

    fn login(key: &str) -> VibeUsageConfig {
        VibeUsageConfig {
            api_key: Some(key.into()),
            ..Default::default()
        }
    }

    // The CLI's path-repair.js, by the same name.
    #[test]
    fn save_renames_a_folder_in_the_files_place_and_keeps_its_contents() {
        let dir = tempdir().unwrap();
        let mgr = ConfigManager::with_dir(dir.path().to_path_buf(), false);
        fs::create_dir(mgr.config_path()).unwrap();
        fs::write(mgr.config_path().join("notes.txt"), "kept").unwrap();

        mgr.save(&login("vbu_new")).unwrap();

        assert_eq!(mgr.load().unwrap(), login("vbu_new"));
        let names = names_in(dir.path());
        assert_eq!((names.len(), names[0].as_str()), (2, "config.json"));
        let stamp = names[1]
            .strip_prefix("config.json.directory-backup-")
            .unwrap();
        assert!(
            stamp.len() == 13 && stamp.bytes().all(|b| b.is_ascii_digit()),
            "{stamp}"
        );
        assert_eq!(
            fs::read(dir.path().join(&names[1]).join("notes.txt")).unwrap(),
            b"kept"
        );
    }

    #[cfg(unix)]
    #[test]
    fn save_writes_in_place_when_the_folder_takes_no_new_file() {
        use std::os::unix::fs::PermissionsExt;
        let dir = tempdir().unwrap();
        let mgr = ConfigManager::with_dir(dir.path().to_path_buf(), false);
        save_cli_login(&mgr);
        let mode = |path: &Path, bits| {
            fs::set_permissions(path, fs::Permissions::from_mode(bits)).unwrap();
        };

        mode(dir.path(), 0o555);
        let saved = mgr.save(&login("vbu_new"));
        // Not even in place: the reason comes back and the login stays.
        mode(&mgr.config_path(), 0o444);
        let refused = mgr.save(&login("vbu_lost"));
        mode(dir.path(), 0o755);

        saved.unwrap();
        assert_eq!(
            refused.unwrap_err().kind(),
            std::io::ErrorKind::PermissionDenied
        );
        assert_eq!(mgr.load().unwrap(), login("vbu_new"));
        assert_eq!(cli_field(&mgr), "D:\\codex");
        assert_eq!(names_in(dir.path()), ["config.json"]);
    }

    #[cfg(windows)]
    #[test]
    fn save_writes_in_place_while_another_program_holds_the_file() {
        use std::os::windows::fs::OpenOptionsExt;
        const FILE_SHARE_READ: u32 = 1;
        const FILE_SHARE_WRITE: u32 = 2;
        const ERROR_SHARING_VIOLATION: i32 = 32;
        let dir = tempdir().unwrap();
        let mgr = ConfigManager::with_dir(dir.path().to_path_buf(), false);
        save_cli_login(&mgr);
        let open = |share| {
            fs::OpenOptions::new()
                .read(true)
                .share_mode(share)
                .open(mgr.config_path())
                .unwrap()
        };

        // Without FILE_SHARE_DELETE the file cannot be replaced.
        let held = open(FILE_SHARE_READ | FILE_SHARE_WRITE);
        atomic_write(&mgr.config_path(), b"{}").unwrap_err();
        assert_eq!(mgr.load().unwrap(), login("vbu_old"));
        mgr.save(&login("vbu_new")).unwrap();
        drop(held);
        assert_eq!(mgr.load().unwrap(), login("vbu_new"));

        // Not even in place: the reason comes back and the login stays.
        let held = open(FILE_SHARE_READ);
        let refused = mgr.save(&login("vbu_lost")).unwrap_err();
        drop(held);
        assert_eq!(refused.raw_os_error(), Some(ERROR_SHARING_VIOLATION));
        assert_eq!(mgr.load().unwrap(), login("vbu_new"));
        assert_eq!(cli_field(&mgr), "D:\\codex");
        assert_eq!(names_in(dir.path()), ["config.json"]);
    }

    #[test]
    fn round_trips_camel_case_json() {
        let dir = tempdir().unwrap();
        let mgr = ConfigManager::with_dir(dir.path().to_path_buf(), false);
        let cfg = VibeUsageConfig {
            api_key: Some("vbu_test123".into()),
            api_url: Some(RELEASE_API_URL.into()),
            hostname: Some("my-pc".into()),
            last_sync: None,
        };
        mgr.save(&cfg).unwrap();

        let raw = std::fs::read_to_string(mgr.config_path()).unwrap();
        assert!(raw.contains("\"apiKey\""), "must write camelCase: {raw}");
        assert!(raw.contains("\"apiUrl\""));

        let loaded = mgr.load().unwrap();
        assert_eq!(loaded, cfg);
        assert!(mgr.is_configured());
    }

    #[test]
    fn reads_cli_written_config() {
        let dir = tempdir().unwrap();
        let mgr = ConfigManager::with_dir(dir.path().to_path_buf(), false);
        std::fs::create_dir_all(dir.path()).unwrap();
        let raw = r#"{"apiKey":"vbu_abc","apiUrl":"https://vibecafe.ai","hostname":"host-1"}"#;
        std::fs::write(mgr.config_path(), raw).unwrap();
        let cfg = mgr.load().unwrap();
        assert_eq!(cfg.api_key.as_deref(), Some("vbu_abc"));
        assert_eq!(cfg.hostname.as_deref(), Some("host-1"));
        assert_eq!(mgr.effective_api_url(&cfg), "https://vibefriends.com");
        assert_eq!(mgr.load_api_url(), "https://vibefriends.com");
        assert_eq!(std::fs::read_to_string(mgr.config_path()).unwrap(), raw);
    }

    #[test]
    fn save_preserves_unknown_fields() {
        let dir = tempdir().unwrap();
        let mgr = ConfigManager::with_dir(dir.path().to_path_buf(), false);
        std::fs::create_dir_all(dir.path()).unwrap();
        // CLI wrote hostname + a hypothetical future field.
        std::fs::write(
            mgr.config_path(),
            r#"{"apiKey":"vbu_old","hostname":"cli-host","futureField":{"x":1}}"#,
        )
        .unwrap();

        // App relinks: updates apiKey/apiUrl only.
        mgr.save(&VibeUsageConfig {
            api_key: Some("vbu_new".into()),
            api_url: Some(RELEASE_API_URL.into()),
            ..Default::default()
        })
        .unwrap();

        let raw: serde_json::Value =
            serde_json::from_str(&std::fs::read_to_string(mgr.config_path()).unwrap()).unwrap();
        assert_eq!(raw["apiKey"], "vbu_new");
        assert_eq!(raw["hostname"], "cli-host", "CLI-owned field must survive");
        assert_eq!(raw["futureField"]["x"], 1, "unknown fields must survive");
    }

    #[test]
    fn dev_state_path_is_split() {
        let dir = tempdir().unwrap();
        let prod = ConfigManager::with_dir(dir.path().to_path_buf(), false);
        let dev = ConfigManager::with_dir(dir.path().to_path_buf(), true);
        assert!(prod.state_path().ends_with("state.json"));
        assert!(dev.state_path().ends_with("state.dev.json"));
    }

    #[test]
    fn reset_removes_config_and_state() {
        let dir = tempdir().unwrap();
        let mgr = ConfigManager::with_dir(dir.path().to_path_buf(), false);
        mgr.save(&VibeUsageConfig {
            api_key: Some("vbu_x".into()),
            ..Default::default()
        })
        .unwrap();
        std::fs::write(mgr.state_path(), "{}").unwrap();
        mgr.reset().unwrap();
        assert!(!mgr.config_path().exists());
        assert!(!mgr.state_path().exists());
    }

    // vibe-cafe/vibe-usage#163
    #[test]
    fn reset_keeping_upload_identity_keeps_only_hostname_and_cuts() {
        let dir = tempdir().unwrap();
        let mgr = ConfigManager::with_dir(dir.path().to_path_buf(), false);
        std::fs::write(
            mgr.config_path(),
            r#"{"apiKey":"vbu_old","apiUrl":"https://vibefriends.com","hostname":"my-pc",
                "magpieStartAt":"none","kikiStartAt":"2026-11-20T08:30:00.000Z",
                "codexExtraHome":"D:\\codex","extraRoots":{"codex":["D:\\orca"]},
                "lastUploadProject":true,"futureField":{"x":1}}"#,
        )
        .unwrap();
        std::fs::write(mgr.state_path(), "{}").unwrap();

        mgr.reset_keeping_upload_identity().unwrap();

        let kept: serde_json::Value =
            serde_json::from_str(&std::fs::read_to_string(mgr.config_path()).unwrap()).unwrap();
        assert_eq!(
            kept,
            serde_json::json!({
                "hostname": "my-pc",
                "magpieStartAt": "none",
                "kikiStartAt": "2026-11-20T08:30:00.000Z",
            })
        );
        assert!(!mgr.is_configured(), "the key must go");
        assert!(!mgr.state_path().exists());

        // Linking again (device_link::configure) merges into what was kept.
        let mut relinked = mgr.load().unwrap();
        relinked.api_key = Some("vbu_new".into());
        relinked.api_url = Some(RELEASE_API_URL.into());
        mgr.save(&relinked).unwrap();
        let raw: serde_json::Value =
            serde_json::from_str(&std::fs::read_to_string(mgr.config_path()).unwrap()).unwrap();
        assert_eq!(raw["apiKey"], "vbu_new");
        assert_eq!(raw["hostname"], "my-pc");
        assert_eq!(raw["magpieStartAt"], "none");
        assert_eq!(raw["kikiStartAt"], "2026-11-20T08:30:00.000Z");
    }

    #[test]
    fn reset_keeping_upload_identity_deletes_a_config_with_nothing_to_keep() {
        let dir = tempdir().unwrap();
        let mgr = ConfigManager::with_dir(dir.path().to_path_buf(), false);
        for raw in [
            r#"{"apiKey":"vbu_x","apiUrl":"https://vibefriends.com"}"#,
            r#"{"apiKey":"vbu_x","magpieStartAt":null}"#,
            "not json",
            "[]",
        ] {
            std::fs::write(mgr.config_path(), raw).unwrap();
            std::fs::write(mgr.state_path(), "{}").unwrap();
            mgr.reset_keeping_upload_identity().unwrap();
            assert!(!mgr.config_path().exists(), "{raw}");
            assert!(!mgr.state_path().exists(), "{raw}");
        }
        // Nothing there stays nothing.
        mgr.reset_keeping_upload_identity().unwrap();
        assert!(!mgr.config_path().exists());
    }

    #[test]
    fn dev_mode_uses_dev_file() {
        let dir = tempdir().unwrap();
        let mgr = ConfigManager::with_dir(dir.path().to_path_buf(), true);
        assert_eq!(mgr.config_file_name(), "config.dev.json");
        assert_eq!(mgr.default_api_url(), DEV_API_URL);
    }

    #[test]
    fn missing_url_uses_the_build_default_or_the_device_request_server() {
        let dir = tempdir().unwrap();
        for (dev, expected) in [
            (false, "https://vibefriends.com"),
            (true, "http://localhost:3000"),
        ] {
            let mgr = ConfigManager::with_dir(dir.path().to_owned(), dev);
            assert_eq!(mgr.load_api_url(), expected);
            assert!(!mgr.config_path().exists());
            std::fs::write(mgr.config_path(), r#"{"apiKey":"vbu_test"}"#).unwrap();
            assert_eq!(mgr.load_api_url(), expected);
        }
        let request_server = "https://self.test/App/";
        for missing in [None, Some("")] {
            assert_eq!(resolve_api_url(missing, request_server), request_server);
        }
    }

    #[test]
    fn only_legacy_production_roots_are_mapped() {
        for legacy in ["HTTPS://ViBeCaFe.Ai///", "https://WWW.VIBECAFE.AI/"] {
            assert_eq!(
                resolve_api_url(Some(legacy), DEV_API_URL),
                "https://vibefriends.com"
            );
        }
        for custom in [
            DEV_API_URL,
            "https://Self.test/Team/",
            "https://vibefriends.com/",
            "http://vibecafe.ai",
            "https://vibecafe.ai:8443",
            "https://vibecafe.ai/team/",
            "https://vibecafe.ai.example/",
            "https://vibecafe.ai@other.test",
            "https://vibecafe.ai?tenant=1",
        ] {
            assert_eq!(resolve_api_url(Some(custom), RELEASE_API_URL), custom);
        }
    }

    #[test]
    fn verification_preserves_the_server_supplied_route_and_code() {
        assert_eq!(
            verification_url(
                RELEASE_API_URL,
                "HTTPS://WWW.VIBECAFE.AI/link/Approve?code=A%2BB&x=2#ok"
            ),
            "https://vibefriends.com/link/Approve?code=A%2BB&x=2#ok"
        );
        for custom in [
            "http://localhost:3000/approve?a=b",
            "https://vibecafe.ai.example/link",
        ] {
            assert_eq!(verification_url(RELEASE_API_URL, custom), custom);
        }
        let tenant_approval = "https://vibecafe.ai/tenant/approve?code=ABC";
        assert_eq!(
            verification_url("https://vibecafe.ai/tenant", tenant_approval),
            tenant_approval
        );
    }
}
