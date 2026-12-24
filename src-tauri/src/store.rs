use std::collections::BTreeMap;
use std::fs;
use std::path::PathBuf;
use std::sync::Mutex;

use serde::{Deserialize, Serialize};

use crate::models::{ActivityDay, ActivityMetrics, AppSettings, HistoryEntry, SettingsEnvelope};
use crate::state::AppState;
use crate::util::{app_data_dir, atomic_write, date_key, now_iso, read_json, write_json};

pub const THEME_NAMES: [&str; 15] = [
    "Lamplight",
    "Obsidian Gold",
    "Oasis",
    "Dawn Sand",
    "Midnight Champagne",
    "Blue",
    "Black",
    "White",
    "Beige",
    "Espresso",
    "Rose Noir",
    "Pure Black",
    "Emerald",
    "Purple",
    "Crimson",
];

const EXTRA_THEMES: [&str; 1] = ["Teal"];

pub fn resolve_theme(name: &str) -> String {
    let trimmed = name.trim();
    if trimmed.eq_ignore_ascii_case("Polar Navy") {
        return "Midnight Champagne".into();
    }
    for t in THEME_NAMES.iter().chain(EXTRA_THEMES.iter()) {
        if t.eq_ignore_ascii_case(trimmed) {
            return (*t).to_string();
        }
    }
    "Midnight Champagne".into()
}

fn settings_path() -> PathBuf {
    app_data_dir().join("settings.json")
}

/// True when the old C#/WPF edition has settings in one of the per-user
/// locations its SettingsService used. A fresh installation has neither, so
/// the one-time Rust-port notice is only shown to people upgrading from it.
pub fn legacy_wpf_settings_exist() -> bool {
    for var in ["LOCALAPPDATA", "APPDATA"] {
        let Some(base) = std::env::var_os(var) else {
            continue;
        };
        let dir = PathBuf::from(base).join("PolarUninstallerWPF-Development");
        for name in ["settings.json", "settings.json.bak"] {
            if dir.join(name).is_file() {
                return true;
            }
        }
    }
    false
}

fn sys_language_is_arabic() -> bool {
    let langid = crate::winapi::user_default_language();
    (langid & 0x03FF) == 0x0001
}

pub fn load_settings_inner(state: &AppState) -> SettingsEnvelope {
    let path = settings_path();
    let bak = path.with_extension("json.bak");
    let had_stored = path.exists() || bak.exists();
    let mut load_error: Option<String> = None;
    for candidate in [&path, &bak] {
        if !candidate.exists() {
            continue;
        }
        match fs::read_to_string(candidate) {
            Ok(raw) if raw.len() <= 1024 * 1024 => match serde_json::from_str::<AppSettings>(&raw) {
                Ok(mut s) => {
                    let normalized = resolve_theme(&s.theme);
                    if normalized != s.theme {
                        if s.theme.eq_ignore_ascii_case("Polar Navy") && candidate == &path {
                            s.theme = normalized.clone();
                            if let Ok(text) = serde_json::to_string(&s) {
                                let _ = atomic_write(&path, &text);
                            }
                        } else {
                            s.theme = normalized;
                        }
                    }
                    if candidate == &bak {
                        load_error = Some("Recovered settings from backup.".into());
                    }
                    if let Ok(mut guard) = state.settings.lock() {
                        *guard = s.clone();
                    }
                    return SettingsEnvelope {
                        settings: s,
                        load_error,
                        had_stored,
                    };
                }
                Err(e) => {
                    load_error = Some(format!("Settings could not be read: {}", e));
                }
            },
            Ok(_) => load_error = Some("Settings file is too large.".into()),
            Err(e) => load_error = Some(e.to_string()),
        }
    }
    let defaults = AppSettings {
        arabic: !had_stored && sys_language_is_arabic(),
        ..AppSettings::default()
    };
    if let Ok(mut guard) = state.settings.lock() {
        *guard = defaults.clone();
    }
    SettingsEnvelope {
        settings: defaults,
        load_error,
        had_stored,
    }
}

pub fn save_settings_inner(state: &AppState, mut settings: AppSettings) -> Result<AppSettings, String> {
    settings.theme = resolve_theme(&settings.theme);
    let path = settings_path();
    if path.exists() {
        if let Ok(previous) = fs::read(&path) {
            let _ = atomic_write(&path.with_extension("json.bak"), &String::from_utf8_lossy(&previous));
        }
    }
    let raw = serde_json::to_string_pretty(&settings).map_err(|e| e.to_string())?;
    atomic_write(&path, &raw).map_err(|e| format!("Settings could not be saved: {}", e))?;
    if let Ok(mut guard) = state.settings.lock() {
        *guard = settings.clone();
    }
    Ok(settings)
}

#[derive(Serialize, Deserialize, Default, Clone)]
struct SpaceFreedFile {
    #[serde(default)]
    entries: BTreeMap<String, u64>,
}

fn space_freed_path() -> PathBuf {
    app_data_dir().join("space-freed.json")
}

pub fn add_space_freed(key: &str, bytes: u64) -> u64 {
    if bytes == 0 {
        return space_freed_total();
    }
    let path = space_freed_path();
    let mut data: SpaceFreedFile = read_json(&path).unwrap_or_default();
    data.entries.insert(key.to_string(), bytes);
    let _ = write_json(&path, &data);
    space_freed_total()
}

pub fn space_freed_total() -> u64 {
    let data: SpaceFreedFile = read_json(&space_freed_path()).unwrap_or_default();
    data.entries.values().sum()
}

fn history_path() -> PathBuf {
    app_data_dir().join("history.json")
}

pub fn load_history() -> Vec<HistoryEntry> {
    let mut entries: Vec<HistoryEntry> = read_json(&history_path()).unwrap_or_default();
    entries.sort_by(|a, b| b.removed_at.cmp(&a.removed_at));
    entries
}

pub fn save_history(entries: &[HistoryEntry]) {
    let _ = write_json(&history_path(), &entries.to_vec());
}

pub fn add_history(entry: HistoryEntry) {
    let mut entries = load_history();
    entries.retain(|e| e.operation_id != entry.operation_id);
    entries.insert(0, entry);
    if entries.len() > 500 {
        entries.truncate(500);
    }
    save_history(&entries);
}

pub fn remove_history_entry(operation_id: &str) -> Vec<HistoryEntry> {
    let mut entries = load_history();
    entries.retain(|e| e.operation_id != operation_id);
    save_history(&entries);
    entries
}

/// Persists a late-resolved logo for an older history entry so later loads do
/// not need to resolve it again (and survive the source files disappearing).
pub fn replace_history_icon(operation_id: &str, data_url: &str) -> bool {
    if operation_id.is_empty() || data_url.is_empty() {
        return false;
    }
    let mut entries = load_history();
    let mut changed = false;
    for entry in entries.iter_mut() {
        if entry.operation_id == operation_id {
            if entry.icon_data_url.as_deref() != Some(data_url) {
                entry.icon_data_url = Some(data_url.to_string());
                changed = true;
            }
            break;
        }
    }
    if changed {
        save_history(&entries);
    }
    changed
}

/// Fills in missing sizes for older history entries where possible.
pub fn refresh_history_sizes() -> Vec<HistoryEntry> {
    let mut entries = load_history();
    let mut changed = false;
    for entry in entries.iter_mut() {
        if entry.size_bytes.is_none() {
            if !entry.location.is_empty() {
                let path = std::path::Path::new(&entry.location);
                if path.exists() && path.is_dir() {
                    let (bytes, _, _) = crate::util::dir_size(path);
                    if bytes > 0 {
                        entry.size_bytes = Some(bytes);
                        changed = true;
                    }
                }
            }
        }
    }
    if changed {
        save_history(&entries);
    }
    entries
}

// ---------- activity metrics ----------

fn metrics_path() -> PathBuf {
    app_data_dir().join("activity-metrics.json")
}

pub fn load_metrics() -> ActivityMetrics {
    read_json::<ActivityMetrics>(&metrics_path()).unwrap_or_default()
}

pub fn record_activity(open: bool) -> ActivityMetrics {
    let path = metrics_path();
    let mut metrics = load_metrics();
    if open {
        metrics.opens += 1;
    } else {
        metrics.clicks += 1;
    }
    let today = date_key();
    if let Some(day) = metrics.days.iter_mut().find(|d| d.date == today) {
        if open {
            day.opens += 1;
        } else {
            day.clicks += 1;
        }
    } else {
        metrics.days.push(ActivityDay {
            date: today,
            opens: if open { 1 } else { 0 },
            clicks: if open { 0 } else { 1 },
        });
        if metrics.days.len() > 60 {
            let excess = metrics.days.len() - 60;
            metrics.days.drain(0..excess);
        }
    }
    if metrics.days.len() > 60 {
        let excess = metrics.days.len() - 60;
        metrics.days.drain(0..excess);
    }
    let _ = write_json(&path, &metrics);
    metrics
}

pub fn diagnostic_log(message: &str) {
    let dir = crate::util::diagnostic_dir();
    let _ = fs::create_dir_all(&dir);
    let path = dir.join("activity.log");
    if let Ok(mut file) = fs::OpenOptions::new().create(true).append(true).open(path) {
        use std::io::Write;
        let _ = writeln!(file, "{} {}", now_iso(), message);
    }
}

pub struct StoreState(pub Mutex<()>);
