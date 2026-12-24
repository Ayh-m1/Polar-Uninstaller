use std::fs;
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::{Child, Command};
use std::time::{Duration, Instant};

use serde::Serialize;
use serde_json::Value;
use winreg::enums::{HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_ALL_ACCESS, KEY_READ};
use winreg::RegKey;

use crate::models::{
    ActionResult, CleanupOutcome, HistoryEntry, LeftoverItem, LeftoverScan, Program,
    UninstallOutcome,
};
use crate::quarantine;
use crate::state::AppState;
use crate::store;
use crate::store::add_space_freed;
use crate::util::{
    dir_size, fnv1a, force_remove_path, is_protected_or_ancestor, is_protected_root,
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

pub fn reg_key_exists(path: &str) -> bool {
    let Some((root, sub)) = split_reg_path(path) else {
        return false;
    };
    if sub.is_empty() {
        return false;
    }
    root.open_subkey_with_flags(&sub, KEY_READ).is_ok()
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

fn ps_quote(value: &str) -> String {
    value.replace('\'', "''")
}

fn package_installed(package_full_name: &str) -> bool {
    let script = format!(
        "if (Get-AppxPackage -Package '{}' -ErrorAction SilentlyContinue) {{ 'present' }} else {{ 'absent' }}",
        ps_quote(package_full_name)
    );
    match run_powershell(&script, 30000) {
        Ok((_, stdout, _)) => stdout.trim().eq_ignore_ascii_case("present"),
        Err(_) => true,
    }
}

fn dir_has_content(path: &Path) -> bool {
    match fs::read_dir(path) {
        Ok(mut entries) => entries.next().is_some(),
        Err(_) => path.exists(),
    }
}

fn uninstall_manifest_path(program: &Program) -> Option<PathBuf> {
    let loc = Path::new(&program.location);
    let common = loc.parent()?;
    let steamapps = common.parent()?;
    Some(steamapps.join(format!("appmanifest_{}.acf", program.app_id)))
}

/// Checks whether the application is really gone.
pub fn verify_removed(program: &Program) -> (bool, String) {
    if program.is_store || program.source.eq_ignore_ascii_case("Microsoft Store") {
        if program.package_full_name.is_empty() {
            return (false, "The package registration is unknown.".into());
        }
        if package_installed(&program.package_full_name) {
            return (false, "The Microsoft Store package is still installed.".into());
        }
        return (true, "The package is no longer registered.".into());
    }
    if program.source.eq_ignore_ascii_case("Steam") {
        let loc_gone = program.location.is_empty() || !Path::new(&program.location).exists();
        let manifest_gone = uninstall_manifest_path(program)
            .map(|p| !p.exists())
            .unwrap_or(true);
        if manifest_gone || loc_gone {
            return (true, "The Steam installation record is gone.".into());
        }
        return (
            false,
            "The game is still listed in Steam. Finish the uninstall in Steam, then re-check.".into(),
        );
    }
    if program.source.eq_ignore_ascii_case("Epic Games") {
        if program.location.is_empty() || !Path::new(&program.location).exists() {
            return (true, "The Epic installation folder is gone.".into());
        }
        return (
            false,
            "The game folder still exists. Finish the uninstall in Epic Games Launcher, then re-check.".into(),
        );
    }
    if !program.registry_key.is_empty() && reg_key_exists(&program.registry_key) {
        return (false, "The Windows uninstall registration still exists.".into());
    }
    if !program.location.is_empty() {
        let loc = Path::new(&program.location);
        if loc.exists() {
            if loc.is_dir() && !dir_has_content(loc) {
                return (true, "The installation folder is empty.".into());
            }
            if !loc.is_dir() && loc.metadata().map(|m| m.len() > 0).unwrap_or(false) {
                return (false, "The installation files still exist.".into());
            }
        }
    }
    if !program.registry_key.is_empty() {
        return (true, "The uninstall registration was removed.".into());
    }
    if !program.location.is_empty() {
        return (true, "The installation folder was removed.".into());
    }
    (true, "The uninstaller finished.".into())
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

fn wait_child(mut child: Child, timeout: Duration) -> Result<i32, String> {
    let start = Instant::now();
    loop {
        match child.try_wait() {
            Ok(Some(status)) => return Ok(status.code().unwrap_or(-1)),
            Ok(None) => {
                if start.elapsed() > timeout {
                    let _ = child.kill();
                    return Err("The uninstaller did not finish in time and was closed.".into());
                }
                std::thread::sleep(Duration::from_millis(120));
            }
            Err(e) => return Err(e.to_string()),
        }
    }
}

fn extract_msi_guid(command: &str) -> Option<String> {
    let start = command.find('{')?;
    let end = command[start..].find('}')? + start;
    Some(command[start..=end].to_string())
}

enum ExecOutcome {
    Exit(i32),
    Timeout,
}

fn execute_uninstall(program: &Program) -> Result<ExecOutcome, String> {
    if program.is_store || program.source.eq_ignore_ascii_case("Microsoft Store") {
        if program.package_full_name.is_empty() {
            return Err("The Microsoft Store package identifier is missing.".into());
        }
        let script = format!(
            "$ErrorActionPreference='Stop'; Remove-AppxPackage -Package '{}' -ErrorAction Stop",
            ps_quote(&program.package_full_name)
        );
        let (code, _, stderr) = run_powershell(&script, 180000)?;
        if code != 0 {
            return Err(format!(
                "Remove-AppxPackage failed: {}",
                stderr.trim().chars().take(400).collect::<String>()
            ));
        }
        return Ok(ExecOutcome::Exit(code));
    }
    if program.source.eq_ignore_ascii_case("Steam") {
        winapi::shell_open(&program.uninstall, None)?;
        if wait_for_removal(program, Duration::from_secs(180)) {
            return Ok(ExecOutcome::Exit(0));
        }
        return Ok(ExecOutcome::Timeout);
    }
    if program.source.eq_ignore_ascii_case("Epic Games") {
        winapi::shell_open(&program.uninstall, None)?;
        if wait_for_removal(program, Duration::from_secs(180)) {
            return Ok(ExecOutcome::Exit(0));
        }
        return Ok(ExecOutcome::Timeout);
    }
    let quiet = program.quiet_uninstall.trim();
    let command = if !quiet.is_empty() {
        quiet.to_string()
    } else {
        program.uninstall.trim().to_string()
    };
    if command.is_empty() {
        return Err("This application has no registered uninstall command.".into());
    }
    let lower = command.to_lowercase();
    let guid = extract_msi_guid(&command);
    if lower.contains("msiexec") && guid.is_some() {
        let guid = guid.unwrap();
        let child = Command::new("msiexec.exe")
            .args(["/x", &guid, "/qn", "/norestart"])
            .creation_flags(CREATE_NO_WINDOW)
            .spawn()
            .map_err(|e| format!("Could not start msiexec: {}", e))?;
        return Ok(ExecOutcome::Exit(wait_child(child, Duration::from_secs(900))?));
    }
    let child = Command::new("cmd.exe")
        .args(["/C", &command])
        .creation_flags(CREATE_NO_WINDOW)
        .stdin(std::process::Stdio::null())
        .spawn()
        .map_err(|e| format!("Could not start the uninstaller: {}", e))?;
    Ok(ExecOutcome::Exit(wait_child(child, Duration::from_secs(900))?))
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
    let generic = [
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
    ];
    out.into_iter().filter(|v| !generic.contains(&normalize_token(v).as_str())).collect()
}

fn path_is_safe_leftover(path: &Path) -> bool {
    let s = path.to_string_lossy();
    if s.trim().len() <= 3 {
        return false;
    }
    let lower = s.to_ascii_lowercase();
    let app_dir = crate::util::app_data_dir().to_string_lossy().to_ascii_lowercase();
    if lower == app_dir || lower.starts_with(&format!("{}\\", app_dir)) {
        return false;
    }
    if is_protected_root(&s) || is_protected_or_ancestor(&s) {
        return false;
    }
    true
}

/// Finds registry keys and files that an application left behind.
pub fn scan_leftovers_inner(program: &Program) -> LeftoverScan {
    let mut items: Vec<LeftoverItem> = Vec::new();
    let mut seen: std::collections::HashSet<String> = std::collections::HashSet::new();
    let mut seen_reg: std::collections::HashSet<String> = std::collections::HashSet::new();

    let mut add_reg = |key_path: &str, label: &str, detail: &str| {
        let lower = key_path.to_ascii_lowercase();
        if !seen_reg.insert(lower) {
            return;
        }
        let idx = items.len();
        items.push(LeftoverItem {
            id: format!("r{:x}", fnv1a(&key_path.to_ascii_lowercase()) ^ (idx as u64)),
            kind: "registry".into(),
            path: key_path.to_string(),
            label: label.to_string(),
            size_bytes: 0,
            detail: detail.to_string(),
        });
    };
    // 1. Residual uninstall registration.
    if !program.registry_key.is_empty() && reg_key_exists(&program.registry_key) {
        add_reg(&program.registry_key, "Leftover uninstall registration", "Registry key");
    }

    // 2. Per-user / machine software keys that carry the exact application name.
    let variants = name_variants(&program.name);
    let publisher_variants = name_variants(&program.publisher);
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
                if reg_key_exists(&full) {
                    add_reg(&full, "Leftover application settings", "Registry key");
                }
            }
        }
        for publisher in &publisher_variants {
            for root in ["HKCU", "HKLM"] {
                let full = format!(r"{}\Software\{}\{}", root, publisher, variant);
                if reg_key_exists(&full) {
                    add_reg(&full, "Leftover application settings", "Registry key");
                }
                if root == "HKLM" {
                    let wow = format!(r"HKLM\Software\WOW6432Node\{}\{}", publisher, variant);
                    if reg_key_exists(&wow) {
                        add_reg(&wow, "Leftover application settings", "Registry key");
                    }
                }
            }
        }
    }

    drop(add_reg);

    let mut add_path = |path: &Path, kind: &str, label: &str, detail: &str| {
        if !path.exists() || !path_is_safe_leftover(path) {
            return;
        }
        let path_str = path.to_string_lossy().to_string();
        let lower = path_str.to_ascii_lowercase();
        if !seen.insert(lower) {
            return;
        }
        let size = if path.is_dir() { dir_size(path).0 } else { fs::metadata(path).map(|m| m.len()).unwrap_or(0) };
        let idx = items.len();
        items.push(LeftoverItem {
            id: format!("f{:x}", fnv1a(&path_str.to_ascii_lowercase()) ^ (idx as u64)),
            kind: kind.to_string(),
            path: path_str,
            label: label.to_string(),
            size_bytes: size,
            detail: detail.to_string(),
        });
    };

    // 3. Installation folder remnants.
    if !program.location.is_empty() {
        let loc = Path::new(&program.location);
        if loc.exists() {
            if loc.is_dir() {
                add_path(loc, "folder", "Remaining installation files", "Folder");
            } else {
                add_path(loc, "file", "Remaining installation file", "File");
            }
        }
    }

    // 4. Application data folders named after the application.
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
                    add_path(&candidate, "folder", label, "Application data folder");
                }
            }
        }
    }
    if let Some(local) = std::env::var_os("LOCALAPPDATA") {
        for variant in &variants {
            let candidate = PathBuf::from(&local).join("Programs").join(variant);
            if candidate.exists() {
                add_path(&candidate, "folder", "Installed per-user application files", "Application folder");
            }
        }
        if !program.package_family.is_empty() {
            let candidate = PathBuf::from(&local).join("Packages").join(&program.package_family);
            if candidate.exists() {
                add_path(&candidate, "folder", "Store application data", "Package data folder");
            }
        }
    }

    // 5. Start menu and desktop shortcuts that belong to the application.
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
                let normalized_stem = normalize_token(&stem);
                let matches = match_tokens.iter().any(|token| {
                    normalized_stem == *token
                        || (normalized_stem.len() >= token.len() && normalized_stem.contains(token))
                });
                if matches {
                    let name = path
                        .file_name()
                        .map(|n| n.to_string_lossy().to_string())
                        .unwrap_or_default();
                    add_path(path, "file", "Leftover shortcut", &name);
                }
            }
        }
    }

    let total = items.iter().map(|i| i.size_bytes).sum();
    LeftoverScan {
        items,
        total_bytes: total,
        scanned_at: now_iso(),
    }
}

pub fn run_uninstall_inner(state: &AppState, program: &Program) -> UninstallOutcome {
    let operation_id = state.next_operation_id();
    let size_before = size_before_removal(program);
    let icon_before = capture_program_icon(program);
    let exec = execute_uninstall(program);
    let mut attempts = 1u32;
    let mut exit_code: Option<i32> = None;
    let mut message = String::new();
    let mut verified = false;
    match exec {
        Ok(ExecOutcome::Exit(code)) => {
            exit_code = Some(code);
            if !verify_removed(program).0 {
                attempts = 2;
                verified = wait_for_removal(program, Duration::from_secs(10));
            } else {
                verified = true;
            }
            if verified {
                let (_, reason) = verify_removed(program);
                message = reason;
            } else {
                let (_, reason) = verify_removed(program);
                message = format!(
                    "The uninstaller exited with code {} but {}. Finish any remaining prompts or close the application, then re-check.",
                    code,
                    reason.to_lowercase()
                );
            }
        }
        Ok(ExecOutcome::Timeout) => {
            attempts = 2;
            verified = verify_removed(program).0;
            message = if verified {
                "The application was removed.".into()
            } else {
                "The uninstall was started, but it has not finished yet. Complete the uninstall in its launcher, then re-check.".into()
            };
        }
        Err(error) => {
            message = error;
        }
    }
    let leftovers = if verified {
        scan_leftovers_inner(program)
    } else {
        LeftoverScan {
            items: Vec::new(),
            total_bytes: 0,
            scanned_at: now_iso(),
        }
    };
    let history_recorded = if verified {
        record_removal(program, &operation_id, size_before, &message, icon_before)
    } else {
        false
    };
    UninstallOutcome {
        operation_id,
        program_id: program.id.clone(),
        name: program.name.clone(),
        status: if verified {
            "verified".into()
        } else if message.contains("no registered uninstall") || message.contains("identifier is missing") {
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
            format!("{}, Close the application or finish its uninstaller, then re-check.", reason)
        },
        exit_code: None,
        size_bytes: size_before,
        history_recorded,
        leftovers,
        attempts: 1,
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
    let mut results = Vec::new();
    for process in processes {
        let script = format!(
            "Stop-Process -Id {} -Force -ErrorAction Stop",
            process.id
        );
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
            Err(e) => results.push(ActionResult {
                path: display,
                success: false,
                error: Some(e),
                freed_bytes: 0,
            }),
        }
    }
    results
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
            let path = item.path.trim();
            if !path.to_ascii_uppercase().starts_with("HKLM\\")
                && !path.to_ascii_uppercase().starts_with("HKCU\\")
            {
                results.push(ActionResult {
                    path: item.path.clone(),
                    success: false,
                    error: Some("Unsupported registry path.".into()),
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
