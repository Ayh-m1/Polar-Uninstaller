use std::fs;
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::{Child, Command};
use std::time::{Duration, Instant};

use serde::Serialize;
use serde_json::Value;
use winreg::enums::{
    HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_ALL_ACCESS, KEY_READ, KEY_WOW64_32KEY,
    KEY_WOW64_64KEY,
};
use winreg::RegKey;

use crate::models::{
    ActionResult, CleanupOutcome, HistoryEntry, LeftoverItem, LeftoverScan, Program,
    UninstallOptions, UninstallOutcome,
};
use crate::quarantine;
use crate::state::AppState;
use crate::store;
use crate::store::add_space_freed;
use crate::util::{
    dir_size, expand_env, fnv1a, force_remove_path, is_protected_or_ancestor, is_protected_root,
    now_iso, run_powershell, CREATE_NO_WINDOW,
};
use crate::winapi;

#[derive(Serialize, Clone)]
#[serde(rename_all = "camelCase")]
pub struct ProcessInfo {
    pub id: u32,
    pub name: String,
    pub path: String,
}

fn split_reg_path(path: &str) -> Option<(RegKey, String)> {
    let upper = path.to_ascii_uppercase();
    if upper.starts_with("HKLM\\") {
        Some((RegKey::predef(HKEY_LOCAL_MACHINE), path[5..].to_string()))
    } else if upper.starts_with("HKCU\\") {
        Some((RegKey::predef(HKEY_CURRENT_USER), path[5..].to_string()))
    } else if upper.starts_with("HKEY_LOCAL_MACHINE\\") {
        Some((RegKey::predef(HKEY_LOCAL_MACHINE), path[19..].to_string()))
    } else if upper.starts_with("HKEY_CURRENT_USER\\") {
        Some((RegKey::predef(HKEY_CURRENT_USER), path[18..].to_string()))
    } else {
        None
    }
}

/// Maps a logical `SOFTWARE\...` path in the 32-bit HKLM view to the physical
/// `SOFTWARE\WOW6432Node\...` path that 64-bit registry APIs can open, delete
/// and export without losing the view.
fn wow6432_path(sub: &str) -> Option<String> {
    let lower = sub.to_ascii_lowercase();
    if lower.starts_with("software\\") && !lower.starts_with("software\\wow6432node\\") {
        Some(format!("SOFTWARE\\WOW6432Node\\{}", &sub["software\\".len()..]))
    } else {
        None
    }
}

fn hive_name_for(path: &str) -> Option<&'static str> {
    let upper = path.to_ascii_uppercase();
    if upper.starts_with("HKLM\\") || upper.starts_with("HKEY_LOCAL_MACHINE\\") {
        Some("HKLM")
    } else if upper.starts_with("HKCU\\") || upper.starts_with("HKEY_CURRENT_USER\\") {
        Some("HKCU")
    } else {
        None
    }
}

/// Finds which registry view actually holds this key. Returns `None` when the
/// key is absent from both views.
fn registry_view_for_key(path: &str) -> Option<u32> {
    let (root, sub) = split_reg_path(path)?;
    if sub.is_empty() {
        return None;
    }
    match root.open_subkey_with_flags(&sub, KEY_READ | KEY_WOW64_64KEY) {
        Ok(_) => return Some(KEY_WOW64_64KEY),
        Err(error) if error.kind() != std::io::ErrorKind::NotFound => {
            return Some(KEY_WOW64_64KEY)
        }
        Err(_) => {}
    }
    match root.open_subkey_with_flags(&sub, KEY_READ | KEY_WOW64_32KEY) {
        Ok(_) => return Some(KEY_WOW64_32KEY),
        Err(error) if error.kind() != std::io::ErrorKind::NotFound => {
            return Some(KEY_WOW64_32KEY)
        }
        Err(_) => {}
    }
    None
}

/// Resolves an existing key to the physical path (including `WOW6432Node`
/// when it only exists in the 32-bit view) so backup, removal and redirect
/// detection all target the exact key that was scanned.
fn canonical_reg_path(path: &str) -> String {
    let Some((_, sub)) = split_reg_path(path) else {
        return path.to_string();
    };
    if registry_view_for_key(path) == Some(KEY_WOW64_32KEY) {
        if let (Some(hive), Some(physical)) = (hive_name_for(path), wow6432_path(&sub)) {
            if hive == "HKLM" {
                return format!("{}\\{}", hive, physical);
            }
        }
    }
    path.to_string()
}

/// Returns the registry path of the same registration in the other HKLM
/// view (`SOFTWARE\...` <-> `SOFTWARE\WOW6432Node\...`), when applicable.
fn reg_twin_path(path: &str) -> Option<String> {
    if hive_name_for(path)? != "HKLM" {
        return None;
    }
    let (_, sub) = split_reg_path(path)?;
    let lower = sub.to_ascii_lowercase();
    if let Some(rest) = lower.strip_prefix("software\\wow6432node\\") {
        if rest.is_empty() {
            return None;
        }
        let original_rest = &sub["software\\wow6432node\\".len()..];
        return Some(format!("HKLM\\SOFTWARE\\{}", original_rest));
    }
    let physical = wow6432_path(&sub)?;
    Some(format!("HKLM\\{}", physical))
}

/// Lowercase registry subkey with the 32-bit `WOW6432Node` marker removed,
/// so the same logical key has one canonical spelling for safety checks.
fn logical_reg_subkey(sub: &str) -> Option<String> {
    let trimmed = sub.trim().trim_matches('\\').to_ascii_lowercase();
    if trimmed == "software" {
        return Some("software".into());
    }
    let rest = trimmed.strip_prefix("software\\")?;
    if rest == "wow6432node" {
        return Some("software\\wow6432node".into());
    }
    if let Some(after) = rest.strip_prefix("wow6432node\\") {
        if after.is_empty() {
            return Some("software\\wow6432node".into());
        }
        return Some(format!("software\\{}", after));
    }
    Some(format!("software\\{}", rest))
}

const PROTECTED_REGISTRY_ANCHORS: &[&str] = &[
    "software\\classes",
    "software\\clients",
    "software\\microsoft",
    "software\\microsoft\\windows",
    "software\\microsoft\\windows\\currentversion",
    "software\\microsoft\\windows\\currentversion\\app paths",
    "software\\microsoft\\windows\\currentversion\\explorer",
    "software\\microsoft\\windows\\currentversion\\policies",
    "software\\microsoft\\windows\\currentversion\\run",
    "software\\microsoft\\windows\\currentversion\\runonce",
    "software\\microsoft\\windows\\currentversion\\uninstall",
    "software\\microsoft\\windows nt",
    "software\\policies",
    "software\\registeredapplications",
    "software\\wow6432node",
];

/// Only application-owned keys below `Software` that are not themselves a
/// shared Windows anchor (or an ancestor of one) may be deleted.
fn registry_key_safe_to_delete(path: &str) -> bool {
    if path.contains('\0') {
        return false;
    }
    let Some((_, sub)) = split_reg_path(path) else {
        return false;
    };
    let Some(logical) = logical_reg_subkey(&sub) else {
        return false;
    };
    let logical = logical.trim_end_matches('\\');
    let parts: Vec<&str> = logical.split('\\').collect();
    if parts.len() < 2
        || parts
            .iter()
            .any(|part| part.is_empty() || *part == "." || *part == "..")
    {
        return false;
    }
    if logical == "software" {
        return false;
    }
    !PROTECTED_REGISTRY_ANCHORS.iter().any(|anchor| {
        *anchor == logical || anchor.starts_with(&format!("{}\\", logical))
    })
}

fn registry_value_safe_to_delete(key_path: &str, value_name: &str) -> bool {
    if value_name.is_empty() || value_name.contains('\0') {
        return false;
    }
    let Some((_, sub)) = split_reg_path(key_path) else {
        return false;
    };
    let Some(logical) = logical_reg_subkey(&sub) else {
        return false;
    };
    matches!(
        logical.trim_end_matches('\\'),
        "software\\microsoft\\windows\\currentversion\\run"
            | "software\\microsoft\\windows\\currentversion\\runonce"
    )
}

pub fn reg_key_exists(path: &str) -> bool {
    let Some((root, sub)) = split_reg_path(path) else {
        return false;
    };
    if sub.is_empty() {
        return false;
    }
    root.open_subkey_with_flags(&sub, KEY_READ).is_ok()
        || root
            .open_subkey_with_flags(&sub, KEY_READ | KEY_WOW64_32KEY)
            .is_ok()
}

/// Access-denied or an unreadable key is reported as present so verification
/// never mistakes a permission error for a completed removal.
fn registry_key_present(path: &str) -> bool {
    let Some((root, sub)) = split_reg_path(path) else {
        return false;
    };
    if sub.is_empty() {
        return false;
    }
    for flags in [KEY_READ | KEY_WOW64_64KEY, KEY_READ | KEY_WOW64_32KEY] {
        match root.open_subkey_with_flags(&sub, flags) {
            Ok(_) => return true,
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => continue,
            Err(_) => return true,
        }
    }
    false
}

fn delete_reg_key(path: &str) -> Result<(), String> {
    let Some((root, sub)) = split_reg_path(path) else {
        return Err("Unsupported registry path.".into());
    };
    let trimmed = sub.trim_end_matches('\\');
    if let Some((parent, leaf)) = trimmed.rsplit_once('\\') {
        if let Ok(parent_key) = root.open_subkey_with_flags(parent, KEY_ALL_ACCESS) {
            if parent_key.delete_subkey_all(leaf).is_ok() {
                return Ok(());
            }
        }
    }
    let mut cmd = Command::new("reg.exe");
    cmd.args(["delete", path, "/f"]).creation_flags(CREATE_NO_WINDOW);
    match cmd.output() {
        Ok(output) if output.status.success() => Ok(()),
        Ok(output) => Err(String::from_utf8_lossy(&output.stderr).trim().to_string()),
        Err(e) => Err(e.to_string()),
    }
}

fn delete_reg_value(path: &str, value_name: &str) -> Result<(), String> {
    let Some((root, sub)) = split_reg_path(path) else {
        return Err("Unsupported registry path.".into());
    };
    let trimmed = sub.trim_end_matches('\\');
    match root.open_subkey_with_flags(trimmed, KEY_ALL_ACCESS) {
        Ok(key) => {
            if key.delete_value(value_name).is_ok() {
                return Ok(());
            }
        }
        Err(_) => {}
    }
    let mut cmd = Command::new("reg.exe");
    cmd.args(["delete", path, "/v", value_name, "/f"])
        .creation_flags(CREATE_NO_WINDOW);
    match cmd.output() {
        Ok(output) if output.status.success() => Ok(()),
        Ok(output) => Err(String::from_utf8_lossy(&output.stderr).trim().to_string()),
        Err(e) => Err(e.to_string()),
    }
}

fn ps_quote(value: &str) -> String {
    value.replace('\'', "''")
}

fn package_installed(package_full_name: &str) -> bool {
    crate::inventory::store_package_registered(package_full_name)
}

fn dir_has_content(path: &Path) -> bool {
    match fs::read_dir(path) {
        Ok(mut entries) => entries.next().is_some(),
        Err(_) => path.exists(),
    }
}

fn location_has_remaining(location: &str) -> bool {
    let trimmed = location.trim();
    if trimmed.is_empty() {
        return false;
    }
    let path = Path::new(trimmed);
    match fs::metadata(path) {
        Ok(meta) => {
            if meta.is_dir() {
                dir_has_content(path)
            } else {
                meta.len() > 0
            }
        }
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => false,
        Err(_) => path.exists(),
    }
}

fn uninstall_manifest_path(program: &Program) -> Option<PathBuf> {
    let loc = Path::new(&program.location);
    let common = loc.parent()?;
    let steamapps = common.parent()?;
    Some(steamapps.join(format!("appmanifest_{}.acf", program.app_id)))
}

fn steam_app_id(program: &Program) -> String {
    if !program.app_id.trim().is_empty() {
        return program.app_id.trim().to_string();
    }
    let id = program.identifier.trim();
    let lower = id.to_lowercase();
    if lower.starts_with("steam:") {
        id[6..].trim().to_string()
    } else {
        String::new()
    }
}

fn steam_manifest_present(program: &Program) -> bool {
    if let Some(path) = uninstall_manifest_path(program) {
        if path.is_file() {
            return true;
        }
    }
    let app_id = steam_app_id(program);
    if app_id.is_empty() || !app_id.chars().all(|c| c.is_ascii_digit()) {
        return false;
    }
    let manifest = format!("appmanifest_{}.acf", app_id);
    for library in crate::inventory::steam_library_dirs() {
        if library.join("steamapps").join(&manifest).is_file() {
            return true;
        }
    }
    false
}

#[cfg(test)]
fn normalize_path_key(value: &str) -> String {
    expand_env(value.trim())
        .trim()
        .trim_matches('"')
        .replace('/', "\\")
        .trim_end_matches('\\')
        .to_lowercase()
}

#[cfg(test)]
fn epic_manifest_present_in(dir: &Path, app_name: &str, location: &str) -> bool {
    let entries = match fs::read_dir(dir) {
        Ok(entries) => entries,
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => return false,
        // An unreadable manifest folder cannot prove the install record is gone.
        Err(_) => return true,
    };
    let expected_location = normalize_path_key(location);
    for entry in entries.flatten() {
        let path = entry.path();
        if path.extension().map(|e| e.to_string_lossy().to_lowercase()).as_deref() != Some("item") {
            continue;
        }
        let Ok(raw) = fs::read_to_string(&path) else {
            // A locked/unreadable manifest of a launching game must fail closed.
            return true;
        };
        let Ok(value) = serde_json::from_str::<Value>(&raw) else {
            continue;
        };
        let item_app = value.get("AppName").and_then(|v| v.as_str()).unwrap_or("").trim();
        let item_location = value
            .get("InstallLocation")
            .and_then(|v| v.as_str())
            .unwrap_or("")
            .trim();
        let app_matches = !app_name.trim().is_empty() && item_app.eq_ignore_ascii_case(app_name.trim());
        let location_matches =
            !expected_location.is_empty() && normalize_path_key(item_location) == expected_location;
        if app_matches || location_matches {
            return true;
        }
    }
    false
}

#[cfg(test)]
fn epic_app_name(program: &Program) -> String {
    if !program.app_id.trim().is_empty() {
        return program.app_id.trim().to_string();
    }
    let id = program.identifier.trim();
    let lower = id.to_lowercase();
    if lower.starts_with("epic:") {
        id[5..].trim().to_string()
    } else {
        String::new()
    }
}

fn store_packages(program: &Program) -> Vec<String> {
    let mut packages: Vec<String> = Vec::new();
    let mut push = |value: &str| {
        let trimmed = value.trim();
        if !trimmed.is_empty()
            && !packages.iter().any(|existing: &String| existing.eq_ignore_ascii_case(trimmed))
        {
            packages.push(trimmed.to_string());
        }
    };
    push(&program.package_full_name);
    for extra in &program.extra_packages {
        push(extra);
    }
    packages
}

fn identifier_value<'a>(program: &'a Program, prefix: &str) -> Option<&'a str> {
    let id = program.identifier.trim();
    if id.len() > prefix.len() && id[..prefix.len()].eq_ignore_ascii_case(prefix) {
        let value = id[prefix.len()..].trim();
        if !value.is_empty() {
            return Some(value);
        }
    }
    None
}

/// Classifies a row as belonging to one of the supported game launchers by
/// its verified source or launcher-product identifier prefix.
fn launcher_kind(program: &Program) -> Option<&'static str> {
    let source = program.source.trim();
    if source.eq_ignore_ascii_case("Steam") {
        return Some("steam");
    }
    if source.eq_ignore_ascii_case("Epic Games") {
        return Some("epic");
    }
    if source.eq_ignore_ascii_case("Ubisoft") {
        return Some("ubisoft");
    }
    if source.eq_ignore_ascii_case("EA") {
        return Some("ea");
    }
    if source.eq_ignore_ascii_case("Battle.net") {
        return Some("battlenet");
    }
    if source.eq_ignore_ascii_case("Rockstar Games") {
        return Some("rockstar");
    }
    if source.eq_ignore_ascii_case("GOG") {
        return Some("gog");
    }
    if source.eq_ignore_ascii_case("Riot Games") {
        return Some("riot");
    }
    let id = program.identifier.trim();
    for (prefix, kind) in [
        ("steam:", "steam"),
        ("epic:", "epic"),
        ("ubisoft:", "ubisoft"),
        ("ea:", "ea"),
        ("battlenet:", "battlenet"),
        ("rockstar:", "rockstar"),
        ("gog:", "gog"),
        ("riot:", "riot"),
    ] {
        if id.len() > prefix.len() && id[..prefix.len()].eq_ignore_ascii_case(prefix) {
            return Some(kind);
        }
    }
    None
}

fn launcher_record_removed_message(kind: &str, folder_remaining: bool) -> String {
    let launcher = match kind {
        "steam" => "Steam",
        "epic" => "Epic Games",
        "ubisoft" => "Ubisoft Connect",
        "ea" => "EA app",
        "battlenet" => "Battle.net",
        "rockstar" => "Rockstar Games Launcher",
        "gog" => "GOG",
        "riot" => "Riot Client",
        _ => "the launcher",
    };
    if folder_remaining {
        format!(
            "{} removed the installation record. Remaining game files are listed as leftovers.",
            launcher
        )
    } else {
        format!("The {} installation record and game files were removed.", launcher)
    }
}

/// Checks whether the application is really gone.
pub fn verify_removed(program: &Program) -> (bool, String) {
    if is_store_program(program) {
        let packages = store_packages(program);
        if packages.is_empty() {
            return (false, "The package registration is unknown.".into());
        }
        for package in &packages {
            if package_installed(package) {
                return (false, "The Microsoft Store package is still installed.".into());
            }
        }
        return (true, "The package is no longer registered.".into());
    }
    match launcher_kind(program) {
        Some("steam") => {
            if steam_manifest_present(program) {
                return (
                    false,
                    "The game is still listed in Steam. Finish the uninstall in Steam, then re-check.".into(),
                );
            }
            // Steam removes the appmanifest atomically before/while it deletes the
            // payload. Once the launcher record is gone the removal is verified;
            // any payload still on disk is reported as a leftover for cleanup.
            if location_has_remaining(&program.location) {
                return (
                    true,
                    "Steam removed the installation record. Remaining game files are listed as leftovers.".into(),
                );
            }
            return (
                true,
                "The Steam installation record and game files were removed.".into(),
            );
        }
        Some("epic") => {
            match crate::launchers::epic_installation_present(program) {
                Err(_) => {
                    return (
                        false,
                        "The Epic Games installation records could not be read; removal cannot be confirmed.".into(),
                    )
                }
                Ok(true) => {
                    return (
                        false,
                        "Epic Games still lists this installation. Finish the uninstall in Epic Games Launcher, then re-check.".into(),
                    )
                }
                Ok(false) => {
                    let folder = location_has_remaining(&program.location);
                    return (true, launcher_record_removed_message("epic", folder));
                }
            }
        }
        Some("ubisoft") => {
            let Some(id) = identifier_value(program, "ubisoft:") else {
                return (
                    false,
                    "The Ubisoft product identity is missing; removal cannot be confirmed.".into(),
                );
            };
            if crate::launchers::ubisoft_install_present(id)
                || registry_key_present(&program.registry_key)
            {
                return (
                    false,
                    "Ubisoft Connect still records this installation. Finish the uninstall in Ubisoft Connect, then re-check.".into(),
                );
            }
            let folder = location_has_remaining(&program.location);
            return (true, launcher_record_removed_message("ubisoft", folder));
        }
        Some("rockstar") => {
            let Some(name) = identifier_value(program, "rockstar:") else {
                return (
                    false,
                    "The Rockstar Games product identity is missing; removal cannot be confirmed.".into(),
                );
            };
            if crate::launchers::rockstar_install_present(name)
                || registry_key_present(&program.registry_key)
            {
                return (
                    false,
                    "Rockstar Games Launcher still records this installation. Finish the uninstall, then re-check.".into(),
                );
            }
            let folder = location_has_remaining(&program.location);
            return (true, launcher_record_removed_message("rockstar", folder));
        }
        Some("battlenet") => {
            let uid = identifier_value(program, "battlenet:").unwrap_or("");
            if uid.is_empty() && program.location.trim().is_empty() {
                return (
                    false,
                    "The Battle.net product identity is missing; removal cannot be confirmed.".into(),
                );
            }
            if crate::launchers::battlenet_present(uid, &program.location)
                || registry_key_present(&program.registry_key)
            {
                return (
                    false,
                    "Battle.net or a Windows uninstall registration still records this installation. Finish the uninstall, then re-check.".into(),
                );
            }
            let folder = location_has_remaining(&program.location);
            return (true, launcher_record_removed_message("battlenet", folder));
        }
        Some("gog") => {
            let Some(id) = identifier_value(program, "gog:") else {
                return (
                    false,
                    "The GOG product identity is missing; removal cannot be confirmed.".into(),
                );
            };
            if !id.chars().all(|c| c.is_ascii_digit()) {
                return (
                    false,
                    "The GOG product identity is invalid; removal cannot be confirmed.".into(),
                );
            }
            if crate::launchers::gog_install_present(id)
                || registry_key_present(&program.registry_key)
            {
                return (
                    false,
                    "GOG still records this installation. Finish the uninstall in GOG Galaxy, then re-check.".into(),
                );
            }
            let folder = location_has_remaining(&program.location);
            return (true, launcher_record_removed_message("gog", folder));
        }
        Some("riot") => {
            if identifier_value(program, "riot:").is_none() {
                return (
                    false,
                    "The Riot Games product identity is missing; removal cannot be confirmed.".into(),
                );
            }
            if registry_key_present(&program.registry_key) {
                return (
                    false,
                    "A Riot Games uninstall registration still exists. Finish the uninstall in Riot Client, then re-check.".into(),
                );
            }
            if crate::launchers::riot_metadata_present(program) {
                return (
                    false,
                    "Riot Client metadata still points to a live installation. Finish the uninstall in Riot Client, then re-check.".into(),
                );
            }
            let folder = location_has_remaining(&program.location);
            return (true, launcher_record_removed_message("riot", folder));
        }
        Some("ea") => {
            if !program.registry_key.trim().is_empty() {
                if registry_key_present(&program.registry_key) {
                    return (
                        false,
                        "The EA uninstall registration still exists. Finish the uninstall in the EA app, then re-check.".into(),
                    );
                }
                let folder = location_has_remaining(&program.location);
                return (true, launcher_record_removed_message("ea", folder));
            }
            // EA rows without a captured registration fall back to the generic
            // folder check below.
        }
        _ => {}
    }
    if !program.registry_key.is_empty() {
        if registry_key_present(&program.registry_key) {
            return (false, "The Windows uninstall registration still exists.".into());
        }
        return (true, "The uninstall registration was removed.".into());
    }
    if program.location.trim().is_empty() {
        return (true, "The uninstaller finished.".into());
    }
    if location_has_installed_payload(&program.location) {
        return (
            false,
            "Remaining installation files still exist in the installation folder.".into(),
        );
    }
    (
        true,
        "The installation folder was removed or only preserved personal data remains.".into(),
    )
}

fn wait_for_removal(program: &Program, timeout: Duration) -> bool {
    let start = Instant::now();
    loop {
        if verify_removed(program).0 {
            return true;
        }
        if start.elapsed() >= timeout {
            return false;
        }
        std::thread::sleep(Duration::from_millis(450));
    }
}

/// The registration can disappear just before the uninstaller's temporary
/// worker finishes deleting files. Give the payload a short settling window
/// so leftovers are scanned only after the folder stops being emptied.
fn settle_after_verification(program: &Program) {
    if program.location.trim().is_empty() {
        return;
    }
    let launcher_game = launcher_kind(program).is_some();
    let window = if launcher_game {
        Duration::from_secs(15)
    } else {
        Duration::from_secs(4)
    };
    let start = Instant::now();
    while start.elapsed() < window && location_has_remaining(&program.location) {
        std::thread::sleep(Duration::from_millis(300));
    }
}

enum WaitFailure {
    Timeout,
    Error(String),
}

fn wait_child(mut child: Child, timeout: Duration) -> Result<i32, WaitFailure> {
    let start = Instant::now();
    loop {
        match child.try_wait() {
            Ok(Some(status)) => return Ok(status.code().unwrap_or(-1)),
            Ok(None) => {
                if start.elapsed() > timeout {
                    let _ = child.kill();
                    let _ = child.wait();
                    return Err(WaitFailure::Timeout);
                }
                std::thread::sleep(Duration::from_millis(120));
            }
            Err(error) => return Err(WaitFailure::Error(error.to_string())),
        }
    }
}

fn is_fully_qualified(value: &str) -> bool {
    let bytes = value.as_bytes();
    if bytes.len() >= 3
        && bytes[0].is_ascii_alphabetic()
        && bytes[1] == b':'
        && matches!(bytes[2], b'\\' | b'/')
    {
        return true;
    }
    value.starts_with(r"\\") || value.starts_with("//")
}

fn is_executable_file(value: &str) -> bool {
    let trimmed = value.trim().trim_matches('"');
    if trimmed.contains(['\r', '\n', '\0']) {
        return false;
    }
    let lower = trimmed.to_ascii_lowercase();
    is_fully_qualified(trimmed) && lower.ends_with(".exe") && Path::new(trimmed).is_file()
}

fn executable_file_name(path: &str) -> String {
    Path::new(path.trim().trim_matches('"'))
        .file_name()
        .map(|name| name.to_string_lossy().to_string())
        .unwrap_or_default()
}

/// Returns the canonical uppercase braced GUID when `value` is one.
pub(crate) fn normalized_guid(value: &str) -> Option<String> {
    let trimmed = value.trim().trim_matches('"');
    let inner = trimmed
        .strip_prefix('{')
        .and_then(|rest| rest.strip_suffix('}'))
        .unwrap_or(trimmed);
    let parts: Vec<&str> = inner.split('-').collect();
    if parts.len() != 5 {
        return None;
    }
    let expected = [8usize, 4, 4, 4, 12];
    if parts
        .iter()
        .zip(expected)
        .all(|(part, len)| part.len() == len && part.chars().all(|c| c.is_ascii_hexdigit()))
    {
        Some(format!("{{{}}}", inner))
    } else {
        None
    }
}

fn looks_like_guid(value: &str) -> bool {
    normalized_guid(value).is_some()
}

fn msi_product_target(value: &str) -> bool {
    let trimmed = value.trim().trim_matches('"');
    looks_like_guid(trimmed)
        || (is_fully_qualified(trimmed)
            && trimmed.to_ascii_lowercase().ends_with(".msi")
            && Path::new(trimmed).is_file())
}

fn fallback_msi_guid(program: &Program) -> Option<String> {
    let subkey = program.registry_subkey.trim();
    if let Some(guid) = normalized_guid(subkey) {
        return Some(guid);
    }
    let last = program.registry_key.trim().rsplit('\\').next().unwrap_or("");
    normalized_guid(last)
}

#[derive(Clone, Debug, PartialEq, Eq)]
struct ResolvedCommand {
    executable: String,
    arguments: Vec<String>,
}

const SHELL_INTERPRETERS: &[&str] = &[
    "cmd.exe",
    "powershell.exe",
    "pwsh.exe",
    "wscript.exe",
    "cscript.exe",
    "mshta.exe",
];

const MSI_QUIET_SWITCHES: &[&str] = &[
    "/quiet",
    "/qn",
    "/qn+",
    "/qb",
    "/qb-",
    "/passive",
    "/silent",
    "/verysilent",
];

fn split_arguments(rest: &str) -> Vec<String> {
    let trimmed = rest.trim();
    if trimmed.is_empty() {
        return Vec::new();
    }
    winapi::split_command_line(&format!("\"dummy\" {}", trimmed))
        .map(|mut parts| if parts.is_empty() { Vec::new() } else { parts.split_off(1) })
        .unwrap_or_default()
}

/// Finds the first existing `*.exe` prefix followed by a command boundary.
/// Used for registrations that omit quotes around a path containing spaces.
fn find_unquoted_executable_prefix(line: &str) -> Option<(String, Vec<String>)> {
    let bytes = line.as_bytes();
    let mut search_from = 0usize;
    while search_from + 4 <= bytes.len() {
        let mut found = None;
        let mut index = search_from;
        while index + 4 <= bytes.len() {
            if bytes[index..index + 4].eq_ignore_ascii_case(b".exe") {
                found = Some(index);
                break;
            }
            index += 1;
        }
        let Some(index) = found else {
            return None;
        };
        let end = index + 4;
        let boundary = bytes
            .get(end)
            .map(|b| b.is_ascii_whitespace() || *b == b'"' || *b == b',')
            .unwrap_or(true);
        if boundary {
            let candidate = line[..end].trim().trim_matches('"');
            if is_executable_file(candidate) {
                let rest = line[end..].trim().trim_start_matches('"').trim();
                return Some((candidate.to_string(), split_arguments(rest)));
            }
        }
        search_from = end;
    }
    None
}

/// Parses a registered uninstall command into a directly executable program
/// and argument list. The command is never handed to `cmd.exe`, so quoted
/// executable paths (with spaces or Unicode) run correctly.
fn resolve_uninstall_command(raw: &str, program: &Program) -> Result<ResolvedCommand, String> {
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return Err("No registered uninstall command was found.".into());
    }
    if trimmed.contains(['\r', '\n', '\0']) {
        return Err("The registered uninstall command has an unsupported format.".into());
    }
    let expanded = expand_env(trimmed);
    let line = expanded.trim();
    if line.is_empty() {
        return Err("No registered uninstall command was found.".into());
    }
    let mut parts = winapi::split_command_line(line).unwrap_or_default();

    // Some registrations omit quotes around an executable path that contains
    // spaces ("C:\Program Files\Vendor\App\unins000.exe" /S). Find the real
    // executable prefix instead of splitting it into broken arguments.
    if parts.first().map(|part| !is_executable_file(part)).unwrap_or(true) {
        if let Some((executable, arguments)) = find_unquoted_executable_prefix(line) {
            parts = vec![executable];
            parts.extend(arguments);
        }
    }

    // A relative executable is accepted only when it exists inside the
    // verified installation folder.
    if parts.first().map(|part| !is_executable_file(part)).unwrap_or(true) {
        if let Some(first) = parts.first().cloned() {
            let first = first.trim().trim_matches('"').replace('/', "\\");
            if !is_fully_qualified(&first) && !program.location.trim().is_empty() {
                let candidate = Path::new(program.location.trim()).join(&first);
                let candidate_str = candidate.to_string_lossy().to_string();
                if is_executable_file(&candidate_str) {
                    parts[0] = candidate_str;
                }
            }
        }
    }

    let Some(first) = parts.first().cloned() else {
        return Err("The registered uninstall command could not be parsed.".into());
    };
    let mut executable = first.trim().trim_matches('"').replace('/', "\\");
    let arguments: Vec<String> = parts[1..].to_vec();
    let file_name = executable_file_name(&executable).to_lowercase();

    if SHELL_INTERPRETERS.contains(&file_name.as_str()) {
        return Err("Shell commands are not allowed to run as uninstallers.".into());
    }

    if file_name == "msiexec.exe" || file_name == "msiexec" {
        if !is_executable_file(&executable) {
            let system_root = std::env::var("SystemRoot").unwrap_or_else(|_| r"C:\Windows".into());
            let system_msi = Path::new(&system_root).join("System32").join("msiexec.exe");
            if system_msi.is_file() {
                executable = system_msi.to_string_lossy().to_string();
            } else {
                executable = "msiexec.exe".into();
            }
        }
        if !is_executable_file(&executable) {
            return Err("The Windows Installer (msiexec.exe) was not found.".into());
        }
        // Convert install/repair actions into a clean uninstall `/X target`
        // action with separate arguments, and never execute `/I` (install)
        // or `/f` (repair) switches from a registered uninstall command.
        let mut converted: Vec<String> = Vec::new();
        let mut removal_target: Option<String> = None;
        let mut index = 0usize;
        while index < arguments.len() {
            let argument = &arguments[index];
            let lower = argument.to_lowercase();
            let action = match lower.as_str() {
                "/i" | "/package" | "/a" | "/j" => Some(true),
                "/x" | "/uninstall" => Some(false),
                _ => None,
            };
            if let Some(_is_install_action) = action {
                if let Some(next) = arguments.get(index + 1) {
                    if msi_product_target(next) {
                        removal_target = Some(next.trim().trim_matches('"').to_string());
                        index += 2;
                        continue;
                    }
                    if !next.starts_with('/') {
                        // Drop the operand of an action switch that does not
                        // name a verifiable MSI product; only the exact
                        // fallback product code below may be removed.
                        index += 2;
                        continue;
                    }
                }
                index += 1;
                continue;
            }
            let combined_prefix = ["/uninstall", "/package", "/i", "/a", "/j", "/x"]
                .iter()
                .find(|prefix| lower.starts_with(**prefix) && argument.len() > prefix.len());
            if let Some(prefix) = combined_prefix {
                let tail = argument[prefix.len()..].trim().trim_matches('"');
                if msi_product_target(tail) {
                    removal_target = Some(tail.to_string());
                }
                index += 1;
                continue;
            }
            // A forced repair switch from the original command must not run
            // alongside the uninstall.
            let repair = lower == "/f"
                || (lower.starts_with("/f")
                    && lower[2..].chars().all(|c| "pomuedscav".contains(c)));
            if !repair {
                converted.push(argument.clone());
            }
            index += 1;
        }
        let target = match removal_target.or_else(|| fallback_msi_guid(program)) {
            Some(target) => target,
            None => {
                return Err("The MSI uninstall command does not name a product to remove.".into())
            }
        };
        let mut final_arguments = vec!["/X".to_string(), target];
        final_arguments.extend(converted);
        if !final_arguments
            .iter()
            .any(|argument| MSI_QUIET_SWITCHES.contains(&argument.to_lowercase().as_str()))
        {
            final_arguments.push("/qn".into());
        }
        if !final_arguments
            .iter()
            .any(|argument| argument.eq_ignore_ascii_case("/norestart"))
        {
            final_arguments.push("/norestart".into());
        }
        return Ok(ResolvedCommand {
            executable,
            arguments: final_arguments,
        });
    }

    if !Path::new(&executable).is_file() {
        return Err(format!("The registered uninstaller was not found: {}", executable));
    }
    if !executable.to_ascii_lowercase().ends_with(".exe") {
        return Err(format!(
            "The registered uninstaller is not an executable program: {}",
            executable
        ));
    }
    Ok(ResolvedCommand {
        executable,
        arguments,
    })
}

fn raw_uninstall_commands(program: &Program) -> Vec<String> {
    let mut candidates: Vec<String> = Vec::new();
    let mut push = |value: &str| {
        let trimmed = value.trim();
        if trimmed.is_empty() {
            return;
        }
        if !candidates.iter().any(|existing| existing.eq_ignore_ascii_case(trimmed)) {
            candidates.push(trimmed.to_string());
        }
    };
    // Like the WPF edition, the registered UninstallString is authoritative;
    // QuietUninstallString is only a fallback when it is missing or its launch
    // fails or leaves the application registered.
    push(&program.uninstall);
    push(&program.quiet_uninstall);
    candidates
}

fn command_identity(command: &ResolvedCommand) -> String {
    format!(
        "{}\u{1f}{}",
        command.executable.to_ascii_lowercase(),
        command
            .arguments
            .iter()
            .map(|a| a.to_ascii_lowercase())
            .collect::<Vec<_>>()
            .join("\u{1f}")
    )
}

fn resolved_uninstall_candidates(program: &Program) -> (Vec<ResolvedCommand>, Vec<String>) {
    let mut resolved: Vec<ResolvedCommand> = Vec::new();
    let mut errors: Vec<String> = Vec::new();
    let push = |resolved: &mut Vec<ResolvedCommand>, command: ResolvedCommand| {
        let identity = command_identity(&command);
        if !resolved.iter().any(|existing| command_identity(existing) == identity) {
            resolved.push(command);
        }
    };
    for raw in raw_uninstall_commands(program) {
        match resolve_uninstall_command(&raw, program) {
            Ok(command) => push(&mut resolved, command),
            Err(error) => {
                if !errors.iter().any(|existing| existing == &error) {
                    errors.push(error);
                }
            }
        }
    }
    // Last-resort Windows Installer product code: some registrations omit or
    // corrupt the command while their ARP key name is the exact MSI product
    // GUID. Only that exact product can be passed to msiexec.
    if let Some(guid) = fallback_msi_guid(program) {
        let already_targeted = resolved.iter().any(|command| {
            let name = executable_file_name(&command.executable).to_ascii_lowercase();
            let msi = name == "msiexec.exe" || name == "msiexec";
            let removes = command.arguments.iter().any(|argument| {
                argument.eq_ignore_ascii_case("/x")
                    || argument.eq_ignore_ascii_case("/uninstall")
                    || argument.to_ascii_lowercase().starts_with("/x")
                    || argument.to_ascii_lowercase().starts_with("/uninstall")
            });
            let targets = command
                .arguments
                .iter()
                .any(|argument| normalized_guid(argument).as_deref() == Some(guid.as_str()));
            msi && removes && targets
        });
        if !already_targeted {
            let synthetic = format!("msiexec.exe /X {} /qn /norestart", guid);
            if let Ok(command) = resolve_uninstall_command(&synthetic, program) {
                push(&mut resolved, command);
            }
        }
    }
    (resolved, errors)
}

fn spawn_resolved(command: &ResolvedCommand) -> Result<Child, String> {
    let path = Path::new(&command.executable);
    if !path.is_file() {
        return Err(format!("The registered uninstaller was not found: {}", command.executable));
    }
    let mut process = Command::new(&command.executable);
    process
        .args(&command.arguments)
        .creation_flags(CREATE_NO_WINDOW)
        .stdin(std::process::Stdio::null());
    if let Some(parent) = path.parent() {
        if parent.is_dir() {
            process.current_dir(parent);
        }
    }
    process
        .spawn()
        .map_err(|error| format!("Could not start the uninstaller {}: {}", command.executable, error))
}

fn execute_store_removal(program: &Program) -> Result<(), String> {
    let packages = store_packages(program);
    if packages.is_empty() {
        return Err("The Microsoft Store package identifier is missing.".into());
    }
    let mut script = String::from("$ErrorActionPreference='Stop'; ");
    for package in &packages {
        script.push_str(&format!(
            "Remove-AppxPackage -Package '{}' -ErrorAction Stop; ",
            ps_quote(package)
        ));
    }
    script.push_str("exit 0");
    let (code, _, stderr) = run_powershell(&script, 300000)?;
    if code != 0 {
        return Err(format!(
            "Remove-AppxPackage failed: {}",
            stderr.trim().chars().take(400).collect::<String>()
        ));
    }
    Ok(())
}

fn trim_reason(reason: &str) -> &str {
    reason.trim().trim_end_matches('.')
}

fn lowercase_first(value: &str) -> String {
    let mut chars = value.chars();
    match chars.next() {
        Some(first) => first.to_lowercase().collect::<String>() + chars.as_str(),
        None => String::new(),
    }
}

fn unverified_exit_message(code: i32, reason: &str) -> String {
    format!(
        "The uninstaller exited with code {} but {}. Finish any remaining prompts or close the application, then re-check.",
        code,
        lowercase_first(trim_reason(reason))
    )
}

fn wait_for_verified_after_exit(program: &Program, exit_code: i32) -> (bool, String) {
    let (ok, mut reason) = verify_removed(program);
    if ok {
        return (true, reason);
    }
    // Inno Setup and other bootstrapper uninstallers often exit before their
    // temporary worker finishes deleting the payload and registration.
    let window = if exit_code == 0 {
        Duration::from_secs(90)
    } else {
        Duration::from_secs(10)
    };
    let start = Instant::now();
    while start.elapsed() < window {
        std::thread::sleep(Duration::from_millis(350));
        let (now_ok, now_reason) = verify_removed(program);
        if now_ok {
            return (true, now_reason);
        }
        reason = now_reason;
    }
    (false, reason)
}

#[derive(Debug, PartialEq, Eq)]
enum ExecOutcome {
    Exit(i32),
    Timeout,
}

fn is_protocol_uri(value: &str) -> bool {
    let value = value.trim();
    if value.is_empty() || value.contains([' ', '\t', '"', '\'', '\r', '\n', '\0']) {
        return false;
    }
    let Some(position) = value.find("://") else {
        return false;
    };
    let scheme = &value[..position];
    !scheme.is_empty()
        && scheme
            .chars()
            .next()
            .map(|c| c.is_ascii_alphanumeric())
            .unwrap_or(false)
        && scheme
            .chars()
            .all(|c| c.is_ascii_alphanumeric() || matches!(c, '+' | '-' | '.'))
}

fn open_protocol_route(program: &Program, uri: &str) -> Result<ExecOutcome, String> {
    winapi::shell_open(uri, None)?;
    if wait_for_removal(program, Duration::from_secs(300)) {
        settle_after_verification(program);
        return Ok(ExecOutcome::Exit(0));
    }
    Ok(ExecOutcome::Timeout)
}

fn run_resolved_candidates(
    program: &Program,
    candidates: &[ResolvedCommand],
) -> Result<ExecOutcome, String> {
    let mut last_code: Option<i32> = None;
    let mut last_spawn_error: Option<String> = None;
    for candidate in candidates {
        let child = match spawn_resolved(candidate) {
            Ok(child) => child,
            Err(error) => {
                last_spawn_error = Some(error);
                continue;
            }
        };
        match wait_child(child, Duration::from_secs(900)) {
            Ok(code) => {
                last_code = Some(code);
                let (removed, _) = wait_for_verified_after_exit(program, code);
                if removed {
                    settle_after_verification(program);
                    return Ok(ExecOutcome::Exit(code));
                }
            }
            Err(WaitFailure::Timeout) => return Ok(ExecOutcome::Timeout),
            Err(WaitFailure::Error(error)) => {
                return Err(format!("Could not wait for the uninstaller: {}", error));
            }
        }
    }
    if let Some(code) = last_code {
        Ok(ExecOutcome::Exit(code))
    } else {
        Err(last_spawn_error.unwrap_or_else(|| {
            "The registered uninstaller could not be started.".into()
        }))
    }
}

#[derive(Clone, Debug, PartialEq, Eq)]
enum LauncherRoute {
    Native(Vec<ResolvedCommand>),
    Protocol(String),
    GogPayload(PathBuf),
}

/// Chooses the verified removal route for a launcher-managed game. A native
/// game-specific uninstall command always wins; protocol URIs are used only for
/// Steam/Epic removal URIs or Ubisoft's `uplay` protocol when no native command
/// exists; GOG may fall back to its own verified in-folder payload uninstaller.
fn plan_launcher_route_with(
    program: &Program,
    kind: &str,
    uplay_protocol_registered: bool,
) -> Result<LauncherRoute, String> {
    let command = program.uninstall.trim();
    if kind == "steam" || kind == "epic" {
        if command.is_empty() {
            return Err("This game has no registered launcher removal command.".into());
        }
        if is_protocol_uri(command) {
            return Ok(LauncherRoute::Protocol(command.to_string()));
        }
    }
    let (candidates, errors) = if is_protocol_uri(command) {
        (Vec::new(), Vec::new())
    } else {
        resolved_uninstall_candidates(program)
    };
    if !candidates.is_empty() {
        return Ok(LauncherRoute::Native(candidates));
    }
    if kind == "ubisoft" {
        let id = identifier_value(program, "ubisoft:").unwrap_or("");
        let numeric = !id.is_empty()
            && id != "0"
            && id.chars().all(|c| c.is_ascii_digit());
        if numeric && uplay_protocol_registered {
            return Ok(LauncherRoute::Protocol(format!("uplay://uninstall/{}", id)));
        }
        return Err("This game has no registered launcher removal command.".into());
    }
    if kind == "gog" {
        // GOG games distributed without an ARP command ship the game's own
        // verified unins000.exe + unins000.dat next to goggame-<id>.info.
        if let Some(executable) = crate::launchers::gog_payload_uninstaller(program) {
            return Ok(LauncherRoute::GogPayload(executable));
        }
    }
    Err(errors
        .into_iter()
        .next()
        .unwrap_or_else(|| "This game has no registered launcher removal command.".into()))
}

fn plan_launcher_route(program: &Program, kind: &str) -> Result<LauncherRoute, String> {
    let uplay_ready = kind == "ubisoft" && crate::launchers::protocol_registered("uplay");
    plan_launcher_route_with(program, kind, uplay_ready)
}

/// Resolves and runs the official uninstaller directly (never through a shell
/// such as `cmd.exe`), waits for asynchronous cleanup to settle and falls back
/// to the quiet command or the exact MSI product GUID only when the primary
/// command fails to remove the registration.
fn execute_uninstall(program: &Program) -> Result<ExecOutcome, String> {
    if is_store_program(program) {
        if store_packages(program).is_empty() {
            return Err("The Microsoft Store package identifier is missing.".into());
        }
        execute_store_removal(program)?;
        return Ok(ExecOutcome::Exit(0));
    }
    if let Some(kind) = launcher_kind(program) {
        return match plan_launcher_route(program, kind)? {
            LauncherRoute::Native(candidates) => run_resolved_candidates(program, &candidates),
            LauncherRoute::Protocol(uri) => open_protocol_route(program, &uri),
            LauncherRoute::GogPayload(executable) => {
                let candidate = ResolvedCommand {
                    executable: executable.to_string_lossy().to_string(),
                    arguments: Vec::new(),
                };
                run_resolved_candidates(program, &[candidate])
            }
        };
    }

    let (candidates, errors) = resolved_uninstall_candidates(program);
    if candidates.is_empty() {
        return Err(errors.into_iter().next().unwrap_or_else(|| {
            "This application has no registered uninstall command.".into()
        }));
    }
    run_resolved_candidates(program, &candidates)
}

/// Resolves the program logo while its files still exist so the history row
/// keeps the same icon after uninstall. Mirrors WPF UninstallHistoryService
/// capturing the icon before removal, with the persistent icon cache and
/// installer/shortcut recovery as fallbacks.
fn capture_program_icon(program: &Program) -> Option<String> {
    crate::icons::capture_program_icon(program)
}

fn build_history_entry(
    program: &Program,
    operation_id: &str,
    size: u64,
    message: &str,
    icon_data_url: Option<String>,
) -> HistoryEntry {
    HistoryEntry {
        operation_id: operation_id.to_string(),
        name: program.name.clone(),
        publisher: program.publisher.clone(),
        source: program.source.clone(),
        identifier: program.identifier.clone(),
        location: program.location.clone(),
        size_bytes: if size > 0 { Some(size) } else { None },
        removed_at: now_iso(),
        message: message.to_string(),
        leftovers_bytes: 0,
        icon_data_url,
    }
}

fn record_removal(
    program: &Program,
    operation_id: &str,
    size: u64,
    message: &str,
    icon_data_url: Option<String>,
) -> bool {
    let entries = store::load_history();
    if entries.iter().any(|e| e.operation_id == operation_id) {
        return false;
    }
    store::add_history(build_history_entry(
        program,
        operation_id,
        size,
        message,
        icon_data_url,
    ));
    add_space_freed(&format!("uninstall:{}", operation_id), size);
    true
}

fn size_before_removal(program: &Program) -> u64 {
    if let Some(size) = program.size_bytes {
        if size > 0 {
            return size;
        }
    }
    if !program.location.is_empty() {
        let path = Path::new(&program.location);
        if path.is_dir() {
            return dir_size(path).0;
        }
        if let Ok(meta) = fs::metadata(path) {
            return meta.len();
        }
    }
    0
}

fn normalize_token(value: &str) -> String {
    value
        .chars()
        .filter(|c| c.is_alphanumeric())
        .flat_map(|c| c.to_lowercase())
        .collect()
}

/// Matches a shortcut name against an application name token only on word
/// boundaries, so `Word.lnk` never claims `WordPad.lnk` while names such as
/// "Polar App - Shortcut" or "Uninstall Polar App" still match.
fn shortcut_stem_matches_token(stem: &str, token: &str) -> bool {
    if token.len() < 3 {
        return false;
    }
    if normalize_token(stem) == token {
        return true;
    }
    let words: Vec<String> = stem
        .split(|c: char| !c.is_alphanumeric())
        .filter(|word| !word.is_empty())
        .map(normalize_token)
        .filter(|word| !word.is_empty())
        .collect();
    for start in 0..words.len() {
        let mut joined = String::new();
        for (offset, word) in words[start..].iter().enumerate() {
            joined.push_str(word);
            if joined == token {
                // Only allow the application name as a whole prefix or
                // suffix ("Polar App - Shortcut", "Uninstall Polar App"),
                // not buried in the middle of an unrelated title.
                if start == 0 || start + offset + 1 == words.len() {
                    return true;
                }
                break;
            }
            if joined.len() >= token.len() {
                break;
            }
        }
    }
    false
}

const GENERIC_COMPONENT_TOKENS: &[&str] = &[
    "microsoft",
    "windows",
    "programfiles",
    "programfilesx86",
    "commonfiles",
    "temp",
    "tmp",
    "packages",
    "programs",
    "system32",
    "users",
    "appdata",
    "local",
    "roaming",
    "programdata",
    "public",
    "steam",
    "epicgames",
    "software",
    "system",
    "common",
    "shared",
    "application",
    "applications",
    "unknown",
];

fn is_generic_component(value: &str) -> bool {
    let token = normalize_token(value);
    token.is_empty() || GENERIC_COMPONENT_TOKENS.contains(&token.as_str())
}

fn name_variants(name: &str) -> Vec<String> {
    let trimmed = name.trim().trim_matches(|c| c == '"' || c == '\'');
    let mut out = Vec::new();
    let mut push = |v: &str| {
        let v = v.trim().trim_end_matches(['.', ' ']).to_string();
        if v.len() >= 3 && !out.iter().any(|x: &String| x.eq_ignore_ascii_case(&v)) {
            out.push(v);
        }
    };
    push(trimmed);
    // Drop parenthetical suffixes such as "App (x64)".
    if let Some(idx) = trimmed.rfind(" (") {
        if trimmed.ends_with(')') {
            push(&trimmed[..idx]);
        }
    }
    let no_spaces = trimmed.replace(' ', "");
    if no_spaces != trimmed {
        push(&no_spaces);
    }
    out.into_iter().filter(|v| !is_generic_component(v)).collect()
}

const LEGAL_SUFFIXES: &[&str] = &[
    "incorporated",
    "inc",
    "limited",
    "ltd",
    "llc",
    "l.l.c",
    "corp",
    "corporation",
    "company",
    "co",
    "gmbh",
    "ag",
    "s.a",
    "s.a.s",
    "sas",
    "sarl",
    "b.v",
    "bv",
    "n.v",
    "nv",
    "a/s",
    "oy",
    "ab",
    "sp. z o.o",
    "sp z o o",
    "pte",
    "pte. ltd",
    "pvt",
    "pvt. ltd",
    "plc",
    "s.r.l",
    "srl",
    "s.r.o",
    "sro",
    "s.p.a",
    "spa",
    "kft",
];

fn strip_legal_suffixes(value: &str) -> String {
    let mut current = value.trim().trim_end_matches(['.', ',', ' ']).to_string();
    loop {
        let lower = current.to_ascii_lowercase();
        let mut matched = false;
        for suffix in LEGAL_SUFFIXES {
            if lower == *suffix {
                return String::new();
            }
            if lower.ends_with(suffix) {
                let cut = lower.len() - suffix.len();
                let boundary = cut > 0
                    && matches!(lower.as_bytes()[cut - 1], b' ' | b',' | b'.');
                if boundary {
                    current = current[..cut]
                        .trim_end_matches([' ', ',', '.'])
                        .trim()
                        .to_string();
                    matched = true;
                    break;
                }
            }
        }
        if !matched {
            break;
        }
    }
    current
}

/// Variants of a publisher name that commonly appear as registry and data
/// folder vendors, e.g. "VS Revo Group, Ltd." -> "VS Revo Group" / "Revo Group".
fn publisher_variants(publisher: &str) -> Vec<String> {
    let mut out: Vec<String> = Vec::new();
    let mut push = |value: &str| {
        let value = value.trim().trim_matches(['"', '\'', ',', ' ', '.']).to_string();
        if value.len() < 3
            || is_generic_component(&value)
            || LEGAL_SUFFIXES.contains(&value.to_ascii_lowercase().as_str())
            || out.iter().any(|existing: &String| existing.eq_ignore_ascii_case(&value))
        {
            return;
        }
        out.push(value);
    };
    let bases = name_variants(publisher);
    for base in bases {
        push(&base);
        let stripped = strip_legal_suffixes(&base);
        push(&stripped);
        for segment in base.split(',') {
            push(segment);
            push(&strip_legal_suffixes(segment));
        }
        for segment in stripped.split(',') {
            push(segment);
        }
    }
    out
}

fn normalized_location(value: &str) -> String {
    let trimmed = value.trim().trim_matches('"');
    if trimmed.is_empty() {
        return String::new();
    }
    let expanded = expand_env(trimmed).replace('/', "\\");
    expanded
        .trim_end_matches('\\')
        .to_ascii_lowercase()
}

fn normalized_publisher(value: &str) -> String {
    strip_legal_suffixes(value)
        .chars()
        .filter(|c| c.is_alphanumeric())
        .flat_map(|c| c.to_lowercase())
        .collect()
}

fn reg_str(key: &RegKey, name: &str) -> String {
    key.get_value::<String, _>(name)
        .map(|value| value.trim().to_string())
        .unwrap_or_default()
}

fn reg_is_one(key: &RegKey, name: &str) -> bool {
    if let Ok(value) = key.get_value::<u32, _>(name) {
        return value == 1;
    }
    if let Ok(value) = key.get_value::<u64, _>(name) {
        return value == 1;
    }
    if let Ok(value) = key.get_value::<String, _>(name) {
        return value.trim() == "1";
    }
    false
}

/// True when `path` is protected itself or is an ancestor of a well-known
/// user/system folder, so leftover cleanup can never delete a top-level data
/// directory such as Documents, Desktop, AppData or Program Files.
fn is_protected_anchor(path: &str) -> bool {
    let p = path
        .trim()
        .trim_end_matches(['\\', '/'])
        .replace('/', "\\")
        .to_ascii_lowercase();
    if p.is_empty() {
        return true;
    }
    let mut anchors: Vec<String> = Vec::new();
    for var in [
        "SystemRoot",
        "windir",
        "ProgramFiles",
        "ProgramFiles(x86)",
        "ProgramW6432",
        "ProgramData",
        "PUBLIC",
        "USERPROFILE",
        "APPDATA",
        "LOCALAPPDATA",
        "TEMP",
        "TMP",
        "OneDrive",
        "OneDriveConsumer",
        "OneDriveCommercial",
    ] {
        if let Ok(value) = std::env::var(var) {
            anchors.push(value);
        }
    }
    if let Ok(home) = std::env::var("USERPROFILE") {
        for sub in [
            "Desktop",
            "Documents",
            "Downloads",
            "Pictures",
            "Music",
            "Videos",
            "Favorites",
            "Links",
            "Contacts",
            "Searches",
            "Saved Games",
            "AppData",
            "OneDrive",
        ] {
            anchors.push(format!("{}\\{}", home.trim_end_matches(['\\', '/']), sub));
        }
    }
    if let Ok(local) = std::env::var("LOCALAPPDATA") {
        for sub in ["Programs", "Packages", "Temp", "Microsoft"] {
            anchors.push(format!("{}\\{}", local.trim_end_matches(['\\', '/']), sub));
        }
    }
    if let Ok(roaming) = std::env::var("APPDATA") {
        for sub in ["Microsoft", "Programs"] {
            anchors.push(format!("{}\\{}", roaming.trim_end_matches(['\\', '/']), sub));
        }
    }
    let system_drive = std::env::var("SystemDrive").unwrap_or_else(|_| "C:".into());
    anchors.push(format!("{}\\Users", system_drive));
    for dir in crate::util::desktop_dirs() {
        anchors.push(dir.to_string_lossy().to_string());
    }
    for dir in crate::util::download_dirs() {
        anchors.push(dir.to_string_lossy().to_string());
    }
    for dir in crate::util::start_menu_program_dirs() {
        anchors.push(dir.to_string_lossy().to_string());
    }
    anchors.push(crate::util::app_data_dir().to_string_lossy().to_string());
    anchors.into_iter().any(|anchor| {
        let anchor = anchor
            .trim()
            .trim_end_matches(['\\', '/'])
            .replace('/', "\\")
            .to_ascii_lowercase();
        if anchor.is_empty() {
            return false;
        }
        anchor == p || anchor.starts_with(&format!("{}\\", p))
    })
}

fn strip_verbatim_prefix(path: &str) -> &str {
    let trimmed = path.trim();
    if let Some(rest) = trimmed.strip_prefix(r"\\?\") {
        // UNC verbatim paths are `\\?\UNC\server\share`; keep those intact.
        if !rest.to_ascii_uppercase().starts_with("UNC\\") {
            return rest;
        }
    }
    trimmed
}

fn is_store_program(program: &Program) -> bool {
    program.is_store || program.source.eq_ignore_ascii_case("Microsoft Store")
}

/// Windows owns `WindowsApps` with TrustedInstaller ACLs. Store package
/// payloads there are only changed through Windows package management and
/// must never be listed for leftover cleanup or deleted directly.
fn is_windows_apps_path(path: &str) -> bool {
    strip_verbatim_prefix(path)
        .replace('/', "\\")
        .split('\\')
        .any(|segment| segment.eq_ignore_ascii_case("windowsapps"))
}

fn path_is_safe_leftover(path: &Path) -> bool {
    if path
        .components()
        .any(|component| matches!(component, std::path::Component::ParentDir))
    {
        return false;
    }
    let raw = path.to_string_lossy();
    let s = strip_verbatim_prefix(&raw);
    if s.len() <= 3 {
        return false;
    }
    if is_windows_apps_path(s) {
        return false;
    }
    let lower = s.to_ascii_lowercase();
    let app_dir = crate::util::app_data_dir().to_string_lossy().to_ascii_lowercase();
    if lower == app_dir || lower.starts_with(&format!("{}\\", app_dir)) {
        return false;
    }
    if is_protected_root(&s) || is_protected_or_ancestor(&s) || is_protected_anchor(&s) {
        return false;
    }
    true
}

const UNINSTALL_KEY_PATH: &str = r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
const APP_PATHS_KEY_PATH: &str = r"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";

struct UninstallEntry {
    physical: String,
    key_name: String,
    display: String,
    publisher: String,
    location: String,
    uninstall: String,
    quiet: String,
}

/// Reads every Add/Remove Programs entry in the 64-bit HKLM view, the 32-bit
/// HKLM view (reported through its physical WOW6432Node path) and HKCU.
fn uninstall_install_records() -> Vec<UninstallEntry> {
    let mut entries = Vec::new();
    let mut seen: std::collections::HashSet<String> = std::collections::HashSet::new();
    let views = [
        (RegKey::predef(HKEY_LOCAL_MACHINE), "HKLM", KEY_WOW64_64KEY),
        (RegKey::predef(HKEY_LOCAL_MACHINE), "HKLM", KEY_WOW64_32KEY),
        (RegKey::predef(HKEY_CURRENT_USER), "HKCU", KEY_WOW64_64KEY),
    ];
    for (root, hive, flags) in views {
        let Ok(parent) = root.open_subkey_with_flags(UNINSTALL_KEY_PATH, KEY_READ | flags) else {
            continue;
        };
        let physical_parent = if hive == "HKLM" && flags == KEY_WOW64_32KEY {
            wow6432_path(UNINSTALL_KEY_PATH).unwrap_or_else(|| UNINSTALL_KEY_PATH.to_string())
        } else {
            UNINSTALL_KEY_PATH.to_string()
        };
        for key_name in parent.enum_keys().flatten() {
            let Ok(key) = parent.open_subkey_with_flags(&key_name, KEY_READ | flags) else {
                continue;
            };
            if reg_is_one(&key, "SystemComponent") {
                continue;
            }
            let display = reg_str(&key, "DisplayName");
            if display.is_empty() {
                continue;
            }
            let physical = format!("{}\\{}\\{}", hive, physical_parent, key_name);
            if !seen.insert(physical.to_ascii_lowercase()) {
                continue;
            }
            entries.push(UninstallEntry {
                physical,
                key_name,
                display,
                publisher: reg_str(&key, "Publisher"),
                location: reg_str(&key, "InstallLocation"),
                uninstall: reg_str(&key, "UninstallString"),
                quiet: reg_str(&key, "QuietUninstallString"),
            });
        }
    }
    entries
}

struct LeftoverCollector {
    items: Vec<LeftoverItem>,
    seen_files: std::collections::HashSet<String>,
    seen_reg: std::collections::HashSet<String>,
}

impl LeftoverCollector {
    fn new() -> Self {
        Self {
            items: Vec::new(),
            seen_files: std::collections::HashSet::new(),
            seen_reg: std::collections::HashSet::new(),
        }
    }

    fn add_reg(&mut self, key_path: &str, label: &str, detail: &str) {
        self.add_reg_flags(key_path, label, detail, true);
    }

    fn add_reg_flags(&mut self, key_path: &str, label: &str, detail: &str, auto_clean: bool) {
        let key_path = key_path.trim().trim_end_matches('\\');
        if key_path.is_empty() || !self.seen_reg.insert(key_path.to_ascii_lowercase()) {
            return;
        }
        let idx = self.items.len();
        self.items.push(LeftoverItem {
            id: format!("r{:x}", fnv1a(&key_path.to_ascii_lowercase()) ^ (idx as u64)),
            kind: "registry".into(),
            path: key_path.to_string(),
            label: label.to_string(),
            size_bytes: 0,
            detail: detail.to_string(),
            preserved: false,
            auto_clean,
        });
    }

    fn add_reg_value(&mut self, key_path: &str, value_name: &str, label: &str, detail: &str) {
        let key_path = key_path.trim().trim_end_matches('\\');
        if key_path.is_empty() || value_name.is_empty() {
            return;
        }
        let display = format!("{}|{}", key_path, value_name);
        if !self.seen_reg.insert(display.to_ascii_lowercase()) {
            return;
        }
        let idx = self.items.len();
        self.items.push(LeftoverItem {
            id: format!("v{:x}", fnv1a(&display.to_ascii_lowercase()) ^ (idx as u64)),
            kind: "registry_value".into(),
            path: display,
            label: label.to_string(),
            size_bytes: 0,
            detail: detail.to_string(),
            preserved: false,
            auto_clean: true,
        });
    }

    fn add_existing_reg(&mut self, path: &str, label: &str, detail: &str) {
        if reg_key_exists(path) {
            let physical = canonical_reg_path(path);
            self.add_reg(&physical, label, detail);
        }
    }

    fn add_path(&mut self, path: &Path, kind: &str, label: &str, detail: &str) {
        self.add_path_flags(path, kind, label, detail, false, false);
    }

    fn add_path_flags(
        &mut self,
        path: &Path,
        kind: &str,
        label: &str,
        detail: &str,
        auto_clean: bool,
        preserved: bool,
    ) {
        let size = if path.is_dir() {
            dir_size(path).0
        } else {
            fs::metadata(path).map(|m| m.len()).unwrap_or(0)
        };
        let idx = self.items.len();
        self.push_path_item(path, kind, label, detail, size, auto_clean, preserved, idx);
    }

    #[allow(clippy::too_many_arguments)]
    fn push_path_item(
        &mut self,
        path: &Path,
        kind: &str,
        label: &str,
        detail: &str,
        size: u64,
        auto_clean: bool,
        preserved: bool,
        idx: usize,
    ) {
        if !path.exists() || !path_is_safe_leftover(path) {
            return;
        }
        let path_str = path.to_string_lossy().to_string();
        let lower = path_str.to_ascii_lowercase();
        if !self.seen_files.insert(lower) {
            return;
        }
        self.items.push(LeftoverItem {
            id: format!("f{:x}", fnv1a(&path_str.to_ascii_lowercase()) ^ (idx as u64)),
            kind: kind.to_string(),
            path: path_str,
            label: label.to_string(),
            size_bytes: size,
            detail: detail.to_string(),
            preserved,
            auto_clean: auto_clean && !preserved,
        });
    }
}

fn scan_duplicate_registrations(
    collector: &mut LeftoverCollector,
    program: &Program,
    entries: &[UninstallEntry],
) {
    let exact_physical = if program.registry_key.trim().is_empty() {
        String::new()
    } else {
        canonical_reg_path(program.registry_key.trim()).to_ascii_lowercase()
    };
    let target_product = crate::inventory::normalize_product(program.name.trim());
    let target_publisher = normalized_publisher(&program.publisher);
    let target_location = normalized_location(&program.location);
    let target_commands: Vec<String> = [program.uninstall.trim(), program.quiet_uninstall.trim()]
        .into_iter()
        .filter(|value| !value.is_empty())
        .map(|value| value.to_ascii_lowercase())
        .collect();
    for entry in entries {
        let physical_lower = entry.physical.to_ascii_lowercase();
        if !exact_physical.is_empty() && physical_lower == exact_physical {
            continue;
        }
        let entry_product = crate::inventory::normalize_product(entry.display.trim());
        let title_matches = (target_product.len() >= 3 && entry_product == target_product)
            || entry.display.trim().eq_ignore_ascii_case(program.name.trim());
        if !title_matches {
            continue;
        }
        let location_matches = !target_location.is_empty()
            && normalized_location(&entry.location) == target_location;
        let publisher_matches = !target_publisher.is_empty()
            && normalized_publisher(&entry.publisher) == target_publisher;
        let command_matches = target_commands.iter().any(|command| {
            entry.uninstall.trim().to_ascii_lowercase() == *command
                || entry.quiet.trim().to_ascii_lowercase() == *command
        });
        let subkey_matches = !program.registry_subkey.trim().is_empty()
            && entry.key_name.eq_ignore_ascii_case(program.registry_subkey.trim());
        if location_matches || publisher_matches || command_matches || subkey_matches {
            collector.add_reg(
                &entry.physical,
                "Leftover duplicate uninstall registration",
                "Registry key",
            );
        }
    }
}

fn scan_app_path_registrations(collector: &mut LeftoverCollector, location_lower: &str) {
    if location_lower.is_empty() {
        return;
    }
    let needle = format!("{}\\", location_lower);
    let views = [
        (RegKey::predef(HKEY_LOCAL_MACHINE), "HKLM", KEY_WOW64_64KEY),
        (RegKey::predef(HKEY_LOCAL_MACHINE), "HKLM", KEY_WOW64_32KEY),
        (RegKey::predef(HKEY_CURRENT_USER), "HKCU", KEY_WOW64_64KEY),
    ];
    for (root, hive, flags) in views {
        let Ok(parent) = root.open_subkey_with_flags(APP_PATHS_KEY_PATH, KEY_READ | flags) else {
            continue;
        };
        let physical_parent = if hive == "HKLM" && flags == KEY_WOW64_32KEY {
            wow6432_path(APP_PATHS_KEY_PATH).unwrap_or_else(|| APP_PATHS_KEY_PATH.to_string())
        } else {
            APP_PATHS_KEY_PATH.to_string()
        };
        for exe_name in parent.enum_keys().flatten() {
            let Ok(key) = parent.open_subkey_with_flags(&exe_name, KEY_READ | flags) else {
                continue;
            };
            let raw = reg_str(&key, "");
            if raw.is_empty() {
                continue;
            }
            let target = expand_env(raw.trim().trim_matches('"'))
                .replace('/', "\\")
                .to_ascii_lowercase();
            if target.starts_with(&needle) {
                collector.add_reg(
                    &format!("{}\\{}\\{}", hive, physical_parent, exe_name),
                    "Leftover App Paths entry",
                    "Registry key",
                );
            }
        }
    }
}

fn scan_startup_registrations(collector: &mut LeftoverCollector, location_lower: &str) {
    if location_lower.is_empty() {
        return;
    }
    let needle = format!("{}\\", location_lower);
    let targets: [(RegKey, &str, u32, &str, &str); 6] = [
        (
            RegKey::predef(HKEY_CURRENT_USER),
            "HKCU",
            KEY_WOW64_64KEY,
            r"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
            r"Software\Microsoft\Windows\CurrentVersion\Run",
        ),
        (
            RegKey::predef(HKEY_CURRENT_USER),
            "HKCU",
            KEY_WOW64_64KEY,
            r"HKCU\Software\Microsoft\Windows\CurrentVersion\RunOnce",
            r"Software\Microsoft\Windows\CurrentVersion\RunOnce",
        ),
        (
            RegKey::predef(HKEY_LOCAL_MACHINE),
            "HKLM",
            KEY_WOW64_64KEY,
            r"HKLM\Software\Microsoft\Windows\CurrentVersion\Run",
            r"Software\Microsoft\Windows\CurrentVersion\Run",
        ),
        (
            RegKey::predef(HKEY_LOCAL_MACHINE),
            "HKLM",
            KEY_WOW64_64KEY,
            r"HKLM\Software\Microsoft\Windows\CurrentVersion\RunOnce",
            r"Software\Microsoft\Windows\CurrentVersion\RunOnce",
        ),
        (
            RegKey::predef(HKEY_LOCAL_MACHINE),
            "HKLM",
            KEY_WOW64_32KEY,
            r"HKLM\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
            r"Software\Microsoft\Windows\CurrentVersion\Run",
        ),
        (
            RegKey::predef(HKEY_LOCAL_MACHINE),
            "HKLM",
            KEY_WOW64_32KEY,
            r"HKLM\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce",
            r"Software\Microsoft\Windows\CurrentVersion\RunOnce",
        ),
    ];
    for (root, _, flags, display_prefix, logical_path) in targets {
        let Ok(key) = root.open_subkey_with_flags(logical_path, KEY_READ | flags) else {
            continue;
        };
        for (value_name, _) in key.enum_values().flatten() {
            let Ok(raw) = key.get_value::<String, _>(&value_name) else {
                continue;
            };
            let expanded = expand_env(raw.trim()).replace('/', "\\").to_ascii_lowercase();
            if expanded.contains(&needle) {
                collector.add_reg_value(
                    display_prefix,
                    &value_name,
                    "Leftover startup entry",
                    "Startup registry value",
                );
            }
        }
    }
}

// ---------- verified direct removal / deep cleanup engine ----------

#[derive(Default, Debug)]
struct SweepReport {
    root: PathBuf,
    removed_files: usize,
    removed_dirs: usize,
    freed_bytes: u64,
    preserved: Vec<PathBuf>,
    failed: Vec<(PathBuf, String)>,
    skipped_links: usize,
}

fn reparse_point(path: &Path) -> bool {
    use std::os::windows::fs::MetadataExt;
    const FILE_ATTRIBUTE_REPARSE_POINT: u32 = 0x0400;
    match fs::symlink_metadata(path) {
        Ok(meta) => meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0,
        Err(_) => false,
    }
}

/// Port of the WPF `RemovalDataPolicy`: routine removal never authorizes
/// deleting saves, profiles, personal documents or application settings.
fn is_personal_data_path(path: &Path, root: &Path) -> bool {
    const SEGMENTS: &[&str] = &[
        "userdata", "user data", "user_data", "profiles", "profile", "saves", "save",
        "savedgames", "saved games", "documents", "screenshots", "backups", "backup", "settings",
        "preferences", "config", "configs", "configuration",
    ];
    const EXTENSIONS: &[&str] = &[
        ".sav", ".save", ".sqlite", ".sqlite3", ".db", ".db3", ".ini", ".cfg", ".config", ".json",
        ".xml", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".pdf", ".odt", ".ods", ".csv",
        ".txt", ".jpg", ".jpeg", ".png", ".mp4", ".mp3", ".zip", ".7z", ".bak", ".reg",
    ];
    let p = path.to_string_lossy().replace('/', "\\").to_ascii_lowercase();
    let r = root
        .to_string_lossy()
        .replace('/', "\\")
        .trim_end_matches('\\')
        .to_ascii_lowercase();
    let Some(relative) = p.strip_prefix(&format!("{}\\", r)) else {
        return true;
    };
    if relative.is_empty() {
        return false;
    }
    if relative
        .split('\\')
        .any(|segment| SEGMENTS.contains(&segment))
    {
        return true;
    }
    let extension = Path::new(&p)
        .extension()
        .map(|value| format!(".{}", value.to_string_lossy().to_ascii_lowercase()))
        .unwrap_or_default();
    EXTENSIONS.contains(&extension.as_str())
}

/// Mirrors the WPF direct-removal safety gate: runtime, driver, security and
/// anti-cheat components, Store packages, launcher-managed games and shared
/// containers are never deleted directly.
fn is_sensitive_program(program: &Program) -> bool {
    let text = format!("{} {}", program.name, program.publisher).to_lowercase();
    let tokens: Vec<&str> = text
        .split(|c: char| !c.is_ascii_alphanumeric())
        .filter(|token| !token.is_empty())
        .collect();
    const SENSITIVE_TOKENS: &[&str] = &[
        "runtime", "driver", "drivers", "antivirus", "defender", "security", "vanguard", "sdk",
        "redistributable", "openvpn", "anticheat",
    ];
    if tokens
        .iter()
        .any(|token| SENSITIVE_TOKENS.contains(token))
    {
        return true;
    }
    text.contains("anti-cheat")
        || text.contains("anti cheat")
        || text.contains("tap-windows")
        || text.contains("riot client")
        || text.contains("riot vanguard")
}

fn direct_removal_root(program: &Program) -> Result<PathBuf, String> {
    if is_store_program(program) {
        return Err("Microsoft Store packages are removed through Windows package management.".into());
    }
    if !program.identifier.trim().is_empty() || launcher_kind(program).is_some() {
        return Err("Launcher-managed games are removed through their verified launcher route.".into());
    }
    if is_sensitive_program(program) {
        return Err(
            "System components, runtimes, drivers and security software are not removed directly."
                .into(),
        );
    }
    let raw = program.location.trim();
    if raw.is_empty() {
        return Err("The installation folder is unknown.".into());
    }
    if raw.contains('\0') {
        return Err("The installation folder path is not valid.".into());
    }
    let path = PathBuf::from(raw);
    if !path.is_absolute()
        || path
            .components()
            .any(|component| matches!(component, std::path::Component::ParentDir))
    {
        return Err("The installation folder path is not safe for direct removal.".into());
    }
    if !path_is_safe_leftover(&path) {
        return Err("This folder is protected and cannot be removed directly.".into());
    }
    if crate::util::has_reparse_component(&path) {
        return Err("Removal through a symbolic link or junction is not supported.".into());
    }
    let normalized = strip_verbatim_prefix(raw)
        .replace('/', "\\")
        .trim_end_matches('\\')
        .to_ascii_lowercase();
    let mut shared: Vec<String> = Vec::new();
    for var in ["ProgramFiles", "ProgramFiles(x86)", "ProgramW6432"] {
        if let Ok(value) = std::env::var(var) {
            shared.push(format!(
                "{}\\Common Files",
                value.trim_end_matches(['\\', '/'])
            ));
        }
    }
    if let Ok(local) = std::env::var("LOCALAPPDATA") {
        shared.push(format!("{}\\Programs", local.trim_end_matches(['\\', '/'])));
    }
    if let Ok(roaming) = std::env::var("APPDATA") {
        shared.push(format!("{}\\Programs", roaming.trim_end_matches(['\\', '/'])));
    }
    for dir in crate::util::download_dirs() {
        shared.push(dir.to_string_lossy().to_string());
    }
    for dir in crate::util::desktop_dirs() {
        shared.push(dir.to_string_lossy().to_string());
    }
    if shared
        .iter()
        .any(|item| item.replace('/', "\\").trim_end_matches('\\').to_ascii_lowercase() == normalized)
    {
        return Err("A shared or personal folder cannot be removed as an application.".into());
    }
    if !path.is_dir() {
        return Err("The installation folder does not exist as a folder.".into());
    }
    Ok(path)
}

/// True when the installation folder still holds any file that is not
/// deliberately preserved personal data (used to verify direct removal).
fn location_has_installed_payload(location: &str) -> bool {
    let trimmed = location.trim();
    if trimmed.is_empty() {
        return false;
    }
    let root = Path::new(trimmed);
    match fs::metadata(root) {
        Ok(meta) if meta.is_dir() => {
            for entry in walkdir::WalkDir::new(root)
                .follow_links(false)
                .min_depth(1)
                .into_iter()
            {
                let Ok(entry) = entry else {
                    return true;
                };
                let path = entry.path();
                if entry.file_type().is_dir() {
                    if entry.depth() > 0 && reparse_point(path) {
                        return true;
                    }
                    continue;
                }
                if !is_personal_data_path(path, root) {
                    return true;
                }
            }
            false
        }
        Ok(meta) => meta.len() > 0,
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => false,
        Err(_) => true,
    }
}

/// Deletes everything inside the verified installation folder except personal
/// data (saves/settings/documents), removes emptied folders, and retries
/// locked files once after a short settle delay. Never follows links.
fn sweep_installation(program: &Program) -> Result<SweepReport, String> {
    let root = direct_removal_root(program)?;
    let mut report = SweepReport {
        root: root.clone(),
        ..Default::default()
    };
    if reparse_point(&root) {
        return Err("Removal through a symbolic link or junction is not supported.".into());
    }
    if !root.is_dir() {
        return Ok(report);
    }
    let mut files: Vec<PathBuf> = Vec::new();
    let mut dirs: Vec<PathBuf> = Vec::new();
    for entry in walkdir::WalkDir::new(&root)
        .follow_links(false)
        .min_depth(1)
        .into_iter()
    {
        let Ok(entry) = entry else { continue };
        let path = entry.path().to_path_buf();
        if reparse_point(&path) {
            report.skipped_links += 1;
            continue;
        }
        if entry.file_type().is_dir() {
            dirs.push(path);
        } else if is_personal_data_path(&path, &root) {
            report.preserved.push(path);
        } else {
            files.push(path);
        }
    }

    let mut pending: Vec<PathBuf> = files;
    for attempt in 0..2 {
        if pending.is_empty() {
            break;
        }
        if attempt == 1 {
            std::thread::sleep(Duration::from_millis(500));
        }
        let mut failed_round: Vec<(PathBuf, String)> = Vec::new();
        for path in pending.drain(..) {
            if fs::symlink_metadata(&path).is_err() {
                continue;
            }
            if reparse_point(&path) {
                report.skipped_links += 1;
                continue;
            }
            let size = fs::symlink_metadata(&path).map(|meta| meta.len()).unwrap_or(0);
            match force_remove_path(&path) {
                Ok(()) => {
                    report.removed_files += 1;
                    report.freed_bytes = report.freed_bytes.saturating_add(size);
                }
                Err(error) => failed_round.push((path, error.to_string())),
            }
        }
        if attempt == 0 {
            pending = failed_round.into_iter().map(|(path, _)| path).collect();
        } else {
            report.failed = failed_round;
        }
    }

    dirs.sort_by_key(|path| std::cmp::Reverse(path.components().count()));
    for dir in dirs {
        if reparse_point(&dir) || is_personal_data_path(&dir, &root) {
            continue;
        }
        let empty = fs::read_dir(&dir)
            .map(|mut entries| entries.next().is_none())
            .unwrap_or(false);
        if !empty {
            continue;
        }
        if fs::remove_dir(&dir).is_ok() {
            report.removed_dirs += 1;
        }
    }
    if root.is_dir() {
        let empty = fs::read_dir(&root)
            .map(|mut entries| entries.next().is_none())
            .unwrap_or(false);
        if empty && fs::remove_dir(&root).is_ok() {
            report.removed_dirs += 1;
        }
    }
    Ok(report)
}

fn auto_close_scope_safe(program: &Program) -> bool {
    let raw = program.location.trim();
    if raw.is_empty() || raw.contains('\0') {
        return false;
    }
    let path = PathBuf::from(raw);
    if !path.is_absolute()
        || path
            .components()
            .any(|component| matches!(component, std::path::Component::ParentDir))
    {
        return false;
    }
    let cleaned = strip_verbatim_prefix(raw).replace('/', "\\");
    if cleaned.trim_end_matches('\\').len() <= 3 {
        return false;
    }
    if is_protected_root(&cleaned)
        || is_protected_or_ancestor(&cleaned)
        || is_protected_anchor(&cleaned)
        || is_windows_apps_path(&cleaned)
    {
        return false;
    }
    if reparse_point(&path) || crate::util::has_reparse_component(&path) {
        return false;
    }
    true
}

fn process_name_auto_close_safe(name: &str) -> bool {
    let lower = name.trim().to_ascii_lowercase();
    if lower.is_empty() || lower.starts_with("polar") {
        return false;
    }
    const KEEP: &[&str] = &[
        "explorer", "csrss", "wininit", "winlogon", "services", "lsass", "smss", "system",
        "registry", "memory compression", "dwm", "fontdrvhost", "sihost", "taskhostw", "ctfmon",
        "searchhost", "startmenuexperiencehost", "shellexperiencehost", "runtimebroker",
        "applicationframehost", "svchost", "conhost", "cmd", "powershell", "pwsh", "reg",
        "msiexec", "tiworker", "trustedinstaller", "wudfhost", "audiodg", "spoolsv", "taskmgr",
        "searchapp", "textinputhost", "lockapp", "useroobebroker", "securityhealthsystray",
        "securityhealthservice", "msmpeng", "nissrv", "windefend", "easyanticheat",
        "easyanticheat_eos", "start_protected_game", "beservice", "bedaisy", "vgc", "vgtray",
        "riotclientservices", "riotclientux", "riotclientcrashhandler",
    ];
    !KEEP.contains(&lower.as_str())
}

fn close_process_list(processes: &[ProcessInfo]) -> Vec<ActionResult> {
    let mut results = Vec::new();
    for process in processes {
        let script = format!("Stop-Process -Id {} -Force -ErrorAction Stop", process.id);
        let display = format!("{} (PID {})", process.name, process.id);
        match run_powershell(&script, 15000) {
            Ok((0, _, _)) => results.push(ActionResult {
                path: display,
                success: true,
                error: None,
                freed_bytes: 0,
            }),
            Ok((_, _, err)) => results.push(ActionResult {
                path: display,
                success: false,
                error: Some(err.trim().chars().take(200).collect()),
                freed_bytes: 0,
            }),
            Err(error) => results.push(ActionResult {
                path: display,
                success: false,
                error: Some(error),
                freed_bytes: 0,
            }),
        }
    }
    results
}

/// Closes only processes that run from the verified installation folder and
/// are not Windows-critical, security or anti-cheat processes. Sensitive
/// programs are never auto-closed; their official uninstaller handles them.
fn auto_close_blocking_processes(program: &Program) -> Vec<ActionResult> {
    if is_sensitive_program(program) || !auto_close_scope_safe(program) {
        return Vec::new();
    }
    let targets: Vec<ProcessInfo> = blocking_processes_inner(program)
        .into_iter()
        .filter(|process| process_name_auto_close_safe(&process.name))
        .collect();
    close_process_list(&targets)
}

fn scan_and_auto_clean(
    program: &Program,
    operation_id: &str,
    sweep: Option<&SweepReport>,
    options: &UninstallOptions,
    progress: &mut dyn FnMut(&str, &str),
) -> (LeftoverScan, Option<CleanupOutcome>) {
    progress("scanning_leftovers", "Scanning for leftover files, folders and registry keys");
    let scan = scan_leftovers_with_sweep(program, sweep);
    if !options.auto_clean {
        return (scan, None);
    }
    let eligible: Vec<LeftoverItem> = scan
        .items
        .iter()
        .filter(|item| item.auto_clean && !item.preserved)
        .cloned()
        .collect();
    if eligible.is_empty() {
        return (scan, None);
    }
    progress(
        "cleaning_leftovers",
        "Backing up and cleaning eligible leftover registry entries, shortcuts and application-data folders",
    );
    let cleanup = remove_leftovers_inner(&eligible, &program.name, options.quarantine, operation_id);
    let cleaned: std::collections::HashSet<String> = cleanup
        .items
        .iter()
        .filter(|result| result.success)
        .map(|result| result.path.to_ascii_lowercase())
        .collect();
    let remaining: Vec<LeftoverItem> = scan
        .items
        .into_iter()
        .filter(|item| {
            !(item.auto_clean
                && !item.preserved
                && cleaned.contains(&item.path.to_ascii_lowercase()))
        })
        .collect();
    let total = remaining.iter().map(|item| item.size_bytes).sum();
    (
        LeftoverScan {
            items: remaining,
            total_bytes: total,
            scanned_at: now_iso(),
        },
        Some(cleanup),
    )
}

fn empty_leftover_scan() -> LeftoverScan {
    LeftoverScan {
        items: Vec::new(),
        total_bytes: 0,
        scanned_at: now_iso(),
    }
}

/// Finds registry keys and files that an application left behind.
pub fn scan_leftovers_inner(program: &Program) -> LeftoverScan {
    scan_leftovers_with_sweep(program, None)
}

/// Leftover scan used after the deep-removal pass. When `sweep` is present,
/// the installation folder itself was already processed, so only the files
/// that were deliberately preserved or could not be removed are listed
/// (never the whole folder as one ambiguous item).
fn scan_leftovers_with_sweep(program: &Program, sweep: Option<&SweepReport>) -> LeftoverScan {
    let mut collector = LeftoverCollector::new();
    let variants = name_variants(&program.name);
    let publisher_variants = publisher_variants(&program.publisher);
    let location_lower = normalized_location(&program.location);

    // 1. Residual exact uninstall registration (in either registry view).
    if !program.registry_key.trim().is_empty() {
        let key = program.registry_key.trim();
        collector.add_existing_reg(key, "Leftover uninstall registration", "Registry key");
        if let Some(twin) = reg_twin_path(key) {
            collector.add_existing_reg(&twin, "Leftover uninstall registration", "Registry key");
        }
    }

    // 1b. Launcher-specific per-game registration keys that survive a failed
    // removal. Only the exact product identity is targeted; shared launcher
    // roots and other games' entries are never listed.
    if let Some(kind) = launcher_kind(program) {
        let mut launcher_keys: Vec<String> = Vec::new();
        match kind {
            "ubisoft" => {
                if let Some(id) = identifier_value(program, "ubisoft:") {
                    if crate::launchers::safe_token(id) {
                        for hive in ["HKCU", "HKLM"] {
                            launcher_keys.push(format!(
                                r"{}\SOFTWARE\Ubisoft\Launcher\Installs\{}",
                                hive, id
                            ));
                        }
                    }
                }
            }
            "gog" => {
                if let Some(id) = identifier_value(program, "gog:") {
                    if !id.is_empty() && id.chars().all(|c| c.is_ascii_digit()) {
                        for hive in ["HKCU", "HKLM"] {
                            launcher_keys.push(format!(
                                r"{}\SOFTWARE\GOG.com\Games\{}",
                                hive, id
                            ));
                        }
                    }
                }
            }
            "rockstar" => {
                if let Some(name) = identifier_value(program, "rockstar:") {
                    if crate::launchers::safe_token(name) {
                        for hive in ["HKCU", "HKLM"] {
                            launcher_keys.push(format!(
                                r"{}\SOFTWARE\Rockstar Games\{}",
                                hive, name
                            ));
                        }
                    }
                }
            }
            _ => {}
        }
        for key in launcher_keys {
            collector.add_existing_reg(
                &key,
                "Leftover launcher registration",
                "Registry key",
            );
        }
    }

    // 2. Duplicate Add/Remove Programs entries for the same product identity.
    if !program.registry_key.trim().is_empty() {
        let records = uninstall_install_records();
        scan_duplicate_registrations(&mut collector, program, &records);
    }

    // 3. Per-user / machine software keys that carry the exact application name.
    for variant in &variants {
        for base in [
            format!(r"Software\{}", variant),
            format!(r"Software\WOW6432Node\{}", variant),
        ] {
            for root in ["HKCU", "HKLM"] {
                if base.starts_with("Software\\WOW6432Node") && root == "HKCU" {
                    continue;
                }
                let full = format!("{}\\{}", root, base);
                collector.add_existing_reg(&full, "Leftover application settings", "Registry key");
            }
        }
        for publisher in &publisher_variants {
            for root in ["HKCU", "HKLM"] {
                let full = format!(r"{}\Software\{}\{}", root, publisher, variant);
                collector.add_existing_reg(&full, "Leftover application settings", "Registry key");
                if root == "HKLM" {
                    let wow = format!(r"HKLM\Software\WOW6432Node\{}\{}", publisher, variant);
                    collector.add_existing_reg(&wow, "Leftover application settings", "Registry key");
                }
            }
        }
    }

    // 4. App Paths registrations and startup entries that point inside the
    // verified installation folder.
    scan_app_path_registrations(&mut collector, &location_lower);
    scan_startup_registrations(&mut collector, &location_lower);

    // 5. Installation folder remnants. After a deep sweep the folder was
    // already processed file by file, so only preserved/failed files are listed.
    let covered_by_sweep = !program.location.trim().is_empty()
        && sweep
            .map(|report| {
                normalized_location(program.location.trim())
                    == normalized_location(&report.root.to_string_lossy())
            })
            .unwrap_or(false);
    if !covered_by_sweep
        && !is_store_program(program)
        && !program.location.trim().is_empty()
    {
        let loc = Path::new(program.location.trim());
        let path_is_dir = loc.is_dir();
        if loc.exists() {
            let label = if path_is_dir {
                "Remaining installation files"
            } else {
                "Remaining installation file"
            };
            if path_is_dir {
                collector.add_path(loc, "folder", label, "Folder");
            } else {
                collector.add_path(loc, "file", label, "File");
            }
        }
    }

    // 6. Application data folders named after the application, optionally
    // nested below a publisher/vendor folder. Exact application-owned
    // folders under Local/Roaming AppData, ProgramData and the per-user
    // Programs folder are high-confidence leftovers for a verified Deep
    // Uninstall, so the automatic cleanup pass removes (or quarantines)
    // them instead of leaving them behind for manual review. Games, Store
    // packages and sensitive components stay review-only and protected.
    let auto_clean_data = !is_sensitive_program(program)
        && launcher_kind(program).is_none()
        && !is_store_program(program);
    let env_roots = [
        ("LOCALAPPDATA", "Local application data"),
        ("APPDATA", "Roaming application data"),
        ("PROGRAMDATA", "Shared application data"),
    ];
    for (var, label) in env_roots {
        if let Some(base) = std::env::var_os(var) {
            let base = PathBuf::from(base);
            for variant in &variants {
                let candidate = base.join(variant);
                if candidate.exists() {
                    collector.add_path_flags(
                        &candidate,
                        "folder",
                        label,
                        "Application data folder",
                        auto_clean_data,
                        false,
                    );
                }
            }
            for publisher in &publisher_variants {
                for variant in &variants {
                    let candidate = base.join(publisher).join(variant);
                    if candidate.exists() {
                        collector.add_path_flags(
                            &candidate,
                            "folder",
                            label,
                            "Application data folder",
                            auto_clean_data,
                            false,
                        );
                    }
                }
            }
        }
    }
    if let Some(local) = std::env::var_os("LOCALAPPDATA") {
        let programs = PathBuf::from(&local).join("Programs");
        for variant in &variants {
            let candidate = programs.join(variant);
            if candidate.exists() {
                collector.add_path_flags(
                    &candidate,
                    "folder",
                    "Installed per-user application files",
                    "Application folder",
                    auto_clean_data,
                    false,
                );
            }
            for publisher in &publisher_variants {
                let nested = programs.join(publisher).join(variant);
                if nested.exists() {
                    collector.add_path_flags(
                        &nested,
                        "folder",
                        "Installed per-user application files",
                        "Application folder",
                        auto_clean_data,
                        false,
                    );
                }
            }
        }
        // Store packages keep per-user data under Packages\<family>. Windows
        // owns that folder's lifecycle (Remove-AppxPackage clears it) and the
        // whole folder is never offered for deletion here; only the exact
        // package registration is verified above.
    }

    // 7. Start menu and desktop shortcuts that belong to the application.
    // Use real Known Folders so OneDrive-redirected Desktops are included.
    let match_tokens: Vec<String> = variants
        .iter()
        .map(|v| normalize_token(v))
        .filter(|v| v.len() >= 3)
        .collect();
    if !match_tokens.is_empty() {
        let mut shortcut_roots: Vec<PathBuf> = crate::util::start_menu_program_dirs();
        shortcut_roots.extend(crate::util::desktop_dirs());
        for root in shortcut_roots {
            for entry in walkdir::WalkDir::new(&root)
                .max_depth(6)
                .follow_links(false)
                .into_iter()
                .flatten()
            {
                let path = entry.path();
                if !path.is_file() {
                    continue;
                }
                let extension = path
                    .extension()
                    .map(|e| e.to_string_lossy().to_lowercase())
                    .unwrap_or_default();
                if extension != "lnk" && extension != "url" {
                    continue;
                }
                let stem = path
                    .file_stem()
                    .map(|s| s.to_string_lossy().to_string())
                    .unwrap_or_default();
                let matches = match_tokens
                    .iter()
                    .any(|token| shortcut_stem_matches_token(&stem, token));
                if matches {
                    let name = path
                        .file_name()
                        .map(|n| n.to_string_lossy().to_string())
                        .unwrap_or_default();
                    collector.add_path_flags(
                        path,
                        "file",
                        "Leftover shortcut",
                        &name,
                        true,
                        false,
                    );
                }
            }
        }
    }

    // 8. Files intentionally preserved or not removable inside the swept
    // installation folder are listed individually for transparent review.
    if let Some(report) = sweep {
        for path in &report.preserved {
            collector.add_path_flags(
                path,
                "file",
                "Preserved personal data",
                "Preserved personal settings or files",
                false,
                true,
            );
        }
        for (path, error) in &report.failed {
            let kind = if path.is_dir() { "folder" } else { "file" };
            let detail = format!("Could not be removed: {}", error);
            collector.add_path_flags(path, kind, "Remaining installation file", &detail, false, false);
        }
    }

    let total = collector.items.iter().map(|i| i.size_bytes).sum();
    LeftoverScan {
        items: collector.items,
        total_bytes: total,
        scanned_at: now_iso(),
    }
}

/// Legacy official-uninstaller-only entry point used by base regression tests.
pub fn run_uninstall_inner(state: &AppState, program: &Program) -> UninstallOutcome {
    run_uninstall_with_progress(state, program, &UninstallOptions::official_only(), &mut |_, _| {})
}

/// Deep Uninstall: the full strong flow used by the app.
/// 1. Closes processes running from the installation folder (safe names only).
/// 2. Runs the official uninstaller with verified command resolution.
/// 3. Verifies removal (or performs verified direct removal when no official
///    uninstaller exists and the folder passes the direct-removal safety gate).
/// 4. Sweeps remaining installation files while preserving personal data.
/// 5. Scans leftovers and automatically cleans eligible registry entries and
///    shortcuts with a `.reg` backup / Quarantine copy.
pub fn run_uninstall_with_progress(
    state: &AppState,
    program: &Program,
    options: &UninstallOptions,
    progress: &mut dyn FnMut(&str, &str),
) -> UninstallOutcome {
    let operation_id = state.next_operation_id();
    let size_before = size_before_removal(program);
    let icon_before = capture_program_icon(program);

    progress("preparing", "Preparing deep removal");
    let mut closed_processes: Vec<String> = Vec::new();
    if options.auto_close_processes
        && !is_sensitive_program(program)
        && auto_close_scope_safe(program)
    {
        progress(
            "closing_processes",
            "Closing processes running from the installation folder",
        );
        for result in auto_close_blocking_processes(program) {
            if result.success {
                closed_processes.push(result.path);
            }
        }
    }

    progress("running_uninstaller", "Running the official uninstaller");
    let exec = execute_uninstall(program);
    let mut attempts = 1u32;
    let mut exit_code: Option<i32> = None;
    let mut message = String::new();
    let mut verified = false;
    let mut unavailable = false;
    let mut direct_removal = false;
    let mut cleanup_outcome: Option<CleanupOutcome> = None;
    let mut sweep_report: Option<SweepReport> = None;
    let mut leftovers = empty_leftover_scan();

    match exec {
        Ok(ExecOutcome::Exit(code)) => {
            exit_code = Some(code);
            progress("verifying", "Verifying application removal");
            let (ok, reason) = verify_removed(program);
            if ok {
                verified = true;
                message = reason;
            } else {
                attempts = 2;
                verified = wait_for_removal(program, Duration::from_secs(10));
                if verified {
                    let (_, done_reason) = verify_removed(program);
                    message = done_reason;
                } else {
                    let (_, latest_reason) = verify_removed(program);
                    let final_reason = if latest_reason.trim().is_empty() {
                        reason
                    } else {
                        latest_reason
                    };
                    message = unverified_exit_message(code, &final_reason);
                }
            }
        }
        Ok(ExecOutcome::Timeout) => {
            attempts = 2;
            progress("verifying", "Verifying application removal");
            verified = verify_removed(program).0;
            message = if verified {
                "The application was removed.".into()
            } else {
                "The uninstall was started, but it has not finished yet. Complete the uninstall in its launcher, then re-check.".into()
            };
        }
        Err(error) => {
            let lower = error.to_lowercase();
            let route_missing = lower.contains("no registered uninstall")
                || lower.contains("no registered launcher removal")
                || lower.contains("no registered uninstall command")
                || lower.contains("could not be parsed")
                || lower.contains("unsupported format")
                || lower.contains("not an executable program")
                || lower.contains("was not found")
                || lower.contains("windows could not open")
                || lower.contains("could not be started")
                || lower.contains("could not start")
                || lower.contains("shell commands are not allowed")
                || lower.contains("does not name a product");
            let direct_candidate = options.direct_sweep
                && route_missing
                && launcher_kind(program).is_none()
                && direct_removal_root(program).map(|root| root.is_dir()).unwrap_or(false);
            if direct_candidate {
                direct_removal = true;
                progress(
                    "removing_files",
                    "Removing verified installation files while preserving personal data",
                );
                match sweep_installation(program) {
                    Ok(report) => {
                        let failed = report.failed.len();
                        let sample = report
                            .failed
                            .iter()
                            .take(3)
                            .map(|(path, err)| format!("{} ({})", path.display(), err))
                            .collect::<Vec<_>>()
                            .join("; ");
                        sweep_report = Some(report);
                        if failed > 0 {
                            message = format!(
                                "{} installation file(s) could not be removed: {}. Close the listed processes or check permissions, then retry.",
                                failed, sample
                            );
                        }
                    }
                    Err(root_error) => {
                        unavailable = true;
                        message = format!("{} {}", error, root_error);
                    }
                }
            } else {
                unavailable = route_missing
                    || lower.contains("package identifier is missing")
                    || lower.contains("windows installer (msiexec.exe) was not found");
                message = error;
            }
        }
    }

    if direct_removal && sweep_report.as_ref().map(|r| r.failed.is_empty()).unwrap_or(false) {
        let (scan, cleanup) = scan_and_auto_clean(
            program,
            &operation_id,
            sweep_report.as_ref(),
            options,
            progress,
        );
        leftovers = scan;
        cleanup_outcome = cleanup;
        progress("verifying", "Verifying application removal");
        let (ok, reason) = verify_removed(program);
        verified = ok;
        unavailable = false;
        message = if ok {
            let preserved = sweep_report.as_ref().map(|r| r.preserved.len()).unwrap_or(0);
            if preserved > 0 {
                "The application files were removed directly. Personal settings and files were preserved for your review.".into()
            } else {
                "The application was removed directly and its leftover registration and data were cleaned.".into()
            }
        } else {
            format!(
                "{}. Close the listed processes or check permissions, then retry.",
                trim_reason(&reason)
            )
        };
    } else if verified {
        // Official removal verified: sweep the remaining payload when safe,
        // then scan and auto-clean eligible leftovers.
        if options.direct_sweep
            && launcher_kind(program).is_none()
            && !is_sensitive_program(program)
        {
            if let Ok(root) = direct_removal_root(program) {
                if root.is_dir() {
                    progress(
                        "removing_files",
                        "Removing remaining installation files while preserving personal data",
                    );
                    if let Ok(report) = sweep_installation(program) {
                        sweep_report = Some(report);
                    }
                }
            }
        }
        let (scan, cleanup) = scan_and_auto_clean(
            program,
            &operation_id,
            sweep_report.as_ref(),
            options,
            progress,
        );
        leftovers = scan;
        cleanup_outcome = cleanup;
    }

    let history_recorded = if verified {
        record_removal(program, &operation_id, size_before, &message, icon_before)
    } else {
        false
    };
    let preserved_count = leftovers.items.iter().filter(|item| item.preserved).count();
    progress("done", "Finishing deep removal");
    UninstallOutcome {
        operation_id,
        program_id: program.id.clone(),
        name: program.name.clone(),
        status: if verified {
            "verified".into()
        } else if unavailable {
            "unavailable".into()
        } else {
            "unverified".into()
        },
        verified,
        message,
        exit_code,
        size_bytes: size_before,
        history_recorded,
        leftovers,
        attempts,
        closed_processes,
        direct_removal,
        cleanup: cleanup_outcome,
        preserved_count,
    }
}

pub fn recheck_removal_inner(state: &AppState, program: &Program, operation_id: Option<String>) -> UninstallOutcome {
    let operation_id = operation_id.unwrap_or_else(|| state.next_operation_id());
    let (verified, reason) = verify_removed(program);
    let size_before = size_before_removal(program);
    let icon_before = capture_program_icon(program);
    let (leftovers, history_recorded) = if verified {
        let leftovers = scan_leftovers_inner(program);
        let recorded = record_removal(program, &operation_id, size_before, &reason, icon_before);
        (leftovers, recorded)
    } else {
        (
            LeftoverScan {
                items: Vec::new(),
                total_bytes: 0,
                scanned_at: now_iso(),
            },
            false,
        )
    };
    UninstallOutcome {
        operation_id,
        program_id: program.id.clone(),
        name: program.name.clone(),
        status: if verified { "verified".into() } else { "unverified".into() },
        verified,
        message: if verified {
            reason
        } else {
            format!(
                "{}. Close the application or finish its uninstaller, then re-check.",
                trim_reason(&reason)
            )
        },
        exit_code: None,
        size_bytes: size_before,
        history_recorded,
        leftovers,
        attempts: 1,
        closed_processes: Vec::new(),
        direct_removal: false,
        cleanup: None,
        preserved_count: 0,
    }
}

pub fn blocking_processes_inner(program: &Program) -> Vec<ProcessInfo> {
    if program.location.trim().is_empty() {
        return Vec::new();
    }
    let prefix = format!("{}\\", program.location.trim_end_matches(['\\', '/']));
    let script = format!(
        "Get-Process -ErrorAction SilentlyContinue | Where-Object {{ $_.Path -and $_.Path.StartsWith('{}',[System.StringComparison]::OrdinalIgnoreCase) }} | Select-Object Id,ProcessName,Path | ConvertTo-Json -Compress",
        ps_quote(&prefix)
    );
    let Ok((code, stdout, _)) = run_powershell(&script, 20000) else {
        return Vec::new();
    };
    if code != 0 {
        return Vec::new();
    }
    let trimmed = stdout.trim();
    if trimmed.is_empty() {
        return Vec::new();
    }
    let Ok(value) = serde_json::from_str::<Value>(trimmed) else {
        return Vec::new();
    };
    let items: Vec<Value> = match value {
        Value::Array(a) => a,
        Value::Object(_) => vec![value],
        _ => Vec::new(),
    };
    let mut out = Vec::new();
    for item in items {
        // Skip this application and its own helper shells.
        let id = item.get("Id").and_then(|v| v.as_u64()).unwrap_or(0) as u32;
        let name = item.get("ProcessName").and_then(|v| v.as_str()).unwrap_or("").to_string();
        let path = item.get("Path").and_then(|v| v.as_str()).unwrap_or("").to_string();
        if id == 0 || name.is_empty() || id == std::process::id() {
            continue;
        }
        let lower_name = name.to_lowercase();
        if lower_name == "polar-uninstaller-tauri" || lower_name == "polar-uninstaller" {
            continue;
        }
        out.push(ProcessInfo { id, name, path });
    }
    out
}

pub fn close_blocking_processes_inner(program: &Program) -> Vec<ActionResult> {
    let processes = blocking_processes_inner(program);
    close_process_list(&processes)
}

pub fn remove_leftovers_inner(
    items: &[LeftoverItem],
    owner: &str,
    use_quarantine: bool,
    operation_id: &str,
) -> CleanupOutcome {
    let backup_dir = crate::util::app_data_dir().join("RegistryBackups");
    let _ = fs::create_dir_all(&backup_dir);
    let mut results: Vec<ActionResult> = Vec::new();
    let mut quarantined = 0usize;

    for item in items {
        if item.kind == "registry" {
            let original_path = item.path.trim();
            if (!original_path.to_ascii_uppercase().starts_with("HKLM\\")
                && !original_path.to_ascii_uppercase().starts_with("HKCU\\"))
                || !registry_key_safe_to_delete(original_path)
            {
                results.push(ActionResult {
                    path: item.path.clone(),
                    success: false,
                    error: Some("This registry key is protected and cannot be removed.".into()),
                    freed_bytes: 0,
                });
                continue;
            }
            // Resolve 32-bit HKLM keys to their physical WOW6432Node path so
            // the backup, redirector and delete all hit the same exact key.
            let physical_path = canonical_reg_path(original_path);
            let path = physical_path.as_str();
            if !registry_key_safe_to_delete(path) {
                results.push(ActionResult {
                    path: item.path.clone(),
                    success: false,
                    error: Some("This registry key is protected and cannot be removed.".into()),
                    freed_bytes: 0,
                });
                continue;
            }
            // Always keep a .reg backup before deleting registry data.
            let backup_file = backup_dir.join(format!(
                "{}-{:x}.reg",
                chrono::Local::now().format("%Y%m%d-%H%M%S"),
                fnv1a(path) & 0xffff_ffff
            ));
            let mut export = Command::new("reg.exe");
            export
                .args(["export", path, &backup_file.to_string_lossy(), "/y"])
                .creation_flags(CREATE_NO_WINDOW);
            let _ = export.output();
            match delete_reg_key(path) {
                Ok(()) => results.push(ActionResult {
                    path: item.path.clone(),
                    success: true,
                    error: None,
                    freed_bytes: 0,
                }),
                Err(e) => results.push(ActionResult {
                    path: item.path.clone(),
                    success: false,
                    error: Some(e),
                    freed_bytes: 0,
                }),
            }
            continue;
        }
        if item.kind == "registry_value" {
            let Some((key_path, value_name)) = item.path.split_once('|') else {
                results.push(ActionResult {
                    path: item.path.clone(),
                    success: false,
                    error: Some("Unsupported registry value path.".into()),
                    freed_bytes: 0,
                });
                continue;
            };
            let key_path = key_path.trim();
            if (!key_path.to_ascii_uppercase().starts_with("HKLM\\")
                && !key_path.to_ascii_uppercase().starts_with("HKCU\\"))
                || !registry_value_safe_to_delete(key_path, value_name)
            {
                results.push(ActionResult {
                    path: item.path.clone(),
                    success: false,
                    error: Some("This registry value is protected and cannot be removed.".into()),
                    freed_bytes: 0,
                });
                continue;
            }
            let target_key = canonical_reg_path(key_path);
            if !registry_value_safe_to_delete(&target_key, value_name) {
                results.push(ActionResult {
                    path: item.path.clone(),
                    success: false,
                    error: Some("This registry value is protected and cannot be removed.".into()),
                    freed_bytes: 0,
                });
                continue;
            }
            let backup_file = backup_dir.join(format!(
                "{}-{:x}.reg",
                chrono::Local::now().format("%Y%m%d-%H%M%S"),
                fnv1a(&item.path) & 0xffff_ffff
            ));
            let mut export = Command::new("reg.exe");
            export
                .args(["export", &target_key, &backup_file.to_string_lossy(), "/y"])
                .creation_flags(CREATE_NO_WINDOW);
            let _ = export.output();
            match delete_reg_value(&target_key, value_name) {
                Ok(()) => results.push(ActionResult {
                    path: item.path.clone(),
                    success: true,
                    error: None,
                    freed_bytes: 0,
                }),
                Err(e) => results.push(ActionResult {
                    path: item.path.clone(),
                    success: false,
                    error: Some(e),
                    freed_bytes: 0,
                }),
            }
            continue;
        }
        if item.kind != "folder" && item.kind != "file" {
            results.push(ActionResult {
                path: item.path.clone(),
                success: false,
                error: Some("Unsupported leftover item type.".into()),
                freed_bytes: 0,
            });
            continue;
        }
        let path = PathBuf::from(item.path.trim());
        if !path.exists() {
            results.push(ActionResult {
                path: item.path.clone(),
                success: false,
                error: Some("The item no longer exists.".into()),
                freed_bytes: 0,
            });
            continue;
        }
        let path_str = path.to_string_lossy().to_string();
        if !path.is_absolute() || !path_is_safe_leftover(&path) {
            results.push(ActionResult {
                path: item.path.clone(),
                success: false,
                error: Some("This path is protected and cannot be removed.".into()),
                freed_bytes: 0,
            });
            continue;
        }
        if use_quarantine {
            let outcome = quarantine::quarantine_paths(&[path_str], owner, &item.label);
            for result in outcome {
                if result.success {
                    quarantined += 1;
                }
                results.push(result);
            }
        } else {
            let size = if path.is_dir() {
                dir_size(&path).0
            } else {
                fs::metadata(&path).map(|m| m.len()).unwrap_or(0)
            };
            match force_remove_path(&path) {
                Ok(()) => results.push(ActionResult {
                    path: path_str,
                    success: true,
                    error: None,
                    freed_bytes: size,
                }),
                Err(e) => results.push(ActionResult {
                    path: path_str,
                    success: false,
                    error: Some(e.to_string()),
                    freed_bytes: 0,
                }),
            }
        }
    }
    let freed_bytes: u64 = results.iter().filter(|r| r.success).map(|r| r.freed_bytes).sum();
    if freed_bytes > 0 {
        let joined: String = items.iter().map(|i| i.path.as_str()).collect::<Vec<_>>().join("|");
        add_space_freed(
            &format!(
                "leftover:{}:{}:{:x}",
                operation_id,
                chrono::Local::now().timestamp_nanos_opt().unwrap_or(0),
                fnv1a(&joined)
            ),
            freed_bytes,
        );
    }
    CleanupOutcome {
        items: results,
        freed_bytes,
        quarantined,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::{AtomicU64, Ordering};

    static TEST_SEQ: AtomicU64 = AtomicU64::new(0);

    struct TempDir {
        path: PathBuf,
    }

    impl TempDir {
        fn new(tag: &str) -> Self {
            let seq = TEST_SEQ.fetch_add(1, Ordering::Relaxed);
            let path = std::env::temp_dir().join(format!(
                "Polar Test {}-{}-{}",
                tag,
                std::process::id(),
                seq
            ));
            let _ = fs::remove_dir_all(&path);
            fs::create_dir_all(&path).unwrap();
            Self { path }
        }

        fn path(&self) -> &Path {
            &self.path
        }
    }

    impl Drop for TempDir {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.path);
        }
    }

    fn system_dir() -> PathBuf {
        PathBuf::from(std::env::var("SystemRoot").unwrap_or_else(|_| r"C:\Windows".into()))
            .join("System32")
    }

    fn copy_notepad(destination: &Path) {
        let source = system_dir().join("notepad.exe");
        if let Some(parent) = destination.parent() {
            fs::create_dir_all(parent).unwrap();
        }
        fs::copy(source, destination).unwrap();
    }

    fn program_stub(name: &str) -> Program {
        let mut program = Program::empty(name);
        program.source = "Windows".into();
        program
    }

    fn unique_key(prefix: &str) -> String {
        let seq = TEST_SEQ.fetch_add(1, Ordering::Relaxed);
        format!("PolarTest-{}-{}-{}", prefix, std::process::id(), seq)
    }

    struct TestRegKey {
        key_name: String,
        full_path: String,
        subkey: String,
    }

    impl TestRegKey {
        fn create(prefix: &str, values: &[(&str, &str)]) -> Self {
            let key_name = unique_key(prefix);
            let subkey = format!(
                r"Software\Microsoft\Windows\CurrentVersion\Uninstall\{}",
                key_name
            );
            let hkcu = RegKey::predef(HKEY_CURRENT_USER);
            let (key, _) = hkcu.create_subkey(&subkey).unwrap();
            for (name, value) in values {
                key.set_value(name, value).unwrap();
            }
            drop(key);
            Self {
                key_name,
                full_path: format!(r"HKCU\{}", subkey),
                subkey,
            }
        }

        fn delete(&self) {
            let hkcu = RegKey::predef(HKEY_CURRENT_USER);
            let _ = hkcu.delete_subkey_all(&self.subkey);
        }
    }

    impl Drop for TestRegKey {
        fn drop(&mut self) {
            let hkcu = RegKey::predef(HKEY_CURRENT_USER);
            let _ = hkcu.delete_subkey_all(&self.subkey);
        }
    }

    struct TestHkcuKey {
        full_path: String,
        subkey: String,
    }

    impl TestHkcuKey {
        fn create(subkey: &str, values: &[(&str, &str)]) -> Self {
            let hkcu = RegKey::predef(HKEY_CURRENT_USER);
            let (key, _) = hkcu.create_subkey(subkey).unwrap();
            for (name, value) in values {
                key.set_value(name, value).unwrap();
            }
            drop(key);
            Self {
                full_path: format!(r"HKCU\{}", subkey),
                subkey: subkey.to_string(),
            }
        }
    }

    impl Drop for TestHkcuKey {
        fn drop(&mut self) {
            let hkcu = RegKey::predef(HKEY_CURRENT_USER);
            let _ = hkcu.delete_subkey_all(&self.subkey);
            let Some((parent, _)) = self.subkey.rsplit_once('\\') else {
                return;
            };
            let lower = parent.to_ascii_lowercase();
            if lower == "software" || lower.starts_with("software\\microsoft") {
                return;
            }
            if let Ok(parent_key) = hkcu.open_subkey_with_flags(parent, KEY_ALL_ACCESS) {
                let no_children = parent_key.enum_keys().next().is_none();
                let no_values = parent_key.enum_values().next().is_none();
                drop(parent_key);
                if no_children && no_values {
                    let _ = hkcu.delete_subkey(parent);
                }
            }
        }
    }

    struct RunValueGuard {
        name: String,
    }

    impl Drop for RunValueGuard {
        fn drop(&mut self) {
            let hkcu = RegKey::predef(HKEY_CURRENT_USER);
            if let Ok(run) = hkcu.open_subkey_with_flags(
                r"Software\Microsoft\Windows\CurrentVersion\Run",
                KEY_ALL_ACCESS,
            ) {
                let _ = run.delete_value(&self.name);
            }
        }
    }

    /// Restores a process-wide environment variable when a test finishes.
    struct EnvVarGuard {
        key: &'static str,
        previous: Option<std::ffi::OsString>,
    }

    impl EnvVarGuard {
        fn set(key: &'static str, value: &std::ffi::OsStr) -> Self {
            let previous = std::env::var_os(key);
            // SAFETY: only used by the serialized, explicitly enabled
            // full-run fixture test; the original value is restored on drop.
            unsafe {
                std::env::set_var(key, value);
            }
            Self { key, previous }
        }
    }

    impl Drop for EnvVarGuard {
        fn drop(&mut self) {
            // SAFETY: restores the value captured before `set`.
            unsafe {
                match &self.previous {
                    Some(value) => std::env::set_var(self.key, value),
                    None => std::env::remove_var(self.key),
                }
            }
        }
    }

    /// Keeps unit tests from adding entries to the installed application's
    /// real "space freed" statistics or leaving .reg backups behind.
    struct AppDataSnapshot {
        space_file: PathBuf,
        space_backup: Option<Vec<u8>>,
        backup_dir: PathBuf,
        backups_before: std::collections::HashSet<String>,
    }

    impl AppDataSnapshot {
        fn capture() -> Self {
            let dir = crate::util::app_data_dir();
            let space_file = dir.join("space-freed.json");
            let space_backup = fs::read(&space_file).ok();
            let backup_dir = dir.join("RegistryBackups");
            let backups_before = fs::read_dir(&backup_dir)
                .map(|entries| {
                    entries
                        .flatten()
                        .map(|entry| entry.file_name().to_string_lossy().to_string())
                        .collect()
                })
                .unwrap_or_default();
            Self {
                space_file,
                space_backup,
                backup_dir,
                backups_before,
            }
        }
    }

    impl Drop for AppDataSnapshot {
        fn drop(&mut self) {
            match &self.space_backup {
                Some(bytes) => {
                    let _ = fs::write(&self.space_file, bytes);
                }
                None => {
                    let _ = fs::remove_file(&self.space_file);
                }
            }
            if let Ok(entries) = fs::read_dir(&self.backup_dir) {
                for entry in entries.flatten() {
                    let name = entry.file_name().to_string_lossy().to_string();
                    if !self.backups_before.contains(&name) {
                        let _ = fs::remove_file(entry.path());
                    }
                }
            }
        }
    }

    fn leftover_stub(kind: &str, path: impl Into<String>) -> LeftoverItem {
        LeftoverItem {
            id: format!("t-{}", unique_key("item")),
            kind: kind.into(),
            path: path.into(),
            label: "Test leftover".into(),
            size_bytes: 0,
            detail: String::new(),
            preserved: false,
            auto_clean: false,
        }
    }

    /// Disposable registry subtree for launcher fixture keys outside the
    /// Uninstall root. Removes the exact key and every ancestor the test had
    /// to create, leaving pre-existing real keys untouched.
    struct TestRegTree {
        subkey: String,
        full_path: String,
        missing_ancestors: Vec<String>,
    }

    impl TestRegTree {
        fn create(subkey: &str, values: &[(&str, &str)]) -> Self {
            let hkcu = RegKey::predef(HKEY_CURRENT_USER);
            let parts: Vec<&str> = subkey.split('\\').collect();
            let mut missing_ancestors = Vec::new();
            for end in (1..parts.len()).rev() {
                let ancestor = parts[..end].join("\\");
                if hkcu.open_subkey(&ancestor).is_err() {
                    missing_ancestors.push(ancestor);
                }
            }
            let (key, _) = hkcu.create_subkey(subkey).unwrap();
            for (name, value) in values {
                key.set_value(name, value).unwrap();
            }
            drop(key);
            Self {
                subkey: subkey.to_string(),
                full_path: format!(r"HKCU\{}", subkey),
                missing_ancestors,
            }
        }

        fn delete(&self) {
            let hkcu = RegKey::predef(HKEY_CURRENT_USER);
            let _ = hkcu.delete_subkey_all(&self.subkey);
        }
    }

    impl Drop for TestRegTree {
        fn drop(&mut self) {
            self.delete();
            let hkcu = RegKey::predef(HKEY_CURRENT_USER);
            for ancestor in &self.missing_ancestors {
                if let Ok(key) = hkcu.open_subkey_with_flags(ancestor, KEY_ALL_ACCESS) {
                    let empty = key.enum_keys().next().is_none()
                        && key.enum_values().next().is_none();
                    drop(key);
                    if empty {
                        let _ = hkcu.delete_subkey(ancestor);
                    }
                }
            }
        }
    }

    fn launcher_stub(
        source: &str,
        identifier: &str,
        location: impl Into<String>,
    ) -> Program {
        let mut program = program_stub(identifier);
        program.source = source.into();
        program.identifier = identifier.into();
        program.location = location.into();
        program.is_game = true;
        program.is_launcher_game = true;
        program
    }

    #[test]
    fn quoted_unquoted_and_environment_commands_resolve_without_cmd() {
        let tmp = TempDir::new("quoted");
        let dir = tmp.path().join("Polar Fixture Ünïcode & Co");
        let exe = dir.join("fixture uninstaller.exe");
        copy_notepad(&exe);
        let exe_text = exe.to_string_lossy().to_string();

        let mut program = program_stub("Polar Quoted Fixture");
        program.location = dir.to_string_lossy().to_string();

        let quoted = format!("\"{}\" /SILENT --flag=\"C:\\Path With Space\"", exe_text);
        let resolved = resolve_uninstall_command(&quoted, &program).expect("quoted command");
        assert_eq!(resolved.executable, exe_text);
        assert_eq!(
            resolved.arguments,
            vec!["/SILENT".to_string(), "--flag=C:\\Path With Space".to_string()]
        );

        // Registrations frequently forget quotes around an executable path
        // that contains spaces; the real executable prefix must be recovered.
        let unquoted = format!("{} /VERYSILENT", exe_text);
        let resolved = resolve_uninstall_command(&unquoted, &program).expect("unquoted command");
        assert_eq!(resolved.executable, exe_text);
        assert_eq!(resolved.arguments, vec!["/VERYSILENT".to_string()]);

        let env_command = r#""%SystemRoot%\System32\notepad.exe" /x"#;
        let resolved = resolve_uninstall_command(env_command, &program_stub("Env Fixture")).unwrap();
        assert!(resolved
            .executable
            .to_ascii_lowercase()
            .ends_with(r"\system32\notepad.exe"));
        assert_eq!(resolved.arguments, vec!["/x".to_string()]);

        // A relative uninstaller is accepted only when it exists inside the
        // verified installation folder.
        let relative = r#""fixture uninstaller.exe" /S"#;
        let resolved = resolve_uninstall_command(relative, &program).unwrap();
        assert_eq!(resolved.executable, exe_text);
        assert_eq!(resolved.arguments, vec!["/S".to_string()]);
        let mut without_location = program.clone();
        without_location.location.clear();
        assert!(resolve_uninstall_command(relative, &without_location).is_err());
    }

    #[test]
    fn shell_interpreters_batch_files_and_missing_executables_are_rejected() {
        let program = program_stub("Polar Shell Fixture");
        let error = resolve_uninstall_command(r"C:\Windows\System32\cmd.exe /c calc.exe", &program)
            .unwrap_err();
        assert!(error.to_lowercase().contains("shell commands"));
        let error = resolve_uninstall_command("powershell.exe -Command Remove-Item x", &program)
            .unwrap_err();
        assert!(error.to_lowercase().contains("shell commands"));

        let tmp = TempDir::new("batch");
        let batch = tmp.path().join("uninstall.bat");
        fs::write(&batch, "@echo off\r\n").unwrap();
        let error = resolve_uninstall_command(
            &format!("\"{}\"", batch.to_string_lossy()),
            &program,
        )
        .unwrap_err();
        assert!(error.contains("not an executable program"));

        let error = resolve_uninstall_command(
            r#""C:\Program Files\NoSuchVendor\unins000.exe" /S"#,
            &program,
        )
        .unwrap_err();
        assert!(error.contains("was not found"));
    }

    #[test]
    fn msi_install_actions_convert_to_exact_product_removal() {
        let guid = "{12345678-1234-1234-1234-1234567890AB}";
        let program = program_stub("MSI Fixture");

        let resolved = resolve_uninstall_command(&format!("MsiExec.exe /I{}", guid), &program)
            .expect("msi install command");
        assert!(resolved
            .executable
            .to_ascii_lowercase()
            .ends_with(r"\system32\msiexec.exe"));
        assert!(resolved
            .arguments
            .windows(2)
            .any(|pair| pair[0] == "/X" && pair[1].eq_ignore_ascii_case(guid)));
        assert!(resolved
            .arguments
            .iter()
            .any(|argument| argument.eq_ignore_ascii_case("/qn")));
        assert!(resolved
            .arguments
            .iter()
            .any(|argument| argument.eq_ignore_ascii_case("/norestart")));
        assert!(!resolved
            .arguments
            .iter()
            .any(|argument| argument.to_ascii_lowercase().starts_with("/i")));

        // Forced repair switches are stripped, and a quoted package path with
        // spaces stays one argument after /X.
        let msi_dir = TempDir::new("msi package");
        let msi_file = msi_dir.path().join("Polar Installer Fixture.msi");
        fs::write(&msi_file, b"msi fixture").unwrap();
        let resolved = resolve_uninstall_command(
            &format!("msiexec /I \"{}\" /fomus /qb", msi_file.to_string_lossy()),
            &program,
        )
        .expect("msi package path with spaces");
        assert!(resolved
            .arguments
            .windows(2)
            .any(|pair| pair[0] == "/X" && pair[1] == msi_file.to_string_lossy()));
        assert!(!resolved
            .arguments
            .iter()
            .any(|argument| argument.to_ascii_lowercase().starts_with("/f")));
        assert!(resolved
            .arguments
            .iter()
            .any(|argument| argument.eq_ignore_ascii_case("/qb")));

        let resolved = resolve_uninstall_command(&format!("msiexec /package {} /qb", guid), &program)
            .expect("msi package command");
        assert_eq!(resolved.arguments[0], "/X");
        assert_eq!(resolved.arguments[1], guid);
        assert!(resolved
            .arguments
            .iter()
            .any(|argument| argument.eq_ignore_ascii_case("/qb")));
        assert!(resolved
            .arguments
            .iter()
            .any(|argument| argument.eq_ignore_ascii_case("/norestart")));

        // An install action without a usable product target falls back to the
        // exact GUID of the ARP registration key, never to an /I repair.
        let mut broken = program_stub("Broken MSI Fixture");
        broken.registry_subkey = guid.to_string();
        broken.registry_key = format!(
            r"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{}",
            guid
        );
        broken.uninstall = "msiexec.exe /i not-a-guid".into();
        let (candidates, _) = resolved_uninstall_candidates(&broken);
        assert_eq!(candidates.len(), 1);
        assert!(candidates[0]
            .arguments
            .iter()
            .any(|argument| argument.eq_ignore_ascii_case("/X")));
        assert!(candidates[0]
            .arguments
            .iter()
            .any(|argument| normalized_guid(argument).as_deref() == Some(guid)));
        assert!(!candidates[0]
            .arguments
            .iter()
            .any(|argument| argument.to_ascii_lowercase().starts_with("/i")));

        // With no command at all, a GUID registration still supplies the
        // official MSI removal route.
        broken.uninstall.clear();
        let (candidates, errors) = resolved_uninstall_candidates(&broken);
        assert!(errors.is_empty());
        assert_eq!(candidates.len(), 1);
        assert!(candidates[0]
            .arguments
            .iter()
            .any(|argument| argument.eq_ignore_ascii_case("/qn")));
    }

    #[test]
    fn uninstall_string_is_preferred_and_quiet_is_only_a_fallback() {
        let tmp = TempDir::new("order");
        let first = tmp.path().join("First Uninstaller.exe");
        let second = tmp.path().join("Second Uninstaller.exe");
        copy_notepad(&first);
        copy_notepad(&second);
        let mut program = program_stub("Polar Order Fixture");
        program.location = tmp.path().to_string_lossy().to_string();
        program.uninstall = format!("\"{}\" /normal", first.to_string_lossy());
        program.quiet_uninstall = format!("\"{}\" /quiet", second.to_string_lossy());

        let (candidates, errors) = resolved_uninstall_candidates(&program);
        assert!(errors.is_empty());
        assert_eq!(candidates.len(), 2);
        assert_eq!(candidates[0].executable, first.to_string_lossy());
        assert_eq!(candidates[0].arguments, vec!["/normal".to_string()]);
        assert_eq!(candidates[1].executable, second.to_string_lossy());
        assert_eq!(candidates[1].arguments, vec!["/quiet".to_string()]);

        // Identical commands are not executed twice.
        program.quiet_uninstall = program.uninstall.clone();
        let (candidates, _) = resolved_uninstall_candidates(&program);
        assert_eq!(candidates.len(), 1);

        // A broken primary command falls back to the quiet command.
        let mut fallback = program_stub("Polar Fallback Fixture");
        fallback.uninstall = r#""C:\Missing\uninstaller.exe" /S"#.into();
        fallback.quiet_uninstall = format!("\"{}\" /S", second.to_string_lossy());
        let (candidates, errors) = resolved_uninstall_candidates(&fallback);
        assert_eq!(candidates.len(), 1);
        assert_eq!(candidates[0].executable, second.to_string_lossy());
        assert!(!errors.is_empty());
    }

    #[test]
    fn vanished_registration_verifies_even_when_files_remain_as_leftovers() {
        let tmp = TempDir::new("verify");
        let install = tmp.path().join("Polar Verify Installed App");
        fs::create_dir_all(&install).unwrap();
        fs::write(install.join("leftover data.bin"), vec![7u8; 256]).unwrap();

        let registration = TestRegKey::create(
            "Verify",
            &[
                ("DisplayName", "Polar Verify Fixture"),
                ("InstallLocation", &install.to_string_lossy()),
            ],
        );
        let mut program = program_stub("Polar Verify Fixture");
        program.registry_key = registration.full_path.clone();
        program.registry_subkey = registration.key_name.clone();
        program.location = install.to_string_lossy().to_string();

        let (verified, reason) = verify_removed(&program);
        assert!(!verified);
        assert_eq!(reason, "The Windows uninstall registration still exists.");

        drop(registration);
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "registration is gone: {}", reason);
        assert_eq!(reason, "The uninstall registration was removed.");

        let message = unverified_exit_message(1, "The Windows uninstall registration still exists.");
        assert!(message.contains("still exists. Finish"));
        assert!(!message.contains(".."));

        let scan = scan_leftovers_inner(&program);
        let folder = scan
            .items
            .iter()
            .find(|item| item.kind == "folder" && item.path.eq_ignore_ascii_case(&program.location))
            .expect("remaining install folder must be listed as a leftover");
        assert_eq!(folder.size_bytes, 256);
        assert!(scan.total_bytes >= 256);
    }

    #[test]
    fn wow6432node_paths_are_physical_and_unambiguous() {
        assert_eq!(
            wow6432_path(r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall").as_deref(),
            Some(r"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall")
        );
        assert_eq!(
            wow6432_path(r"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            None
        );
        assert_eq!(wow6432_path("System\\Foo"), None);
        assert_eq!(
            hive_name_for(r"HKLM\SOFTWARE\Foo"),
            Some("HKLM")
        );
        assert_eq!(
            hive_name_for(r"HKCU\Software\Foo"),
            Some("HKCU")
        );
        assert_eq!(hive_name_for(r"HKEY_LOCAL_MACHINE\SOFTWARE\Foo"), Some("HKLM"));
        assert_eq!(hive_name_for(r"HKEY_CURRENT_USER\Software\Foo"), Some("HKCU"));
        assert_eq!(hive_name_for(r"HKCR\Foo"), None);
        assert_eq!(
            normalized_guid("{12345678-1234-1234-1234-1234567890ab}").as_deref(),
            Some("{12345678-1234-1234-1234-1234567890ab}")
        );
        assert_eq!(
            normalized_guid("12345678-1234-1234-1234-1234567890AB").as_deref(),
            Some("{12345678-1234-1234-1234-1234567890AB}")
        );
        assert_eq!(normalized_guid("not-a-guid"), None);

        assert_eq!(reg_twin_path(r"HKCU\Software\Foo"), None);
        assert_eq!(
            reg_twin_path(r"HKLM\SOFTWARE\Vendor\App").as_deref(),
            Some(r"HKLM\SOFTWARE\WOW6432Node\Vendor\App")
        );
        assert_eq!(
            reg_twin_path(r"HKLM\SOFTWARE\WOW6432Node\Vendor\App").as_deref(),
            Some(r"HKLM\SOFTWARE\Vendor\App")
        );
        assert_eq!(reg_twin_path(r"HKLM\SYSTEM\Foo"), None);

        // Shared Windows registry anchors and their ancestors are never
        // deletable, while application-owned keys below them are.
        assert!(!registry_key_safe_to_delete(r"HKLM\SOFTWARE"));
        assert!(!registry_key_safe_to_delete(r"HKLM\SOFTWARE\Microsoft"));
        assert!(!registry_key_safe_to_delete(
            r"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"
        ));
        assert!(!registry_key_safe_to_delete(
            r"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"
        ));
        assert!(!registry_key_safe_to_delete(
            r"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run"
        ));
        assert!(!registry_key_safe_to_delete(r"HKLM\SYSTEM\CurrentControlSet\Services\Polar"));
        assert!(!registry_key_safe_to_delete(r"HKLM\SOFTWARE\Vendor\..\Microsoft"));
        assert!(registry_key_safe_to_delete(r"HKCU\Software\Vendor\App"));
        assert!(registry_key_safe_to_delete(r"HKLM\SOFTWARE\WOW6432Node\Vendor\App"));
        assert!(registry_key_safe_to_delete(
            r"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{GUID}"
        ));
        assert!(registry_key_safe_to_delete(
            r"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\PolarApp"
        ));

        assert!(registry_value_safe_to_delete(
            r"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
            "PolarStartup"
        ));
        assert!(registry_value_safe_to_delete(
            r"HKLM\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce",
            "PolarStartup"
        ));
        assert!(!registry_value_safe_to_delete(
            r"HKCU\Software\Vendor\App",
            "PolarStartup"
        ));
        assert!(!registry_value_safe_to_delete(
            r"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
            ""
        ));
    }

    #[test]
    fn shortcut_matching_respects_word_boundaries() {
        assert!(shortcut_stem_matches_token("Polar App", "polarapp"));
        assert!(shortcut_stem_matches_token("Polar App - Shortcut", "polarapp"));
        assert!(shortcut_stem_matches_token("Uninstall Polar App", "polarapp"));
        assert!(shortcut_stem_matches_token("PolarApp", "polarapp"));
        assert!(!shortcut_stem_matches_token("WordPad", "word"));
        assert!(!shortcut_stem_matches_token("Word", "wordpad"));
        assert!(!shortcut_stem_matches_token("My Word Processor", "word"));
        assert!(!shortcut_stem_matches_token("ab", "ab"));
    }

    #[test]
    fn steam_record_removal_verifies_and_remaining_game_files_become_leftovers() {
        let tmp = TempDir::new("steam");
        let steamapps = tmp.path().join("steamapps");
        let game_dir = steamapps.join("common").join("Polar Steam Fixture Game");
        fs::create_dir_all(&game_dir).unwrap();
        fs::write(game_dir.join("payload.bin"), b"payload").unwrap();
        let seq = TEST_SEQ.fetch_add(1, Ordering::Relaxed);
        let app_id = format!("9900{:05}{:03}", std::process::id() % 100000, seq % 1000);
        let manifest = steamapps.join(format!("appmanifest_{}.acf", app_id));
        fs::write(&manifest, "\"AppState\" { }").unwrap();

        let mut program = program_stub("Polar Steam Fixture Game");
        program.source = "Steam".into();
        program.identifier = format!("steam:{}", app_id);
        program.app_id = app_id.clone();
        program.location = game_dir.to_string_lossy().to_string();
        program.is_game = true;

        let (verified, reason) = verify_removed(&program);
        assert!(!verified);
        assert!(reason.contains("still listed in Steam"));

        fs::remove_file(&manifest).unwrap();
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "launcher record is gone: {}", reason);
        assert!(reason.contains("Remaining game files"));

        let scan = scan_leftovers_inner(&program);
        assert!(scan
            .items
            .iter()
            .any(|item| item.kind == "folder" && item.path.eq_ignore_ascii_case(&program.location)));

        fs::remove_dir_all(&game_dir).unwrap();
        let (verified, reason) = verify_removed(&program);
        assert!(verified);
        assert!(reason.contains("game files were removed"));
    }

    #[test]
    fn epic_uninstall_uri_uses_full_manifest_identity() {
        assert_eq!(
            crate::inventory::epic_uninstall_uri(
                "Sugar",
                "Display Name",
                "0123456789ABCDEF0123456789ABCDEF",
                "11112222333344445555666677778888"
            ),
            "com.epicgames.launcher://apps/0123456789ABCDEF0123456789ABCDEF:11112222333344445555666677778888:Sugar?action=uninstall"
        );
        assert_eq!(
            crate::inventory::epic_uninstall_uri("My App/1", "Display", "", ""),
            "com.epicgames.launcher://apps/My%20App%2F1?action=uninstall"
        );
        assert_eq!(
            crate::inventory::epic_uninstall_uri("", "Display Game", "ns", ""),
            "com.epicgames.launcher://apps/Display%20Game?action=uninstall"
        );
        let mut program = program_stub("Epic Fixture");
        program.source = "Epic Games".into();
        program.identifier = "epic:11112222333344445555666677778888".into();
        program.app_id = "Sugar".into();
        assert_eq!(epic_app_name(&program), "Sugar");
    }

    #[test]
    fn epic_manifests_match_by_app_name_or_install_location() {
        let tmp = TempDir::new("epic");
        let manifests = tmp.path().join("Manifests");
        fs::create_dir_all(&manifests).unwrap();
        let location = tmp.path().join("Epic Fixture Game");
        fs::create_dir_all(&location).unwrap();
        let manifest = manifests.join("fixture.item");
        fs::write(
            &manifest,
            format!(
                r#"{{"AppName":"PolarEpicFixture","DisplayName":"Polar Epic Fixture","InstallLocation":{:?}}}"#,
                location.to_string_lossy().to_string()
            ),
        )
        .unwrap();

        assert!(epic_manifest_present_in(&manifests, "PolarEpicFixture", ""));
        assert!(epic_manifest_present_in(
            &manifests,
            "",
            &location.to_string_lossy()
        ));
        assert!(!epic_manifest_present_in(
            &manifests,
            "SomeOtherApp",
            r"C:\No\Such\EpicFolder"
        ));

        fs::remove_file(&manifest).unwrap();
        assert!(!epic_manifest_present_in(&manifests, "PolarEpicFixture", ""));
        // A missing folder cannot hold an installation record.
        assert!(!epic_manifest_present_in(
            &tmp.path().join("NoManifests"),
            "PolarEpicFixture",
            ""
        ));
    }

    #[test]
    fn publisher_variants_cover_legal_suffixes_and_commas() {
        let revo = publisher_variants("VS Revo Group, Ltd.");
        assert!(revo.iter().any(|value| value.eq_ignore_ascii_case("VS Revo Group")));
        assert!(revo.iter().any(|value| value.eq_ignore_ascii_case("VS Revo Group, Ltd")));
        assert!(!revo.iter().any(|value| value.eq_ignore_ascii_case("Ltd")));
        assert!(!revo.iter().any(|value| value.eq_ignore_ascii_case("Ltd.")));

        let acme = publisher_variants("Acme Software, Inc.");
        assert!(acme.iter().any(|value| value.eq_ignore_ascii_case("Acme Software")));
        assert!(!acme.iter().any(|value| value.eq_ignore_ascii_case("Inc")));

        let microsoft = publisher_variants("Microsoft Corporation");
        assert!(!microsoft.iter().any(|value| value.eq_ignore_ascii_case("Microsoft")));
        assert!(!microsoft.iter().any(|value| value.eq_ignore_ascii_case("Corporation")));

        assert_eq!(
            normalized_publisher("VS Revo Group, Ltd."),
            normalized_publisher("VS Revo Group")
        );
        assert_ne!(
            normalized_publisher("VS Revo Group, Ltd."),
            normalized_publisher("Other Vendor")
        );
    }

    #[test]
    fn broad_user_and_system_folders_are_never_eligible_leftovers() {
        if let Ok(local) = std::env::var("LOCALAPPDATA") {
            assert!(!path_is_safe_leftover(Path::new(&local)));
            let programs = Path::new(&local).join("Programs");
            assert!(!path_is_safe_leftover(&programs));
        }
        if let Ok(profile) = std::env::var("USERPROFILE") {
            assert!(!path_is_safe_leftover(Path::new(&profile)));
            for sub in ["Desktop", "Documents", "Downloads", "AppData"] {
                assert!(!path_is_safe_leftover(&Path::new(&profile).join(sub)));
            }
        }
        if let Ok(appdata) = std::env::var("APPDATA") {
            assert!(!path_is_safe_leftover(Path::new(&appdata)));
            // Ancestors of protected data roots are rejected as well.
            if let Some(parent) = Path::new(&appdata).parent() {
                assert!(!path_is_safe_leftover(parent));
            }
        }
        let tmp = TempDir::new("safe");
        assert!(path_is_safe_leftover(tmp.path()));
        let app_folder = tmp.path().join("Polar App Fixture");
        fs::create_dir_all(&app_folder).unwrap();
        assert!(path_is_safe_leftover(&app_folder));
        let escaped = app_folder.join("..").join("Windows");
        assert!(!path_is_safe_leftover(&escaped));
        if let Ok(local) = std::env::var("LOCALAPPDATA") {
            assert!(!path_is_safe_leftover(Path::new(&format!(r"\\?\{}", local))));
        }
    }

    #[test]
    fn scan_finds_duplicate_registrations_settings_app_paths_startup_and_install_folder() {
        let tmp = TempDir::new("scanner");
        let install = tmp.path().join("Polar Scanner Installed App");
        fs::create_dir_all(&install).unwrap();
        let app_exe = install.join("polarscanner.exe");
        fs::write(&app_exe, b"payload").unwrap();
        let location_text = install.to_string_lossy().to_string();

        let exact = TestRegKey::create(
            "Exact",
            &[
                ("DisplayName", "Polar Scanner Fixture"),
                ("Publisher", "PolarScannerVendor, Ltd."),
                ("InstallLocation", &location_text),
            ],
        );
        let duplicate = TestRegKey::create(
            "Duplicate",
            &[
                ("DisplayName", "Polar Scanner Fixture"),
                ("Publisher", "PolarScannerVendor, Ltd."),
                ("InstallLocation", &location_text),
            ],
        );
        let settings = TestHkcuKey::create(
            r"Software\PolarScannerVendor\Polar Scanner Fixture",
            &[("Setting", "1")],
        );
        let app_paths_key = format!(
            r"Software\Microsoft\Windows\CurrentVersion\App Paths\{}",
            "PolarScannerFixture.exe"
        );
        let app_paths = TestHkcuKey::create(&app_paths_key, &[("", &app_exe.to_string_lossy())]);
        let run_value_name = unique_key("RunValue");
        {
            let hkcu = RegKey::predef(HKEY_CURRENT_USER);
            let (run, _) = hkcu
                .create_subkey(r"Software\Microsoft\Windows\CurrentVersion\Run")
                .unwrap();
            run.set_value(
                &run_value_name,
                &format!("\"{}\" --startup", app_exe.to_string_lossy()),
            )
            .unwrap();
        }
        let run_guard = RunValueGuard {
            name: run_value_name.clone(),
        };

        let mut program = program_stub("Polar Scanner Fixture");
        program.publisher = "PolarScannerVendor, Ltd.".into();
        program.location = location_text;
        program.registry_key = exact.full_path.clone();
        program.registry_subkey = exact.key_name.clone();

        let scan = scan_leftovers_inner(&program);
        let has_reg = |path: &str| {
            scan.items.iter().any(|item| {
                item.kind == "registry" && item.path.eq_ignore_ascii_case(path)
            })
        };
        assert!(has_reg(&exact.full_path), "exact registration should be listed");
        assert!(
            has_reg(&duplicate.full_path),
            "duplicate registration should be listed: {:#?}",
            scan.items.iter().map(|i| &i.path).collect::<Vec<_>>()
        );
        assert!(
            has_reg(&settings.full_path),
            "publisher\\application settings key should be listed"
        );
        assert!(
            has_reg(&app_paths.full_path),
            "App Paths entry should be listed"
        );
        let run_item = scan
            .items
            .iter()
            .find(|item| {
                item.kind == "registry_value"
                    && item.path.eq_ignore_ascii_case(&format!(
                        r"HKCU\Software\Microsoft\Windows\CurrentVersion\Run|{}",
                        run_value_name
                    ))
            })
            .expect("startup value should be listed");
        assert_eq!(run_item.label, "Leftover startup entry");
        assert!(
            scan.items.iter().any(|item| item.kind == "folder"
                && item.path.eq_ignore_ascii_case(&program.location)),
            "installation folder should be listed"
        );

        // Registry values are removed individually, leaving the shared Run key.
        let run_key_path = r"HKCU\Software\Microsoft\Windows\CurrentVersion\Run";
        delete_reg_value(run_key_path, &run_value_name).expect("test startup value removed");
        let hkcu = RegKey::predef(HKEY_CURRENT_USER);
        let run = hkcu
            .open_subkey_with_flags(
                r"Software\Microsoft\Windows\CurrentVersion\Run",
                KEY_READ,
            )
            .unwrap();
        assert!(run.get_value::<String, _>(&run_value_name).is_err());
        drop(run_guard);
        drop(app_paths);
        drop(settings);
        drop(duplicate);
        drop(exact);
    }

    #[test]
    fn remove_leftovers_cleans_owned_items_and_refuses_protected_targets() {
        let snapshot = AppDataSnapshot::capture();
        let tmp = TempDir::new("cleanup");
        let folder = tmp.path().join("Polar Cleanup Fixture");
        fs::create_dir_all(&folder).unwrap();
        let exe = folder.join("polarcleanup.exe");
        fs::write(&exe, b"exe").unwrap();
        fs::write(folder.join("data.bin"), vec![9u8; 512]).unwrap();

        let settings = TestHkcuKey::create(
            r"Software\PolarCleanupVendor\Polar Cleanup Fixture",
            &[("Setting", "1")],
        );
        let run_value_name = unique_key("CleanupRun");
        {
            let hkcu = RegKey::predef(HKEY_CURRENT_USER);
            let (run, _) = hkcu
                .create_subkey(r"Software\Microsoft\Windows\CurrentVersion\Run")
                .unwrap();
            run.set_value(
                &run_value_name,
                &format!("\"{}\" /min", exe.to_string_lossy()),
            )
            .unwrap();
        }
        let run_guard = RunValueGuard {
            name: run_value_name.clone(),
        };

        let mut program = program_stub("Polar Cleanup Fixture");
        program.publisher = "PolarCleanupVendor".into();
        program.location = folder.to_string_lossy().to_string();

        let scan = scan_leftovers_inner(&program);
        assert!(scan.items.iter().any(|item| item.kind == "folder"));
        assert!(scan
            .items
            .iter()
            .any(|item| item.kind == "registry_value"));
        assert!(scan.items.iter().any(|item| item.kind == "registry"));

        let outcome = remove_leftovers_inner(&scan.items, "test-owner", false, "polar-test-cleanup");
        assert!(
            !folder.exists(),
            "installation folder should be removed after cleanup"
        );
        for result in &outcome.items {
            assert!(
                result.success,
                "cleanup failed for {}: {:?}",
                result.path, result.error
            );
        }
        assert!(outcome.freed_bytes >= 512);
        assert!(!reg_key_exists(&settings.full_path));
        let hkcu = RegKey::predef(HKEY_CURRENT_USER);
        let run = hkcu
            .open_subkey_with_flags(
                r"Software\Microsoft\Windows\CurrentVersion\Run",
                KEY_READ,
            )
            .unwrap();
        assert!(run.get_value::<String, _>(&run_value_name).is_err());
        drop(run);
        assert!(
            reg_key_exists(r"HKCU\Software\Microsoft\Windows\CurrentVersion\Run"),
            "shared Run key must remain"
        );

        // Protected or malformed targets are always refused.
        let protected_target = tmp.path().join("Polar Protected Target");
        fs::create_dir_all(&protected_target).unwrap();
        fs::write(protected_target.join("keep.txt"), b"keep").unwrap();
        let inner = tmp.path().join("inner");
        fs::create_dir_all(&inner).unwrap();
        let escaped = inner.join("..").join("Polar Protected Target");
        let refused_items = vec![
            leftover_stub(
                "registry",
                r"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
            ),
            leftover_stub(
                "registry_value",
                r"HKCU\Software\Vendor\App|SomeValue",
            ),
            leftover_stub("file", escaped.to_string_lossy()),
            leftover_stub("mystery", protected_target.to_string_lossy()),
        ];
        let refused = remove_leftovers_inner(
            &refused_items,
            "test-owner",
            false,
            "polar-test-refused",
        );
        assert_eq!(refused.items.len(), refused_items.len());
        for result in &refused.items {
            assert!(!result.success, "must refuse {}", result.path);
            assert!(result.error.as_deref().unwrap_or("").contains("protected")
                || result.error.as_deref().unwrap_or("").contains("Unsupported"));
        }
        assert!(protected_target.join("keep.txt").exists());
        assert!(reg_key_exists(r"HKCU\Software\Microsoft\Windows\CurrentVersion\Run"));
        drop(snapshot);
        drop(run_guard);
        drop(settings);
    }

    #[test]
    fn sweep_removes_program_files_and_preserves_personal_data() {
        let tmp = TempDir::new("sweep");
        let install = tmp.path().join("Polar Sweep App");
        fs::create_dir_all(install.join("bin")).unwrap();
        fs::create_dir_all(install.join("saves")).unwrap();
        fs::create_dir_all(install.join("config")).unwrap();
        fs::write(install.join("app.exe"), b"exe").unwrap();
        fs::write(install.join("lib.dll"), b"lib").unwrap();
        fs::write(install.join("bin").join("tool.dll"), b"tool").unwrap();
        fs::write(install.join("unins000.exe"), b"unins").unwrap();
        let readonly = install.join("readonly.dat");
        fs::write(&readonly, b"ro").unwrap();
        let mut perms = fs::metadata(&readonly).unwrap().permissions();
        perms.set_readonly(true);
        fs::set_permissions(&readonly, perms).unwrap();
        fs::write(install.join("saves").join("slot1.sav"), b"keep").unwrap();
        fs::write(install.join("settings.ini"), b"keep").unwrap();
        fs::write(install.join("config").join("extra.json"), b"keep").unwrap();

        let mut program = program_stub("Polar Sweep App");
        program.location = install.to_string_lossy().to_string();
        let report = sweep_installation(&program).expect("safe direct sweep");

        assert!(!install.join("app.exe").exists());
        assert!(!install.join("lib.dll").exists());
        assert!(!install.join("bin").exists(), "emptied folder should be removed");
        assert!(!install.join("unins000.exe").exists());
        assert!(!readonly.exists(), "read-only files must be removed");
        assert_eq!(report.failed.len(), 0, "{:?}", report.failed);
        assert_eq!(report.preserved.len(), 3, "{:?}", report.preserved);
        assert!(install.join("saves").join("slot1.sav").is_file());
        assert!(install.join("settings.ini").is_file());
        assert!(install.join("config").join("extra.json").is_file());
        assert!(!location_has_installed_payload(&program.location));
        let (verified, _) = verify_removed(&program);
        assert!(verified, "only preserved personal data remains");
    }

    #[test]
    fn direct_removal_gate_blocks_sensitive_shared_and_launcher_targets() {
        let tmp = TempDir::new("gate");
        let install = tmp.path().join("Polar Gate App");
        fs::create_dir_all(&install).unwrap();
        let location = install.to_string_lossy().to_string();

        let mut valid = program_stub("Polar Gate App");
        valid.location = location.clone();
        assert!(direct_removal_root(&valid).is_ok());

        let mut sensitive = valid.clone();
        sensitive.name = "Polar Antivirus".into();
        assert!(direct_removal_root(&sensitive).is_err());

        let mut game = valid.clone();
        game.identifier = "steam:480".into();
        assert!(direct_removal_root(&game).is_err());

        let mut shared = valid.clone();
        if let Ok(local) = std::env::var("LOCALAPPDATA") {
            shared.location = PathBuf::from(local)
                .join("Programs")
                .to_string_lossy()
                .to_string();
            assert!(direct_removal_root(&shared).is_err());
        }

        let mut protected = valid.clone();
        protected.location = std::env::var("ProgramFiles").unwrap_or_else(|_| r"C:\Program Files".into());
        assert!(direct_removal_root(&protected).is_err());

        let mut empty = valid.clone();
        empty.location = String::new();
        assert!(direct_removal_root(&empty).is_err());
    }

    #[test]
    fn deep_run_without_uninstaller_direct_removes_sweeps_and_auto_cleans() {
        let tmp = TempDir::new("deep-direct");
        let fake_local = tmp.path().join("LocalAppData");
        fs::create_dir_all(&fake_local).unwrap();
        let env_guard = EnvVarGuard::set("LOCALAPPDATA", fake_local.as_os_str());

        let install = tmp.path().join("Polar Deep Fixture App");
        fs::create_dir_all(install.join("saves")).unwrap();
        fs::write(install.join("app.exe"), b"exe").unwrap();
        fs::write(install.join("leftover.log"), b"log").unwrap();
        fs::write(install.join("saves").join("slot1.sav"), b"save").unwrap();
        let location_text = install.to_string_lossy().to_string();

        let registration = TestRegKey::create(
            "DeepDirect",
            &[
                ("DisplayName", "Polar Deep Fixture App"),
                ("Publisher", "PolarDeepVendor"),
                ("InstallLocation", &location_text),
            ],
        );
        let settings = TestHkcuKey::create(
            r"Software\PolarDeepVendor\Polar Deep Fixture App",
            &[("Setting", "1")],
        );
        let mut program = program_stub("Polar Deep Fixture App");
        program.publisher = "PolarDeepVendor".into();
        program.location = location_text.clone();
        program.registry_key = registration.full_path.clone();
        program.registry_subkey = registration.key_name.clone();

        let state = AppState::default();
        let mut stages: Vec<String> = Vec::new();
        let outcome = run_uninstall_with_progress(
            &state,
            &program,
            &UninstallOptions::default(),
            &mut |stage, _| stages.push(stage.to_string()),
        );

        assert_eq!(outcome.status, "verified", "message: {}", outcome.message);
        assert!(outcome.verified);
        assert!(outcome.direct_removal);
        assert!(outcome.history_recorded);
        assert!(!install.join("app.exe").exists());
        assert!(!install.join("leftover.log").exists());
        assert!(install.join("saves").join("slot1.sav").is_file());
        assert!(!reg_key_exists(&registration.full_path));
        assert!(!reg_key_exists(&settings.full_path));
        let cleanup = outcome.cleanup.as_ref().expect("automatic cleanup ran");
        assert!(!cleanup.items.is_empty());
        assert!(cleanup.items.iter().all(|item| item.success));
        assert_eq!(outcome.preserved_count, 1);
        assert!(outcome.leftovers.items.iter().all(|item| item.preserved));
        assert!(
            outcome
                .leftovers
                .items
                .iter()
                .any(|item| item.path.ends_with("slot1.sav")),
            "preserved save should be listed: {:?}",
            outcome.leftovers.items
        );
        assert!(
            !outcome
                .leftovers
                .items
                .iter()
                .any(|item| item.kind == "folder" && item.path.eq_ignore_ascii_case(&location_text)),
            "swept install folder must not be listed as one ambiguous folder"
        );
        assert!(stages.iter().any(|stage| stage == "removing_files"));
        assert!(stages.iter().any(|stage| stage == "cleaning_leftovers"));
        assert_eq!(stages.last().map(String::as_str), Some("done"));

        drop(settings);
        drop(registration);
        drop(env_guard);
    }

    #[test]
    fn scan_and_auto_clean_cleans_registry_and_appdata_but_keeps_preserved_files() {
        let tmp = TempDir::new("deep-scan");
        let fake_local = tmp.path().join("LocalAppData");
        fs::create_dir_all(&fake_local).unwrap();
        let env_guard = EnvVarGuard::set("LOCALAPPDATA", fake_local.as_os_str());

        let install = tmp.path().join("Polar Deep Scan App");
        fs::create_dir_all(install.join("saves")).unwrap();
        fs::write(install.join("saves").join("keep.sav"), b"save").unwrap();
        let kept_save = install.join("saves").join("keep.sav");
        let data_folder = fake_local.join("Polar Deep Scan App");
        fs::create_dir_all(&data_folder).unwrap();
        fs::write(data_folder.join("cache.bin"), b"cache").unwrap();

        let registration = TestRegKey::create(
            "DeepScan",
            &[
                ("DisplayName", "Polar Deep Scan App"),
                ("Publisher", "PolarScanVendor"),
            ],
        );
        let mut program = program_stub("Polar Deep Scan App");
        program.publisher = "PolarScanVendor".into();
        program.location = install.to_string_lossy().to_string();
        program.registry_key = registration.full_path.clone();
        program.registry_subkey = registration.key_name.clone();

        let report = SweepReport {
            root: install.clone(),
            preserved: vec![kept_save.clone()],
            ..Default::default()
        };
        let preview = scan_leftovers_with_sweep(&program, Some(&report));
        let data_item = preview
            .items
            .iter()
            .find(|item| item.path.eq_ignore_ascii_case(&data_folder.to_string_lossy()))
            .expect("AppData folder should be listed");
        assert!(
            data_item.auto_clean,
            "AppData folder should be eligible for automatic deep cleanup: {:?}",
            data_item
        );
        assert!(!data_item.preserved);

        let state = AppState::default();
        let operation_id = state.next_operation_id();
        let (scan, cleanup) = scan_and_auto_clean(
            &program,
            &operation_id,
            Some(&report),
            &UninstallOptions::default(),
            &mut |_, _| {},
        );
        let cleanup = cleanup.expect("registry and AppData leftovers auto-cleaned");
        assert!(!reg_key_exists(&registration.full_path));
        assert!(
            cleanup.items.iter().all(|item| item.success),
            "cleanup failures: {:?}",
            cleanup.items
        );
        assert!(
            cleanup.items.iter().any(|item| item.success
                && item.path.eq_ignore_ascii_case(&data_folder.to_string_lossy())),
            "AppData folder should be cleaned automatically: {:?}",
            cleanup.items
        );
        assert!(cleanup.quarantined >= 1, "AppData folder should be quarantined");
        assert!(
            !data_folder.exists(),
            "AppData folder must no longer remain in LocalAppData"
        );
        assert!(kept_save.is_file(), "personal data is never auto-deleted");
        assert!(
            scan.items.iter().any(|item| item.preserved && item.path.ends_with("keep.sav")),
            "preserved file listed: {:?}",
            scan.items
        );
        assert!(
            !scan
                .items
                .iter()
                .any(|item| item.path.eq_ignore_ascii_case(&data_folder.to_string_lossy())),
            "cleaned AppData folder should not remain listed: {:?}",
            scan.items
        );
        assert!(!scan.items.iter().any(|item| item.kind == "registry" && item.path.eq_ignore_ascii_case(&registration.full_path)));

        drop(registration);
        drop(env_guard);
    }

    #[test]
    fn auto_clean_removes_local_roaming_and_per_user_program_leftovers() {
        let tmp = TempDir::new("deep-appdata");
        let fake_local = tmp.path().join("LocalAppData");
        let fake_roaming = tmp.path().join("RoamingAppData");
        let fake_program_data = tmp.path().join("ProgramData");
        fs::create_dir_all(&fake_local).unwrap();
        fs::create_dir_all(&fake_roaming).unwrap();
        fs::create_dir_all(&fake_program_data).unwrap();
        let _local_guard = EnvVarGuard::set("LOCALAPPDATA", fake_local.as_os_str());
        let _roaming_guard = EnvVarGuard::set("APPDATA", fake_roaming.as_os_str());
        let _program_data_guard = EnvVarGuard::set("ProgramData", fake_program_data.as_os_str());

        let app_name = "Polar Deep Clean App";
        let vendor = "PolarDeepVendor";
        let owned = [
            fake_local.join(app_name),
            fake_local.join(vendor).join(app_name),
            fake_roaming.join(app_name),
            fake_program_data.join(app_name),
            fake_local.join("Programs").join(app_name),
            fake_local.join("Programs").join(vendor).join(app_name),
        ];
        for (index, dir) in owned.iter().enumerate() {
            fs::create_dir_all(dir).unwrap();
            fs::write(dir.join("payload.bin"), vec![index as u8; 64]).unwrap();
        }
        let unrelated = fake_local.join("Polar Deep Clean App Extra");
        fs::create_dir_all(&unrelated).unwrap();
        fs::write(unrelated.join("keep.txt"), b"keep").unwrap();

        let mut program = program_stub(app_name);
        program.publisher = vendor.into();
        let scan = scan_leftovers_inner(&program);
        for dir in &owned {
            let item = scan
                .items
                .iter()
                .find(|item| item.path.eq_ignore_ascii_case(&dir.to_string_lossy()))
                .unwrap_or_else(|| panic!("missing AppData leftover {}", dir.display()));
            assert!(item.auto_clean, "AppData leftover not eligible: {:?}", item);
        }

        let state = AppState::default();
        let operation_id = state.next_operation_id();
        let options = UninstallOptions {
            quarantine: false,
            ..Default::default()
        };
        let (remaining, cleanup) = scan_and_auto_clean(
            &program,
            &operation_id,
            None,
            &options,
            &mut |_, _| {},
        );
        let cleanup = cleanup.expect("AppData leftovers should be auto-cleaned");
        assert!(
            cleanup.items.iter().all(|item| item.success),
            "cleanup failures: {:?}",
            cleanup.items
        );
        for dir in &owned {
            assert!(!dir.exists(), "leftover should be removed: {}", dir.display());
        }
        assert!(
            !remaining
                .items
                .iter()
                .any(|item| owned.iter().any(|dir| item.path.eq_ignore_ascii_case(&dir.to_string_lossy()))),
            "removed AppData leftovers should not remain listed: {:?}",
            remaining.items
        );
        assert!(unrelated.join("keep.txt").is_file(), "unrelated folders must remain");
    }

    /// Manual end-to-end run of the full backend flow (`run_uninstall_inner`)
    /// against the compiled fixture. It redirects `LOCALAPPDATA` to a temp
    /// directory so the real app history/statistics are never touched. Enable
    /// with POLAR_FIXTURE_UNINSTALLER and POLAR_FIXTURE_FULL=1.
    #[test]
    fn fixture_full_run_uninstall_inner_uses_direct_execution_and_records_removal() {
        let Some(fixture) = std::env::var_os("POLAR_FIXTURE_UNINSTALLER").map(PathBuf::from) else {
            return;
        };
        if std::env::var_os("POLAR_FIXTURE_FULL").is_none() {
            return;
        }
        assert!(fixture.is_file(), "fixture missing: {}", fixture.display());
        let fixture_text = fixture.to_string_lossy().to_string();

        let tmp = TempDir::new("full");
        let fake_local = tmp.path().join("LocalAppData");
        fs::create_dir_all(&fake_local).unwrap();
        let env_guard = EnvVarGuard::set("LOCALAPPDATA", fake_local.as_os_str());

        let install = tmp.path().join("Polar Full Fixture App");
        fs::create_dir_all(&install).unwrap();
        let app_exe = install.join("polarfullfixture.exe");
        fs::write(&app_exe, b"fixture").unwrap();
        fs::write(install.join("remaining.bin"), vec![3u8; 700]).unwrap();
        let location_text = install.to_string_lossy().to_string();

        let registration = TestRegKey::create(
            "FullFixture",
            &[
                ("DisplayName", "Polar Full Fixture App"),
                ("Publisher", "PolarFullVendor"),
                ("InstallLocation", &location_text),
            ],
        );
        let settings = TestHkcuKey::create(
            r"Software\PolarFullVendor\Polar Full Fixture App",
            &[("Setting", "1")],
        );
        let run_value_name = unique_key("FullRun");
        {
            let hkcu = RegKey::predef(HKEY_CURRENT_USER);
            let (run, _) = hkcu
                .create_subkey(r"Software\Microsoft\Windows\CurrentVersion\Run")
                .unwrap();
            run.set_value(
                &run_value_name,
                &format!("\"{}\" --minimized", app_exe.to_string_lossy()),
            )
            .unwrap();
        }
        let run_guard = RunValueGuard {
            name: run_value_name.clone(),
        };

        let log = tmp.path().join("full-run log.txt");
        let mut program = program_stub("Polar Full Fixture App");
        program.publisher = "PolarFullVendor".into();
        program.location = location_text.clone();
        program.registry_key = registration.full_path.clone();
        program.registry_subkey = registration.key_name.clone();
        program.uninstall = format!(
            "\"{}\" --registry \"{}\" --log \"{}\"",
            fixture_text,
            registration.full_path,
            log.to_string_lossy()
        );

        let state = AppState::default();
        let outcome = run_uninstall_inner(&state, &program);
        assert_eq!(outcome.status, "verified", "message: {}", outcome.message);
        assert!(outcome.verified);
        assert_eq!(outcome.exit_code, Some(0));
        assert!(outcome.history_recorded);
        assert!(outcome.attempts >= 1);
        assert!(!reg_key_exists(&registration.full_path));
        assert!(log.is_file(), "fixture log should exist");
        let leftovers: Vec<&LeftoverItem> = outcome.leftovers.items.iter().collect();
        assert!(
            leftovers.iter().any(|item| item.kind == "folder"
                && item.path.eq_ignore_ascii_case(&location_text)),
            "installation folder should be listed: {:#?}",
            leftovers.iter().map(|i| (&i.kind, &i.path)).collect::<Vec<_>>()
        );
        assert!(
            leftovers.iter().any(|item| item.kind == "registry"
                && item.path.eq_ignore_ascii_case(&settings.full_path)),
            "settings key should be listed"
        );
        assert!(
            leftovers
                .iter()
                .any(|item| item.kind == "registry_value"
                    && item.path.eq_ignore_ascii_case(&format!(
                        r"HKCU\Software\Microsoft\Windows\CurrentVersion\Run|{}",
                        run_value_name
                    ))),
            "startup value should be listed"
        );

        // History and stats are written into the redirected app data folder.
        let app_data = fake_local.join("PolarUninstaller");
        let history = fs::read_to_string(app_data.join("history.json")).expect("history written");
        assert!(history.contains("Polar Full Fixture App"));
        assert!(app_data.join("space-freed.json").is_file());

        let cleanup = remove_leftovers_inner(
            &outcome.leftovers.items,
            "Polar Full Fixture App",
            false,
            &outcome.operation_id,
        );
        for result in &cleanup.items {
            assert!(
                result.success,
                "cleanup failed for {}: {:?}",
                result.path, result.error
            );
        }
        assert!(!install.exists());
        assert!(!reg_key_exists(&settings.full_path));
        let hkcu = RegKey::predef(HKEY_CURRENT_USER);
        let run = hkcu
            .open_subkey_with_flags(
                r"Software\Microsoft\Windows\CurrentVersion\Run",
                KEY_READ,
            )
            .unwrap();
        assert!(run.get_value::<String, _>(&run_value_name).is_err());
        drop(run);

        // Registry backups were written for the leftover registry cleanup.
        let backups = fs::read_dir(app_data.join("RegistryBackups"))
            .map(|entries| entries.flatten().count())
            .unwrap_or(0);
        assert!(backups >= 1, "registry backups should be created");

        drop(run_guard);
        drop(settings);
        drop(registration);
        drop(env_guard);
    }

    /// End-to-end deep flow against the compiled fixture: official removal is
    /// verified, the remaining payload is swept while personal data survives,
    /// and eligible registry leftovers are cleaned automatically.
    #[test]
    fn fixture_full_run_deep_flow_sweeps_and_auto_cleans() {
        let Some(fixture) = std::env::var_os("POLAR_FIXTURE_UNINSTALLER").map(PathBuf::from) else {
            return;
        };
        if std::env::var_os("POLAR_FIXTURE_FULL").is_none() {
            return;
        }
        assert!(fixture.is_file(), "fixture missing: {}", fixture.display());
        let fixture_text = fixture.to_string_lossy().to_string();

        let tmp = TempDir::new("deep-fixture");
        let fake_local = tmp.path().join("LocalAppData");
        fs::create_dir_all(&fake_local).unwrap();
        let env_guard = EnvVarGuard::set("LOCALAPPDATA", fake_local.as_os_str());

        let install = tmp.path().join("Polar Deep Fixture Uno");
        fs::create_dir_all(install.join("saves")).unwrap();
        fs::create_dir_all(install.join("config")).unwrap();
        let app_exe = install.join("polardeepfixture.exe");
        fs::write(&app_exe, b"fixture").unwrap();
        fs::write(install.join("remaining.bin"), vec![7u8; 600]).unwrap();
        fs::write(install.join("saves").join("slot.sav"), b"save").unwrap();
        fs::write(install.join("config").join("settings.json"), b"{}").unwrap();
        let location_text = install.to_string_lossy().to_string();

        let registration = TestRegKey::create(
            "FullDeepFixture",
            &[
                ("DisplayName", "Polar Deep Fixture Uno"),
                ("Publisher", "PolarDeepFixtureVendor"),
                ("InstallLocation", &location_text),
            ],
        );
        let settings = TestHkcuKey::create(
            r"Software\PolarDeepFixtureVendor\Polar Deep Fixture Uno",
            &[("Setting", "1")],
        );
        let run_value_name = unique_key("DeepRun");
        {
            let hkcu = RegKey::predef(HKEY_CURRENT_USER);
            let (run, _) = hkcu
                .create_subkey(r"Software\Microsoft\Windows\CurrentVersion\Run")
                .unwrap();
            run.set_value(
                &run_value_name,
                &format!("\"{}\" --minimized", app_exe.to_string_lossy()),
            )
            .unwrap();
        }
        let run_guard = RunValueGuard {
            name: run_value_name.clone(),
        };

        let log = tmp.path().join("deep-run log.txt");
        let mut program = program_stub("Polar Deep Fixture Uno");
        program.publisher = "PolarDeepFixtureVendor".into();
        program.location = location_text.clone();
        program.registry_key = registration.full_path.clone();
        program.registry_subkey = registration.key_name.clone();
        program.uninstall = format!(
            "\"{}\" --registry \"{}\" --log \"{}\"",
            fixture_text,
            registration.full_path,
            log.to_string_lossy()
        );

        let state = AppState::default();
        let outcome = run_uninstall_with_progress(
            &state,
            &program,
            &UninstallOptions::default(),
            &mut |_, _| {},
        );
        assert_eq!(outcome.status, "verified", "message: {}", outcome.message);
        assert!(!outcome.direct_removal);
        assert_eq!(outcome.exit_code, Some(0));
        assert!(!reg_key_exists(&registration.full_path));
        assert!(!install.join("polardeepfixture.exe").exists());
        assert!(!install.join("remaining.bin").exists());
        assert!(install.join("saves").join("slot.sav").is_file());
        assert!(install.join("config").join("settings.json").is_file());
        assert!(!reg_key_exists(&settings.full_path));
        {
            let hkcu = RegKey::predef(HKEY_CURRENT_USER);
            let run = hkcu
                .open_subkey_with_flags(r"Software\Microsoft\Windows\CurrentVersion\Run", KEY_READ)
                .unwrap();
            assert!(run.get_value::<String, _>(&run_value_name).is_err());
        }
        let cleanup = outcome.cleanup.as_ref().expect("auto cleanup ran");
        assert!(cleanup.items.iter().all(|item| item.success));
        assert!(cleanup
            .items
            .iter()
            .any(|item| item.path.eq_ignore_ascii_case(&settings.full_path)));
        assert!(cleanup
            .items
            .iter()
            .any(|item| item.path.to_ascii_lowercase().contains(&run_value_name.to_ascii_lowercase())));
        assert!(outcome.leftovers.items.iter().all(|item| item.preserved));
        assert!(outcome
            .leftovers
            .items
            .iter()
            .any(|item| item.path.ends_with("slot.sav")));
        assert!(!outcome
            .leftovers
            .items
            .iter()
            .any(|item| item.kind == "folder" && item.path.eq_ignore_ascii_case(&location_text)));

        drop(run_guard);
        drop(settings);
        drop(registration);
        drop(env_guard);
    }

    /// End-to-end execution against a real fixture executable. Run with
    /// POLAR_FIXTURE_UNINSTALLER pointing at the compiled fixture; skipped
    /// otherwise so normal unit test runs stay fast and self-contained.
    #[test]
    fn fixture_uninstaller_handles_quoted_paths_arguments_and_quiet_fallback() {
        let Some(fixture) = std::env::var_os("POLAR_FIXTURE_UNINSTALLER").map(PathBuf::from) else {
            return;
        };
        assert!(fixture.is_file(), "fixture missing: {}", fixture.display());
        let fixture_text = fixture.to_string_lossy().to_string();
        assert!(fixture_text.contains(' '), "fixture path should contain spaces");

        let tmp = TempDir::new("fixture");
        let install = tmp.path().join("Fixture Installed App");
        fs::create_dir_all(&install).unwrap();
        fs::write(install.join("leftover.log"), b"log").unwrap();
        let log = tmp.path().join("fixture run log.txt");

        // 1. Quoted executable path, quoted arguments and exit code 0.
        let registration = TestRegKey::create(
            "FixtureSuccess",
            &[
                ("DisplayName", "Polar Fixture Success"),
                ("InstallLocation", &install.to_string_lossy()),
            ],
        );
        let mut program = program_stub("Polar Fixture Success");
        program.registry_key = registration.full_path.clone();
        program.registry_subkey = registration.key_name.clone();
        program.location = install.to_string_lossy().to_string();
        program.uninstall = format!(
            "\"{}\" --registry \"{}\" --log \"{}\"",
            fixture_text,
            registration.full_path,
            log.to_string_lossy()
        );
        let outcome = execute_uninstall(&program).expect("fixture should start directly");
        assert!(matches!(outcome, ExecOutcome::Exit(0)), "exit code must be 0");
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "{}", reason);
        let log_text = fs::read_to_string(&log).expect("fixture log");
        assert!(log_text.contains("run cwd="), "fixture executed: {}", log_text);
        assert!(log_text.contains("--registry"), "arguments were parsed: {}", log_text);
        drop(registration);
        let scan = scan_leftovers_inner(&program);
        assert!(scan
            .items
            .iter()
            .any(|item| item.kind == "folder" && item.path.eq_ignore_ascii_case(&program.location)));

        // 2. Primary command fails (nonzero, registration intact); the quiet
        // fallback runs and removes the registration.
        let registration = TestRegKey::create(
            "FixtureFallback",
            &[
                ("DisplayName", "Polar Fixture Fallback"),
                ("InstallLocation", &install.to_string_lossy()),
            ],
        );
        let mut program = program_stub("Polar Fixture Fallback");
        program.registry_key = registration.full_path.clone();
        program.registry_subkey = registration.key_name.clone();
        program.location = install.to_string_lossy().to_string();
        program.uninstall = format!(
            "\"{}\" --fail-before 1 --log \"{}\"",
            fixture_text,
            log.to_string_lossy()
        );
        program.quiet_uninstall = format!(
            "\"{}\" --registry \"{}\" --log \"{}\"",
            fixture_text,
            registration.full_path,
            log.to_string_lossy()
        );
        let outcome = execute_uninstall(&program).expect("fallback fixture should run");
        assert!(matches!(outcome, ExecOutcome::Exit(0)));
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "{}", reason);
        drop(registration);

        // 3. A failing uninstaller that leaves registration intact must stay
        // unverified and produce clean message punctuation.
        let registration = TestRegKey::create(
            "FixtureFailure",
            &[("DisplayName", "Polar Fixture Failure")],
        );
        let mut program = program_stub("Polar Fixture Failure");
        program.registry_key = registration.full_path.clone();
        program.registry_subkey = registration.key_name.clone();
        program.location = install.to_string_lossy().to_string();
        program.uninstall = format!("\"{}\" --fail-before 7", fixture_text);
        let outcome = execute_uninstall(&program).expect("failing fixture still started");
        assert!(matches!(outcome, ExecOutcome::Exit(7)));
        let (verified, reason) = verify_removed(&program);
        assert!(!verified);
        assert_eq!(reason, "The Windows uninstall registration still exists.");
        let message = unverified_exit_message(7, &reason);
        assert!(message.contains("exited with code 7 but the Windows uninstall registration still exists. Finish"));
        assert!(!message.contains(".."));
        drop(registration);
    }

    fn fresh_launcher_numeric_id() -> String {
        let seq = TEST_SEQ.fetch_add(1, Ordering::Relaxed) as u64;
        let mut candidate =
            8_000_000_000u64 + (std::process::id() as u64 % 100_000) * 10_000 + seq;
        loop {
            let ubisoft = format!(r"HKCU\Software\Ubisoft\Launcher\Installs\{}", candidate);
            let gog = format!(r"HKCU\Software\GOG.com\Games\{}", candidate);
            if !reg_key_exists(&ubisoft) && !reg_key_exists(&gog) {
                return candidate.to_string();
            }
            candidate += 1;
        }
    }

    #[test]
    fn launcher_route_prefers_native_command_then_verified_protocol_and_gog_payload() {
        let tmp = TempDir::new("launcher-route");
        let install = tmp.path().join("Polar Launcher Route Game");
        fs::create_dir_all(&install).unwrap();
        let exe = install.join("launcher game uninstaller.exe");
        copy_notepad(&exe);
        let exe_text = exe.to_string_lossy().to_string();
        let location = install.to_string_lossy().to_string();
        let native_command = format!("\"{}\" --uninstall", exe_text);
        let expected_native = LauncherRoute::Native(vec![ResolvedCommand {
            executable: exe_text.clone(),
            arguments: vec!["--uninstall".into()],
        }]);

        // A registered game-specific native command wins for every launcher.
        for (source, identifier) in [
            ("Ubisoft", "ubisoft:12345"),
            ("EA", "ea:POLARPRODUCT"),
            ("Battle.net", "battlenet:POLAR_UID"),
            ("Rockstar Games", "rockstar:PolarFixture"),
            ("Riot Games", "riot:polarvalorant"),
            ("GOG", "gog:12345"),
        ] {
            let mut program = launcher_stub(source, identifier, &location);
            program.uninstall = native_command.clone();
            let kind = launcher_kind(&program).expect("launcher kind");
            assert_eq!(
                plan_launcher_route_with(&program, kind, true),
                Ok(expected_native.clone()),
                "native command should win for {source}"
            );
        }

        // Ubisoft falls back to its protocol handler only for a numeric product
        // id and only when the uplay protocol is actually registered.
        let mut ubisoft = launcher_stub("Ubisoft", "ubisoft:12345", &location);
        assert_eq!(
            plan_launcher_route_with(&ubisoft, "ubisoft", true),
            Ok(LauncherRoute::Protocol("uplay://uninstall/12345".into()))
        );
        assert!(plan_launcher_route_with(&ubisoft, "ubisoft", false)
            .unwrap_err()
            .contains("no registered launcher removal"));
        ubisoft.identifier = "ubisoft:0".into();
        assert!(plan_launcher_route_with(&ubisoft, "ubisoft", true).is_err());
        ubisoft.identifier = "ubisoft:abc".into();
        assert!(plan_launcher_route_with(&ubisoft, "ubisoft", true).is_err());
        ubisoft.identifier = "ubisoft:12345".into();
        ubisoft.uninstall = "uplay://uninstall/12345".into();
        assert_eq!(
            plan_launcher_route_with(&ubisoft, "ubisoft", true),
            Ok(LauncherRoute::Protocol("uplay://uninstall/12345".into()))
        );

        // Steam/Epic removal URIs become protocol routes, never executables.
        for (source, identifier, uri) in [
            ("Steam", "steam:400", "steam://uninstall/400"),
            (
                "Epic Games",
                "epic:0123456789abcdef0123456789abcdef",
                "com.epicgames.launcher://apps/ns:cat:app?action=uninstall",
            ),
        ] {
            let mut program = launcher_stub(source, identifier, &location);
            program.uninstall = uri.into();
            let kind = launcher_kind(&program).unwrap();
            assert_eq!(
                plan_launcher_route_with(&program, kind, false),
                Ok(LauncherRoute::Protocol(uri.into()))
            );
            program.uninstall.clear();
            assert!(plan_launcher_route_with(&program, kind, false).is_err());
        }

        // No-command games on launchers without a verified route are refused.
        for (source, identifier) in [
            ("EA", "ea:POLARPRODUCT"),
            ("Battle.net", "battlenet:POLAR_UID"),
            ("Rockstar Games", "rockstar:PolarFixture"),
            ("Riot Games", "riot:polarvalorant"),
        ] {
            let program = launcher_stub(source, identifier, &location);
            let kind = launcher_kind(&program).unwrap();
            let error = plan_launcher_route_with(&program, kind, true).unwrap_err();
            assert!(error.contains("no registered launcher removal"), "{error}");
        }

        // GOG uses its own verified payload uninstaller before giving up.
        let gog_dir = tmp.path().join("GOG Payload Fixture");
        fs::create_dir_all(&gog_dir).unwrap();
        fs::write(
            gog_dir.join("goggame-555.info"),
            r#"{"gameId":"555","name":"GOG Payload Fixture"}"#,
        )
        .unwrap();
        let mut gog = launcher_stub("GOG", "gog:555", gog_dir.to_string_lossy());
        assert!(plan_launcher_route_with(&gog, "gog", false).is_err());
        fs::write(gog_dir.join("unins000.exe"), b"fixture").unwrap();
        assert!(plan_launcher_route_with(&gog, "gog", false).is_err());
        fs::write(gog_dir.join("unins000.dat"), b"fixture").unwrap();
        assert_eq!(
            plan_launcher_route_with(&gog, "gog", false),
            Ok(LauncherRoute::GogPayload(gog_dir.join("unins000.exe")))
        );
        // Native commands still win; a protocol URI is not a native command.
        gog.uninstall = native_command.clone();
        assert_eq!(
            plan_launcher_route_with(&gog, "gog", false),
            Ok(expected_native)
        );
        gog.uninstall = "goggalaxy://openGameView/555".into();
        assert_eq!(
            plan_launcher_route_with(&gog, "gog", false),
            Ok(LauncherRoute::GogPayload(gog_dir.join("unins000.exe")))
        );
        fs::write(
            gog_dir.join("goggame-666.info"),
            r#"{"gameId":"666"}"#,
        )
        .unwrap();
        assert!(plan_launcher_route_with(&gog, "gog", false).is_err());

        // Execution refuses an unsupported launcher game without starting
        // anything or producing a false completion.
        let mut ea_no_command = launcher_stub("EA", "ea:POLARPRODUCT", &location);
        ea_no_command.uninstall.clear();
        let error = execute_uninstall(&ea_no_command).unwrap_err();
        assert!(error.contains("no registered launcher removal"), "{error}");
        let outcome = run_uninstall_inner(&AppState::default(), &ea_no_command);
        assert_eq!(outcome.status, "unavailable");
        assert!(!outcome.verified);
        assert!(!outcome.history_recorded);
        assert!(outcome.leftovers.items.is_empty());
    }

    #[test]
    fn launcher_verification_tracks_ubisoft_rockstar_gog_and_ea_records() {
        let tmp = TempDir::new("launcher-verify");
        let make_folder = |name: &str| {
            let dir = tmp.path().join(name);
            fs::create_dir_all(&dir).unwrap();
            fs::write(dir.join("game.exe"), b"fixture").unwrap();
            dir.to_string_lossy().to_string()
        };

        // Ubisoft Connect: both the launcher install key and ARP key count.
        let ubisoft_id = fresh_launcher_numeric_id();
        let location = make_folder("Ubisoft Fixture");
        let arp = TestRegKey::create(
            "UbiVerify",
            &[
                ("DisplayName", "Polar Ubisoft Fixture"),
                ("InstallLocation", &location),
            ],
        );
        let ubisoft_key = TestRegTree::create(
            &format!(r"Software\Ubisoft\Launcher\Installs\{}", ubisoft_id),
            &[("InstallDir", &location)],
        );
        let mut program = launcher_stub(
            "Ubisoft",
            &format!("ubisoft:{}", ubisoft_id),
            &location,
        );
        program.registry_key = arp.full_path.clone();
        program.registry_subkey = arp.key_name.clone();
        let (verified, reason) = verify_removed(&program);
        assert!(!verified);
        assert!(reason.contains("Ubisoft Connect still records"));
        arp.delete();
        let (verified, reason) = verify_removed(&program);
        assert!(!verified, "Ubisoft launcher install key is still present");
        assert!(reason.contains("Ubisoft Connect still records"));
        ubisoft_key.delete();
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "{}", reason);
        assert!(reason.contains("Ubisoft Connect removed the installation record"));
        assert!(reason.contains("Remaining game files"));
        fs::remove_dir_all(&location).unwrap();
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "{}", reason);
        assert!(reason.contains("installation record and game files were removed"));
        drop(ubisoft_key);
        drop(arp);

        // Rockstar Games Launcher registration key.
        let rockstar_name = format!(
            "PolarFixture{}",
            TEST_SEQ.fetch_add(1, Ordering::Relaxed)
        );
        let location = make_folder("Rockstar Fixture");
        let arp = TestRegKey::create(
            "RockstarVerify",
            &[
                ("DisplayName", "Polar Rockstar Fixture"),
                ("InstallLocation", &location),
            ],
        );
        let rockstar_key = TestRegTree::create(
            &format!(r"Software\Rockstar Games\{}", rockstar_name),
            &[("InstallFolder", &location)],
        );
        let mut program = launcher_stub(
            "Rockstar Games",
            &format!("rockstar:{}", rockstar_name),
            &location,
        );
        program.registry_key = arp.full_path.clone();
        program.registry_subkey = arp.key_name.clone();
        let (verified, reason) = verify_removed(&program);
        assert!(!verified);
        assert!(reason.contains("Rockstar Games Launcher still records"));
        arp.delete();
        let (verified, reason) = verify_removed(&program);
        assert!(!verified, "Rockstar registration key is still present");
        assert!(reason.contains("Rockstar Games Launcher still records"));
        rockstar_key.delete();
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "{}", reason);
        assert!(reason.contains("Rockstar Games Launcher removed the installation record"));
        assert!(reason.contains("Remaining game files"));
        fs::remove_dir_all(&location).unwrap();
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "{}", reason);
        assert!(reason.contains("Rockstar Games Launcher installation record and game files were removed"));
        drop(rockstar_key);
        drop(arp);

        // GOG: the numeric per-game key must be gone too.
        let gog_id = fresh_launcher_numeric_id();
        let location = make_folder("GOG Fixture");
        let arp = TestRegKey::create(
            "GogVerify",
            &[
                ("DisplayName", "Polar GOG Fixture"),
                ("InstallLocation", &location),
            ],
        );
        let gog_key = TestRegTree::create(
            &format!(r"Software\GOG.com\Games\{}", gog_id),
            &[("path", &location)],
        );
        let mut program = launcher_stub("GOG", &format!("gog:{}", gog_id), &location);
        program.registry_key = arp.full_path.clone();
        program.registry_subkey = arp.key_name.clone();
        let (verified, reason) = verify_removed(&program);
        assert!(!verified);
        assert!(reason.contains("GOG still records"));
        arp.delete();
        let (verified, reason) = verify_removed(&program);
        assert!(!verified, "GOG per-game key is still present");
        assert!(reason.contains("GOG still records"));
        gog_key.delete();
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "{}", reason);
        assert!(reason.contains("GOG removed the installation record"));
        assert!(reason.contains("Remaining game files"));
        fs::remove_dir_all(&location).unwrap();
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "{}", reason);
        assert!(reason.contains("GOG installation record and game files were removed"));
        drop(gog_key);
        drop(arp);

        // EA: the EA registration is authoritative; the folder may remain as
        // leftovers once that registration is gone.
        let location = make_folder("EA Fixture");
        let arp = TestRegKey::create(
            "EAVerify",
            &[
                ("DisplayName", "Polar EA Fixture"),
                ("Publisher", "Electronic Arts"),
                ("InstallLocation", &location),
            ],
        );
        let mut program = launcher_stub("EA", "ea:POLAREA-FIXTURE", &location);
        program.registry_key = arp.full_path.clone();
        program.registry_subkey = arp.key_name.clone();
        let (verified, reason) = verify_removed(&program);
        assert!(!verified);
        assert!(reason.contains("The EA uninstall registration still exists"));
        arp.delete();
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "{}", reason);
        assert!(reason.contains("EA app removed the installation record"));
        assert!(reason.contains("Remaining game files"));
        fs::remove_dir_all(&location).unwrap();
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "{}", reason);
        assert_eq!(
            reason,
            "The EA app installation record and game files were removed."
        );
    }

    #[test]
    fn launcher_verification_tracks_riot_battlenet_and_epic_records() {
        let tmp = TempDir::new("launcher-verify-meta");
        let program_data = tmp.path().join("ProgramData");
        let local = tmp.path().join("LocalAppData");
        fs::create_dir_all(&program_data).unwrap();
        fs::create_dir_all(&local).unwrap();
        let _program_data_guard = EnvVarGuard::set("ProgramData", program_data.as_os_str());
        let _local_guard = EnvVarGuard::set("LOCALAPPDATA", local.as_os_str());
        let make_folder = |name: &str| {
            let dir = tmp.path().join(name);
            fs::create_dir_all(&dir).unwrap();
            fs::write(dir.join("game.exe"), b"fixture").unwrap();
            dir.to_string_lossy().to_string()
        };

        // Battle.net: ARP registration or any Agent product record (even an
        // unreadable/malformed database) keeps the game present.
        let location = make_folder("Battle.net Fixture");
        let arp = TestRegKey::create(
            "BattleNetVerify",
            &[("DisplayName", "Polar Battle.net Fixture")],
        );
        let database = program_data.join(r"Battle.net\Agent\product.db");
        fs::create_dir_all(database.parent().unwrap()).unwrap();
        fs::write(&database, [0x0a, 0x05, 0x01]).unwrap();
        let mut program = launcher_stub("Battle.net", "battlenet:POLAR_UID", &location);
        program.registry_key = arp.full_path.clone();
        program.registry_subkey = arp.key_name.clone();
        let (verified, reason) = verify_removed(&program);
        assert!(!verified);
        assert!(reason.contains("Battle.net or a Windows uninstall registration"));
        arp.delete();
        let (verified, reason) = verify_removed(&program);
        assert!(!verified, "malformed Agent database must fail closed");
        assert!(reason.contains("Battle.net or a Windows uninstall registration"));
        fs::remove_file(&database).unwrap();
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "{}", reason);
        assert!(reason.contains("Battle.net removed the installation record"));
        assert!(reason.contains("Remaining game files"));
        fs::remove_dir_all(&location).unwrap();
        let (verified, _) = verify_removed(&program);
        assert!(verified);

        // Riot Client: registration key or live product metadata counts.
        let product = format!(
            "polarriotfixture{}",
            TEST_SEQ.fetch_add(1, Ordering::Relaxed)
        );
        let riot_root = tmp.path().join(format!("Riot Games\\{}", product));
        let live = riot_root.join("live");
        fs::create_dir_all(&live).unwrap();
        fs::write(live.join("game.exe"), b"fixture").unwrap();
        let metadata = program_data
            .join(r"Riot Games\Metadata")
            .join(format!("{}.live", product));
        fs::create_dir_all(&metadata).unwrap();
        let settings = metadata.join(format!("{}.live.product_settings.yaml", product));
        fs::write(
            &settings,
            format!(
                "product_install_full_path: \"{}\"\nproduct_install_root: \"{}\"\n",
                live.to_string_lossy(),
                riot_root.to_string_lossy()
            ),
        )
        .unwrap();
        let arp = TestRegKey::create(
            "RiotVerify",
            &[
                ("DisplayName", "Polar Riot Fixture"),
                ("Publisher", "Riot Games"),
            ],
        );
        let location = live.to_string_lossy().to_string();
        let mut program =
            launcher_stub("Riot Games", &format!("riot:{}", product), &location);
        program.registry_key = arp.full_path.clone();
        program.registry_subkey = arp.key_name.clone();
        let (verified, reason) = verify_removed(&program);
        assert!(!verified);
        assert!(reason.contains("A Riot Games uninstall registration still exists"));
        arp.delete();
        let (verified, reason) = verify_removed(&program);
        assert!(!verified);
        assert!(reason.contains("Riot Client metadata still points to a live installation"));
        fs::remove_dir_all(&metadata).unwrap();
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "{}", reason);
        assert!(reason.contains("Riot Client removed the installation record"));
        assert!(reason.contains("Remaining game files"));
        fs::remove_dir_all(&riot_root).unwrap();
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "{}", reason);
        assert!(reason.contains("The Riot Client installation record and game files were removed"));
        drop(arp);

        // Epic Games: manifests, launcher index and EGL v2 installation log.
        let namespace = "a".repeat(32);
        let catalog = "b".repeat(32);
        let installation_id = "c".repeat(32);
        let app = "PolarEpicFixture";
        let location = make_folder("Epic Fixture");
        let manifest_dir = program_data.join(r"Epic\EpicGamesLauncher\Data\Manifests");
        fs::create_dir_all(&manifest_dir).unwrap();
        let manifest = manifest_dir.join("polarfixture.item");
        let manifest_value = serde_json::json!({
            "DisplayName": "Polar Epic Fixture",
            "AppName": app,
            "CatalogNamespace": namespace,
            "CatalogItemId": catalog,
            "InstallLocation": location,
            "LaunchExecutable": "game.exe",
            "AppVersionString": "1.0.0",
            "InstallSize": 4096u64
        });
        fs::write(&manifest, manifest_value.to_string()).unwrap();
        let mut program =
            launcher_stub("Epic Games", &format!("epic:{}", catalog), &location);
        program.app_id = app.into();
        let (verified, reason) = verify_removed(&program);
        assert!(!verified);
        assert!(reason.contains("Epic Games still lists this installation"));
        let index = program_data.join(r"Epic\UnrealEngineLauncher\LauncherInstalled.dat");
        fs::create_dir_all(index.parent().unwrap()).unwrap();
        fs::write(
            &index,
            serde_json::json!({ "InstallationList": [manifest_value] }).to_string(),
        )
        .unwrap();
        fs::remove_file(&manifest).unwrap();
        let (verified, reason) = verify_removed(&program);
        assert!(!verified, "launcher installation index still lists the game");
        assert!(reason.contains("Epic Games still lists this installation"));
        fs::remove_file(&index).unwrap();
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "{}", reason);
        assert!(reason.contains("Epic Games removed the installation record"));
        assert!(reason.contains("Remaining game files"));
        let log = local.join(r"com.epicgames.eglv2\installations.jsonl");
        fs::create_dir_all(log.parent().unwrap()).unwrap();
        let v2_dir = tmp.path().join("Epic V2 Fixture");
        fs::create_dir_all(&v2_dir).unwrap();
        fs::write(v2_dir.join("v2.exe"), b"fixture").unwrap();
        fs::write(
            &log,
            serde_json::json!({
                "installationId": installation_id,
                "complete": true,
                "dir": v2_dir.to_string_lossy(),
                "namespace": namespace,
                "itemId": catalog,
                "artifactId": "PolarEpicFixture",
                "launchExecutable": "v2.exe",
                "version": "2.0.0"
            })
            .to_string(),
        )
        .unwrap();
        let (verified, reason) = verify_removed(&program);
        assert!(!verified, "EGL v2 log still lists the game");
        assert!(reason.contains("Epic Games still lists this installation"));
        fs::remove_file(&log).unwrap();
        let (verified, reason) = verify_removed(&program);
        assert!(verified, "{}", reason);
        assert!(reason.contains("Remaining game files"));
    }

    #[test]
    fn leftover_scan_and_cleanup_target_exact_launcher_registrations_only() {
        let snapshot = AppDataSnapshot::capture();
        let ubisoft_id = fresh_launcher_numeric_id();
        let ubisoft_sibling = format!("{}9", ubisoft_id);
        let ubisoft_key = TestRegTree::create(
            &format!(r"Software\Ubisoft\Launcher\Installs\{}", ubisoft_id),
            &[("InstallDir", r"C:\NoSuchFixture")],
        );
        let ubisoft_other = TestRegTree::create(
            &format!(r"Software\Ubisoft\Launcher\Installs\{}", ubisoft_sibling),
            &[],
        );

        let gog_id = fresh_launcher_numeric_id();
        let gog_sibling = format!("{}9", gog_id);
        let gog_key = TestRegTree::create(
            &format!(r"Software\GOG.com\Games\{}", gog_id),
            &[],
        );
        let gog_other = TestRegTree::create(
            &format!(r"Software\GOG.com\Games\{}", gog_sibling),
            &[],
        );

        let rockstar_name = format!(
            "PolarFixture{}",
            TEST_SEQ.fetch_add(1, Ordering::Relaxed)
        );
        let rockstar_sibling = format!("{}Other", rockstar_name);
        let rockstar_key = TestRegTree::create(
            &format!(r"Software\Rockstar Games\{}", rockstar_name),
            &[],
        );
        let rockstar_other = TestRegTree::create(
            &format!(r"Software\Rockstar Games\{}", rockstar_sibling),
            &[],
        );

        let cases = [
            (
                launcher_stub("Ubisoft", &format!("ubisoft:{}", ubisoft_id), ""),
                format!(r"HKCU\SOFTWARE\Ubisoft\Launcher\Installs\{}", ubisoft_id),
            ),
            (
                launcher_stub("GOG", &format!("gog:{}", gog_id), ""),
                format!(r"HKCU\SOFTWARE\GOG.com\Games\{}", gog_id),
            ),
            (
                launcher_stub(
                    "Rockstar Games",
                    &format!("rockstar:{}", rockstar_name),
                    "",
                ),
                format!(r"HKCU\SOFTWARE\Rockstar Games\{}", rockstar_name),
            ),
        ];
        let mut cleanup_items = Vec::new();
        for (program, expected_key) in &cases {
            let scan = scan_leftovers_inner(program);
            let registry_items: Vec<&LeftoverItem> = scan
                .items
                .iter()
                .filter(|item| item.kind == "registry")
                .collect();
            assert_eq!(
                registry_items.len(),
                1,
                "only the exact launcher key should be listed: {:#?}",
                registry_items.iter().map(|i| &i.path).collect::<Vec<_>>()
            );
            assert!(registry_items[0].path.eq_ignore_ascii_case(expected_key));
            assert_eq!(registry_items[0].label, "Leftover launcher registration");
            cleanup_items.extend(scan.items);
        }

        // Malformed identities never become registry deletion targets.
        for program in [
            launcher_stub("Ubisoft", r"ubisoft:..\Bad", ""),
            launcher_stub("Rockstar Games", r"rockstar:Bad\Child", ""),
            launcher_stub("GOG", "gog:12x", ""),
        ] {
            let scan = scan_leftovers_inner(&program);
            assert!(
                !scan.items.iter().any(|item| item.kind == "registry"),
                "unsafe launcher identity was targeted: {:?}",
                scan.items.iter().map(|i| &i.path).collect::<Vec<_>>()
            );
        }

        let cleanup = remove_leftovers_inner(
            &cleanup_items,
            "launcher-fixture",
            false,
            "polar-test-launcher-cleanup",
        );
        assert_eq!(cleanup.items.len(), cleanup_items.len());
        for result in &cleanup.items {
            assert!(
                result.success,
                "cleanup failed for {}: {:?}",
                result.path, result.error
            );
        }
        assert!(!reg_key_exists(&ubisoft_key.full_path));
        assert!(!reg_key_exists(&gog_key.full_path));
        assert!(!reg_key_exists(&rockstar_key.full_path));
        assert!(reg_key_exists(&ubisoft_other.full_path));
        assert!(reg_key_exists(&gog_other.full_path));
        assert!(reg_key_exists(&rockstar_other.full_path));
        drop(snapshot);
        drop(rockstar_other);
        drop(rockstar_key);
        drop(gog_other);
        drop(gog_key);
        drop(ubisoft_other);
        drop(ubisoft_key);
    }

    #[test]
    fn store_package_verification_uses_exact_registration() {
        let mut program = program_stub("Polar Store Verify Fixture");
        program.source = "Microsoft Store".into();
        program.is_store = true;
        let suffix = format!("{}", std::process::id());
        let missing = format!("PolarTest.VerifyMissing_{}_x64__polar", suffix);
        program.package_full_name = missing;
        let (ok, reason) = verify_removed(&program);
        assert!(ok, "an unregistered package must verify as removed: {reason}");

        // A live repository registration under the exact full name must NOT be
        // mistaken for a completed removal (the old Get-AppxPackage -Package
        // probe always failed to bind and reported every package as gone).
        let live = format!("PolarTest.VerifyLive_{}_x64__polar", suffix);
        let key_path = format!(
            r"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages\{}",
            live
        );
        {
            let _live_key = TestRegTree::create(&key_path, &[]);
            assert!(package_installed(&live));
            program.package_full_name = live.clone();
            let (ok, reason) = verify_removed(&program);
            assert!(!ok, "a registered package must not verify as removed");
            assert!(
                reason.contains("still installed"),
                "unexpected verification reason: {reason}"
            );
        }
        let (ok, reason) = verify_removed(&program);
        assert!(ok, "removal should verify once the registration disappears: {reason}");
    }

    #[test]
    fn windows_apps_store_payload_is_protected_from_leftovers() {
        let tmp = TempDir::new("windowsapps");
        let payload = tmp
            .path()
            .join("WindowsApps")
            .join("PolarTest.FakeStore_1.0.0.0_x64__polar");
        fs::create_dir_all(&payload).unwrap();
        fs::write(payload.join("payload.bin"), vec![7u8; 512]).unwrap();

        let mut program = program_stub("Polar Store Payload Fixture");
        program.source = "Microsoft Store".into();
        program.is_store = true;
        program.location = payload.to_string_lossy().to_string();
        program.package_family = "PolarTest.FakeStore_polar".into();
        program.package_full_name = "PolarTest.FakeStore_1.0.0.0_x64__polar".into();

        assert!(!path_is_safe_leftover(&payload));
        assert!(direct_removal_root(&program).is_err());
        let scan = scan_leftovers_inner(&program);
        assert!(
            !scan
                .items
                .iter()
                .any(|item| is_windows_apps_path(&item.path)),
            "WindowsApps payload must never be listed as a leftover: {:?}",
            scan.items.iter().map(|item| &item.path).collect::<Vec<_>>()
        );

        // Even a stale/manual target under WindowsApps is refused before any
        // filesystem call, so cleanup can never surface an Access denied error.
        let refused = remove_leftovers_inner(
            &[leftover_stub("folder", payload.to_string_lossy())],
            "test-owner",
            false,
            "polar-test-windowsapps",
        );
        assert_eq!(refused.items.len(), 1);
        assert!(!refused.items[0].success);
        assert!(
            refused.items[0]
                .error
                .as_deref()
                .unwrap_or("")
                .contains("protected"),
            "unexpected refusal: {:?}",
            refused.items[0].error
        );
        assert!(payload.join("payload.bin").exists());
    }
}
