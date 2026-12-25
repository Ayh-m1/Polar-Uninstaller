//! Launcher-managed game discovery and read-only evidence probes for the
//! launchers beyond Steam and Epic Games: Ubisoft Connect, EA app, Battle.net,
//! Rockstar Games Launcher, GOG Galaxy and Riot Client.
//!
//! The logic mirrors the WPF edition's launcher services
//! (`LauncherInventoryService`, `LauncherMetadataDiscovery`, `EaGameDiscovery`
//! and `RiotGameService`): every game identity comes from an official launcher
//! registration, manifest, metadata file or a validated install directory.

use std::collections::{BTreeSet, HashMap, HashSet, VecDeque};
use std::fs;
use std::os::windows::fs::MetadataExt;
use std::path::{Path, PathBuf};

use serde_json::Value;
use winreg::enums::{
    HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_READ, KEY_WOW64_32KEY, KEY_WOW64_64KEY,
};
use winreg::RegKey;

use crate::models::Program;
use crate::util::{expand_env, fnv1a};

const FILE_ATTRIBUTE_REPARSE_POINT: u32 = 0x400;
const MAX_PROTOBUF_BYTES: usize = 32 * 1024 * 1024;

// ---------------------------------------------------------------------------
// Registry helpers
// ---------------------------------------------------------------------------

fn views() -> [(RegKey, &'static str, u32); 4] {
    [
        (
            RegKey::predef(HKEY_CURRENT_USER),
            "HKCU",
            KEY_READ | KEY_WOW64_64KEY,
        ),
        (
            RegKey::predef(HKEY_CURRENT_USER),
            "HKCU",
            KEY_READ | KEY_WOW64_32KEY,
        ),
        (
            RegKey::predef(HKEY_LOCAL_MACHINE),
            "HKLM",
            KEY_READ | KEY_WOW64_64KEY,
        ),
        (
            RegKey::predef(HKEY_LOCAL_MACHINE),
            "HKLM",
            KEY_READ | KEY_WOW64_32KEY,
        ),
    ]
}

fn reg_string(key: &RegKey, name: &str) -> String {
    key.get_value::<String, _>(name)
        .map(|value| value.trim().to_string())
        .unwrap_or_default()
}

fn reg_size_kb(key: &RegKey, name: &str) -> Option<u64> {
    if let Ok(value) = key.get_value::<u32, _>(name) {
        if value > 0 {
            return Some(value as u64);
        }
    }
    if let Ok(value) = key.get_value::<u64, _>(name) {
        if value > 0 {
            return Some(value);
        }
    }
    if let Ok(value) = key.get_value::<String, _>(name) {
        if let Ok(parsed) = value.trim().parse::<i64>() {
            if parsed > 0 {
                return Some(parsed as u64);
            }
        }
    }
    None
}

fn reg_subkey_exists_any_view(subkey: &str) -> bool {
    for (root, _, flags) in views() {
        match root.open_subkey_with_flags(subkey, flags) {
            Ok(_) => return true,
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => continue,
            // An unreadable key is reported as present so verification never
            // mistakes a permission error for a completed removal.
            Err(_) => return true,
        }
    }
    false
}

// ---------------------------------------------------------------------------
// Generic path / token helpers
// ---------------------------------------------------------------------------

fn is_fully_qualified_path(value: &str) -> bool {
    let bytes = value.as_bytes();
    bytes.len() >= 3 && bytes[0].is_ascii_alphabetic() && bytes[1] == b':' && bytes[2] == b'\\'
}

/// Expands environment variables, normalizes separators and resolves `.`/`..`
/// lexically. Returns an empty string for relative, malformed or escaping
/// paths.
pub(crate) fn normalize_full_path(value: &str) -> String {
    let trimmed = value.trim().trim_matches('"');
    if trimmed.is_empty() || trimmed.contains(['\0', '\r', '\n']) {
        return String::new();
    }
    let expanded = expand_env(trimmed).replace('/', "\\");
    let expanded = expanded.trim().trim_matches('"');
    if expanded.is_empty() || expanded.contains(['\0', '\r', '\n']) {
        return String::new();
    }
    let (prefix, rest) = if is_fully_qualified_path(expanded) {
        (expanded[..3].to_string(), &expanded[3..])
    } else if let Some(unc) = expanded.strip_prefix("\\\\") {
        let mut parts = unc.splitn(3, '\\');
        let server = parts.next().unwrap_or("").trim();
        let share = parts.next().unwrap_or("").trim();
        if server.is_empty() || share.is_empty() {
            return String::new();
        }
        (
            format!("\\\\{}\\{}", server, share),
            parts.next().unwrap_or(""),
        )
    } else {
        return String::new();
    };
    let mut parts: Vec<&str> = Vec::new();
    for part in rest.split('\\') {
        match part {
            "" | "." => continue,
            ".." => {
                if parts.pop().is_none() {
                    return String::new();
                }
            }
            other => parts.push(other),
        }
    }
    if parts.is_empty() {
        if prefix.ends_with(':') {
            format!("{}\\", prefix)
        } else {
            prefix
        }
    } else if prefix.ends_with('\\') {
        format!("{}{}", prefix, parts.join("\\"))
    } else {
        format!("{}\\{}", prefix, parts.join("\\"))
    }
}

fn path_key(value: &str) -> String {
    normalize_full_path(value).to_ascii_lowercase()
}

fn equal_path(a: &str, b: &str) -> bool {
    let first = path_key(a);
    !first.is_empty() && first == path_key(b)
}

fn within_path(child: &str, root: &str) -> bool {
    let child_key = path_key(child);
    let root_key = path_key(root);
    if child_key.is_empty() || root_key.is_empty() {
        return false;
    }
    if child_key == root_key {
        return true;
    }
    let root_trimmed = root_key.trim_end_matches('\\');
    child_key.starts_with(&format!("{}\\", root_trimmed))
}

fn has_reparse_point(path: &Path) -> bool {
    let mut current = Some(path);
    while let Some(part) = current {
        if let Ok(meta) = fs::symlink_metadata(part) {
            if meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0 {
                return true;
            }
        }
        current = part.parent();
    }
    false
}

fn env_path(name: &str) -> String {
    std::env::var(name).unwrap_or_default()
}

fn join_env(var: &str, rest: &str) -> PathBuf {
    PathBuf::from(env_path(var)).join(rest)
}

/// Launcher identity tokens (product UIDs, Ubisoft IDs, Rockstar names) come
/// from registry keys, so only plain single-component names are accepted.
pub(crate) fn safe_token(value: &str) -> bool {
    let value = value.trim();
    !value.is_empty()
        && value.len() <= 128
        && value != "."
        && value != ".."
        && !value.contains("..")
        && value
            .chars()
            .all(|c| c.is_ascii_alphanumeric() || matches!(c, '-' | '_' | '.'))
}

fn program_id(prefix: &str, identifier: &str, location: &str) -> String {
    format!(
        "{:016x}",
        fnv1a(&format!(
            "{}|{}|{}",
            prefix,
            identifier,
            location.to_ascii_lowercase()
        ))
    )
}

fn folder_name(path: &str) -> String {
    Path::new(path.trim_end_matches(['\\', '/']))
        .file_name()
        .map(|name| name.to_string_lossy().to_string())
        .unwrap_or_default()
}

/// Strips an icon index (`",0"` / `,0`), expands the path and optionally
/// resolves it relative to the installation folder.
fn icon_path_from(raw: &str, location: &str) -> String {
    let mut text = raw.trim().to_string();
    if text.is_empty() {
        return String::new();
    }
    if let Some(idx) = text.rfind(',') {
        let tail = text[idx + 1..].trim().trim_matches('"');
        if !tail.is_empty() && tail.chars().all(|c| c.is_ascii_digit() || c == '-') {
            text = text[..idx].trim().trim_matches('"').to_string();
        }
    }
    let text = text.trim().trim_matches('"');
    if text.is_empty() {
        return String::new();
    }
    let expanded = expand_env(text).replace('/', "\\");
    let candidate = if is_fully_qualified_path(&expanded) || expanded.starts_with("\\\\") {
        normalize_full_path(&expanded)
    } else if !location.is_empty() {
        normalize_full_path(&format!(
            "{}\\{}",
            location.trim_end_matches('\\'),
            expanded.trim_start_matches('\\')
        ))
    } else {
        String::new()
    };
    if !candidate.is_empty() && Path::new(&candidate).is_file() {
        candidate
    } else {
        String::new()
    }
}

fn push_icon(candidates: &mut Vec<String>, value: &str) {
    let trimmed = value.trim();
    if !trimmed.is_empty() && !candidates.iter().any(|existing| existing.eq_ignore_ascii_case(trimmed)) {
        candidates.push(trimmed.to_string());
    }
}

fn executable_from_reference(input: &str) -> String {
    let expanded = expand_env(input.trim());
    let text = expanded.trim();
    if text.is_empty() {
        return String::new();
    }
    if let Some(rest) = text.strip_prefix('"') {
        if let Some(end) = rest.find('"') {
            return rest[..end].to_string();
        }
        return rest.to_string();
    }
    let lower = text.to_ascii_lowercase();
    if let Some(index) = lower.find(".exe") {
        return text[..index + 4].trim().to_string();
    }
    match text.find(char::is_whitespace) {
        Some(index) => text[..index].to_string(),
        None => text.to_string(),
    }
}

fn command_has_executable(command: &str) -> bool {
    if command.trim().is_empty() || command.contains(['\r', '\n', '\0']) {
        return false;
    }
    let exe = executable_from_reference(command);
    exe.to_ascii_lowercase().ends_with(".exe")
}

/// Bounded, read-only payload check: a real installed game has at least one
/// executable other than its own uninstaller/crash handler. Reparse points are
/// never followed and shared redistributable folders are skipped.
pub(crate) fn has_payload(root: &str) -> bool {
    let full = normalize_full_path(root);
    if full.is_empty() || !Path::new(&full).is_dir() || has_reparse_point(Path::new(&full)) {
        return false;
    }
    let mut queue = VecDeque::new();
    queue.push_back((PathBuf::from(&full), 0usize));
    let mut visited = 0usize;
    while let Some((directory, depth)) = queue.pop_front() {
        if visited >= 256 {
            break;
        }
        visited += 1;
        let Ok(entries) = fs::read_dir(&directory) else {
            continue;
        };
        for entry in entries.flatten() {
            let path = entry.path();
            let Ok(meta) = fs::symlink_metadata(&path) else {
                continue;
            };
            if meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0 {
                continue;
            }
            if meta.is_dir() {
                if depth < 3 && queue.len() < 256 {
                    let name = entry.file_name().to_string_lossy().to_ascii_lowercase();
                    if !matches!(
                        name.as_str(),
                        ".egstore" | "__installer" | "_commonredist" | "redist"
                    ) {
                        queue.push_back((path, depth + 1));
                    }
                }
            } else if meta.is_file() {
                let lower = entry.file_name().to_string_lossy().to_ascii_lowercase();
                if lower.ends_with(".exe")
                    && !lower.starts_with("unins")
                    && !lower.contains("crash")
                {
                    return true;
                }
            }
        }
    }
    false
}

// ---------------------------------------------------------------------------
// Ubisoft Connect
// ---------------------------------------------------------------------------

pub(crate) fn scan_ubisoft() -> Vec<Program> {
    let mut out = Vec::new();
    let mut seen = HashSet::new();
    for (root, _, flags) in views() {
        let Ok(installs) = root.open_subkey_with_flags(r"SOFTWARE\Ubisoft\Launcher\Installs", flags)
        else {
            continue;
        };
        for id in installs.enum_keys().flatten() {
            if !safe_token(&id) || seen.contains(&id.to_ascii_lowercase()) {
                continue;
            }
            let Ok(game) = installs.open_subkey_with_flags(&id, flags) else {
                continue;
            };
            let mut location = String::new();
            for value in [
                "InstallDir",
                "InstallPath",
                "InstallLocation",
                "InstallFolder",
                "Path",
            ] {
                let candidate = normalize_full_path(&reg_string(&game, value));
                if !candidate.is_empty() {
                    location = candidate;
                    break;
                }
            }
            if location.is_empty() || !has_payload(&location) {
                continue;
            }
            let raw_name = reg_string(&game, "DisplayName");
            let name = if raw_name.is_empty() {
                folder_name(&location)
            } else {
                raw_name
            };
            if name.is_empty() {
                continue;
            }
            let raw_icon = reg_string(&game, "DisplayIcon");
            let icon = icon_path_from(&raw_icon, &location);
            let mut program = Program::empty(&name);
            program.publisher = "Ubisoft".into();
            program.location = location.clone();
            program.icon_path = icon.clone();
            let mut icons = Vec::new();
            push_icon(&mut icons, &raw_icon);
            push_icon(&mut icons, &icon);
            program.icon_candidates = icons;
            program.source = "Ubisoft".into();
            program.identifier = format!("ubisoft:{}", id);
            program.app_id = id.clone();
            program.is_game = true;
            program.is_launcher_game = true;
            program.id = program_id("ubisoft", &id, &location);
            seen.insert(id.to_ascii_lowercase());
            out.push(program);
        }
    }
    out
}

pub(crate) fn ubisoft_install_present(id: &str) -> bool {
    if !safe_token(id) {
        return false;
    }
    reg_subkey_exists_any_view(&format!(r"SOFTWARE\Ubisoft\Launcher\Installs\{}", id))
}

fn ubisoft_locations() -> Vec<(String, String)> {
    let mut pairs = Vec::new();
    for (root, _, flags) in views() {
        let Ok(installs) = root.open_subkey_with_flags(r"SOFTWARE\Ubisoft\Launcher\Installs", flags)
        else {
            continue;
        };
        for id in installs.enum_keys().flatten() {
            if !safe_token(&id) {
                continue;
            }
            let Ok(game) = installs.open_subkey_with_flags(&id, flags) else {
                continue;
            };
            for value in [
                "InstallDir",
                "InstallPath",
                "InstallLocation",
                "InstallFolder",
                "Path",
            ] {
                let raw = reg_string(&game, value);
                if raw.is_empty() {
                    continue;
                }
                if !pairs
                    .iter()
                    .any(|(existing, _): &(String, String)| existing.eq_ignore_ascii_case(&id))
                {
                    pairs.push((id.clone(), raw));
                }
                break;
            }
        }
    }
    pairs
}

pub(crate) fn ubisoft_id_at_location(location: &str) -> String {
    if normalize_full_path(location).is_empty() {
        return String::new();
    }
    ubisoft_locations()
        .into_iter()
        .find(|(_, raw)| equal_path(raw, location))
        .map(|(id, _)| id)
        .unwrap_or_default()
}

// ---------------------------------------------------------------------------
// Rockstar Games Launcher
// ---------------------------------------------------------------------------

fn rockstar_location(key: &RegKey) -> String {
    for value in [
        "InstallFolder",
        "Install Folder",
        "InstallFolderX64",
        "InstallLocation",
        "InstallPath",
        "Path",
    ] {
        let candidate = normalize_full_path(&reg_string(key, value));
        if !candidate.is_empty() {
            return candidate;
        }
    }
    String::new()
}

pub(crate) fn scan_rockstar() -> Vec<Program> {
    let mut out = Vec::new();
    let mut seen = HashSet::new();
    for (root, _, flags) in views() {
        let Ok(rockstar) = root.open_subkey_with_flags(r"SOFTWARE\Rockstar Games", flags) else {
            continue;
        };
        for name in rockstar.enum_keys().flatten() {
            let lower = name.to_ascii_lowercase();
            if lower.contains("launcher") || lower.contains("social club") {
                continue;
            }
            if !safe_token(&name) || seen.contains(&lower) {
                continue;
            }
            let Ok(game) = rockstar.open_subkey_with_flags(&name, flags) else {
                continue;
            };
            let location = rockstar_location(&game);
            if location.is_empty() || !has_payload(&location) {
                continue;
            }
            let mut raw_icon = reg_string(&game, "DisplayIcon");
            if raw_icon.is_empty() {
                raw_icon = reg_string(&game, "ExePath");
            }
            if raw_icon.is_empty() {
                raw_icon = reg_string(&game, "Executable");
            }
            let icon = icon_path_from(&raw_icon, &location);
            let mut program = Program::empty(&name);
            program.publisher = "Rockstar Games".into();
            program.location = location.clone();
            program.icon_path = icon.clone();
            let mut icons = Vec::new();
            push_icon(&mut icons, &raw_icon);
            push_icon(&mut icons, &icon);
            program.icon_candidates = icons;
            program.source = "Rockstar Games".into();
            program.identifier = format!("rockstar:{}", name);
            program.app_id = name.clone();
            program.is_game = true;
            program.is_launcher_game = true;
            program.id = program_id("rockstar", &name, &location);
            seen.insert(lower);
            out.push(program);
        }
    }
    out
}

pub(crate) fn rockstar_install_present(name: &str) -> bool {
    if !safe_token(name) {
        return false;
    }
    reg_subkey_exists_any_view(&format!(r"SOFTWARE\Rockstar Games\{}", name))
}

pub(crate) fn rockstar_name_at_location(location: &str) -> String {
    if normalize_full_path(location).is_empty() {
        return String::new();
    }
    for (root, _, flags) in views() {
        let Ok(rockstar) = root.open_subkey_with_flags(r"SOFTWARE\Rockstar Games", flags) else {
            continue;
        };
        for name in rockstar.enum_keys().flatten() {
            let lower = name.to_ascii_lowercase();
            if !safe_token(&name)
                || lower.contains("launcher")
                || lower.contains("social club")
            {
                continue;
            }
            let Ok(game) = rockstar.open_subkey_with_flags(&name, flags) else {
                continue;
            };
            let raw = rockstar_location(&game);
            if !raw.is_empty() && equal_path(&raw, location) {
                return name;
            }
        }
    }
    String::new()
}

// ---------------------------------------------------------------------------
// GOG Galaxy
// ---------------------------------------------------------------------------

fn gog_info_file_id(path: &Path) -> Option<(String, Option<String>)> {
    let name = path.file_name()?.to_string_lossy().to_string();
    let lower_name = name.to_ascii_lowercase();
    if !lower_name.starts_with("goggame-") || !lower_name.ends_with(".info") {
        return None;
    }
    if has_reparse_point(path) {
        return None;
    }
    let meta = fs::symlink_metadata(path).ok()?;
    if !meta.is_file() || meta.len() > 2 * 1024 * 1024 {
        return None;
    }
    let raw = fs::read_to_string(path).ok()?;
    let value: Value = serde_json::from_str(&raw).ok()?;
    let object = value.as_object()?;
    let id = match object.get("gameId") {
        Some(Value::String(text)) => text.trim().to_string(),
        Some(Value::Number(number)) => number
            .as_u64()
            .map(|n| n.to_string())
            .unwrap_or_else(|| number.to_string()),
        _ => String::new(),
    };
    if id.is_empty() || !id.chars().all(|c| c.is_ascii_digit()) {
        return None;
    }
    if name.to_ascii_lowercase() != format!("goggame-{}.info", id.to_ascii_lowercase()) {
        return None;
    }
    let title = object
        .get("name")
        .and_then(|v| v.as_str())
        .map(|s| s.trim().to_string())
        .filter(|s| !s.is_empty());
    Some((id, title))
}

/// Reads the single verified GOG game identity from the game's own top-level
/// `goggame-<id>.info` metadata next to its payload.
pub(crate) fn gog_info_id(location: &str) -> String {
    let full = normalize_full_path(location);
    if full.is_empty() || !Path::new(&full).is_dir() || has_reparse_point(Path::new(&full)) {
        return String::new();
    }
    let Ok(entries) = fs::read_dir(&full) else {
        return String::new();
    };
    let mut ids = HashSet::new();
    for entry in entries.flatten() {
        if let Some((id, _)) = gog_info_file_id(&entry.path()) {
            ids.insert(id);
        }
    }
    if ids.len() == 1 {
        ids.into_iter().next().unwrap_or_default()
    } else {
        String::new()
    }
}

fn gog_info_title(location: &str, id: &str) -> Option<String> {
    let path = Path::new(location).join(format!("goggame-{}.info", id));
    let (parsed_id, title) = gog_info_file_id(&path)?;
    if parsed_id == id {
        title
    } else {
        None
    }
}

pub(crate) fn gog_install_present(id: &str) -> bool {
    if id.is_empty() || !id.chars().all(|c| c.is_ascii_digit()) {
        return false;
    }
    reg_subkey_exists_any_view(&format!(r"SOFTWARE\GOG.com\Games\{}", id))
}

fn gog_registry_games() -> Vec<Program> {
    let mut out = Vec::new();
    let mut seen = HashSet::new();
    for (root, _, flags) in views() {
        let Ok(games) = root.open_subkey_with_flags(r"SOFTWARE\GOG.com\Games", flags) else {
            continue;
        };
        for id in games.enum_keys().flatten() {
            if id.is_empty() || !id.chars().all(|c| c.is_ascii_digit()) {
                continue;
            }
            let Ok(key) = games.open_subkey_with_flags(&id, flags) else {
                continue;
            };
            let location = normalize_full_path(&reg_string(&key, "path"));
            if location.is_empty() || !has_payload(&location) {
                continue;
            }
            if !seen.insert(format!("{}|{}", id, location.to_ascii_lowercase())) {
                continue;
            }
            let raw_name = reg_string(&key, "gameName");
            let name = if raw_name.is_empty() {
                folder_name(&location)
            } else {
                raw_name
            };
            if name.is_empty() {
                continue;
            }
            let raw_icon = reg_string(&key, "exe");
            let icon = icon_path_from(&raw_icon, &location);
            let mut program = Program::empty(&name);
            program.publisher = "GOG.com".into();
            program.version = reg_string(&key, "buildId");
            program.location = location.clone();
            program.icon_path = icon.clone();
            let mut icons = Vec::new();
            push_icon(&mut icons, &raw_icon);
            push_icon(&mut icons, &icon);
            program.icon_candidates = icons;
            program.source = "GOG".into();
            program.identifier = format!("gog:{}", id);
            program.app_id = id.clone();
            program.is_game = true;
            program.is_launcher_game = true;
            program.id = program_id("gog", &id, &location);
            out.push(program);
        }
    }
    out
}

fn gog_directory_games() -> Vec<Program> {
    let mut out = Vec::new();
    let mut roots: Vec<PathBuf> = Vec::new();
    for var in ["ProgramFiles", "ProgramFiles(x86)"] {
        let base = env_path(var);
        if base.is_empty() {
            continue;
        }
        for rel in [r"GOG Galaxy\Games", r"GOG Games"] {
            let parent = PathBuf::from(&base).join(rel);
            if parent.is_dir() {
                roots.push(parent);
            }
        }
    }
    for parent in roots {
        let Ok(entries) = fs::read_dir(&parent) else {
            continue;
        };
        for entry in entries.flatten().take(2048) {
            let directory = entry.path();
            if !directory.is_dir() {
                continue;
            }
            let location = normalize_full_path(&directory.to_string_lossy());
            if location.is_empty() || has_reparse_point(Path::new(&location)) || !has_payload(&location)
            {
                continue;
            }
            let id = gog_info_id(&location);
            if id.is_empty() {
                continue;
            }
            let name = gog_info_title(&location, &id).unwrap_or_else(|| folder_name(&location));
            if name.is_empty() {
                continue;
            }
            let mut program = Program::empty(&name);
            program.publisher = "GOG.com".into();
            program.location = location.clone();
            program.source = "GOG".into();
            program.identifier = format!("gog:{}", id);
            program.app_id = id.clone();
            program.is_game = true;
            program.is_launcher_game = true;
            program.id = program_id("gog", &id, &location);
            out.push(program);
        }
    }
    out
}

fn scan_gog() -> Vec<Program> {
    let mut out = gog_registry_games();
    out.extend(gog_directory_games());
    out
}

/// Last-resort GOG removal route: the game's own `unins000.exe` next to its
/// `unins000.dat` and the single `goggame-<id>.info` matching the verified
/// product ID, with no reparse point anywhere along the path.
pub(crate) fn gog_payload_uninstaller(program: &Program) -> Option<PathBuf> {
    let identifier = program.identifier.trim();
    let id = identifier
        .get(..4)
        .filter(|prefix| prefix.eq_ignore_ascii_case("gog:"))
        .map(|_| &identifier[4..])?;
    if id.is_empty() || !id.chars().all(|c| c.is_ascii_digit()) {
        return None;
    }
    let root = normalize_full_path(&program.location);
    if root.is_empty() || !Path::new(&root).is_dir() || has_reparse_point(Path::new(&root)) {
        return None;
    }
    let entries = fs::read_dir(&root).ok()?;
    let mut info_files = Vec::new();
    for entry in entries.flatten() {
        let name = entry.file_name().to_string_lossy().to_ascii_lowercase();
        if name.starts_with("goggame-") && name.ends_with(".info") {
            info_files.push(entry.path());
        }
    }
    if info_files.len() != 1 {
        return None;
    }
    let info = &info_files[0];
    if !info
        .file_name()
        .map(|n| n.to_string_lossy().eq_ignore_ascii_case(&format!("goggame-{}.info", id)))
        .unwrap_or(false)
    {
        return None;
    }
    let (parsed_id, _) = gog_info_file_id(info)?;
    if parsed_id != id {
        return None;
    }
    let root_path = Path::new(&root);
    let executable = root_path.join("unins000.exe");
    let data = root_path.join("unins000.dat");
    if !executable.is_file() || !data.is_file() {
        return None;
    }
    if has_reparse_point(&executable) || has_reparse_point(&data) {
        return None;
    }
    Some(executable)
}

// ---------------------------------------------------------------------------
// EA app
// ---------------------------------------------------------------------------

fn is_ea_shared_name(name: &str) -> bool {
    let lower = name.trim().to_ascii_lowercase();
    if matches!(lower.as_str(), "ea app" | "ea desktop" | "origin") {
        return true;
    }
    let compact: String = lower.chars().filter(|c| c.is_ascii_alphanumeric()).collect();
    compact.contains("anticheat")
        || compact.contains("redistributable")
        || compact.contains("runtime")
}

fn valid_ea_id(value: &str) -> bool {
    let value = value.trim();
    let bytes = value.as_bytes();
    bytes.len() >= 3
        && bytes.len() <= 200
        && bytes[0].is_ascii_alphanumeric()
        && bytes[1..]
            .iter()
            .all(|b| b.is_ascii_alphanumeric() || matches!(*b, b'.' | b'_' | b':' | b'-'))
}

fn decode_text_file(raw: &[u8]) -> String {
    if raw.starts_with(&[0xFF, 0xFE]) {
        let units: Vec<u16> = raw[2..]
            .chunks_exact(2)
            .map(|pair| u16::from_le_bytes([pair[0], pair[1]]))
            .collect();
        return String::from_utf16_lossy(&units);
    }
    if raw.starts_with(&[0xFE, 0xFF]) {
        let units: Vec<u16> = raw[2..]
            .chunks_exact(2)
            .map(|pair| u16::from_be_bytes([pair[0], pair[1]]))
            .collect();
        return String::from_utf16_lossy(&units);
    }
    let raw = raw.strip_prefix(&[0xEF, 0xBB, 0xBF]).unwrap_or(raw);
    String::from_utf8_lossy(raw).to_string()
}

fn ea_product_id_from_text(text: &str) -> String {
    let lower = text.to_ascii_lowercase();
    let mut ids: BTreeSet<String> = BTreeSet::new();
    for tag in ["gameid", "offerid", "contentid"] {
        let open = format!("<{}", tag);
        let close = format!("</{}", tag);
        let mut search = 0usize;
        while let Some(relative) = lower[search..].find(&open) {
            let start = search + relative;
            let after = start + open.len();
            let next = lower.as_bytes().get(after).copied().unwrap_or(b' ');
            if !(next == b'>' || next == b'/' || next.is_ascii_whitespace()) {
                search = after;
                continue;
            }
            let Some(gt_relative) = lower[after..].find('>') else {
                break;
            };
            let gt = after + gt_relative;
            if gt > 0 && lower.as_bytes()[gt - 1] == b'/' {
                search = gt + 1;
                continue;
            }
            let Some(close_relative) = lower[gt + 1..].find(&close) else {
                break;
            };
            let raw_value = &text[gt + 1..gt + 1 + close_relative];
            if !raw_value.contains('<') {
                let value = raw_value.trim();
                if valid_ea_id(value) {
                    ids.insert(value.to_string());
                }
            }
            search = gt + 1 + close_relative + close.len();
        }
    }
    ids.into_iter().next().unwrap_or_default()
}

/// Reads the game-specific product ID from an EA game's
/// `__Installer\installerdata.xml` without touching shared EA databases.
pub(crate) fn ea_product_id(location: &str) -> String {
    let root = normalize_full_path(location);
    if root.is_empty() {
        return String::new();
    }
    let file = Path::new(&root)
        .join("__Installer")
        .join("installerdata.xml");
    if !file.is_file() || has_reparse_point(&file) {
        return String::new();
    }
    let Ok(meta) = fs::metadata(&file) else {
        return String::new();
    };
    if meta.len() > 2 * 1024 * 1024 {
        return String::new();
    }
    let Ok(raw) = fs::read(&file) else {
        return String::new();
    };
    ea_product_id_from_text(&decode_text_file(&raw))
}

fn ea_location_and_product(
    registered: &str,
    icon: &str,
    command: &str,
) -> Option<(String, String)> {
    let mut starts: Vec<PathBuf> = Vec::new();
    let registered_full = normalize_full_path(registered);
    if !registered_full.is_empty() && Path::new(&registered_full).is_dir() {
        starts.push(PathBuf::from(&registered_full));
    }
    for reference in [icon, command] {
        let exe = executable_from_reference(reference);
        let exe_full = normalize_full_path(&exe);
        if !exe_full.is_empty() {
            if let Some(parent) = Path::new(&exe_full).parent() {
                if parent.is_dir() {
                    starts.push(parent.to_path_buf());
                }
            }
        }
    }
    for start in starts {
        let mut current = Some(start);
        for _ in 0..4 {
            let Some(directory) = current else {
                break;
            };
            let normalized = normalize_full_path(&directory.to_string_lossy());
            if !normalized.is_empty() && Path::new(&normalized).is_dir() {
                let product = ea_product_id(&normalized);
                if !product.is_empty() {
                    return Some((normalized, product));
                }
            }
            current = directory.parent().map(|parent| parent.to_path_buf());
        }
    }
    None
}

fn scan_ea() -> Vec<Program> {
    let mut out = Vec::new();
    let mut seen = HashSet::new();
    for (root, hive, flags) in views() {
        let Ok(uninstall) = root
            .open_subkey_with_flags(r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", flags)
        else {
            continue;
        };
        for key_name in uninstall.enum_keys().flatten() {
            let Ok(key) = uninstall.open_subkey_with_flags(&key_name, flags) else {
                continue;
            };
            let publisher = reg_string(&key, "Publisher");
            let publisher_lower = publisher.to_ascii_lowercase();
            if !publisher_lower.contains("electronic arts") && publisher_lower != "ea" {
                continue;
            }
            let name = reg_string(&key, "DisplayName");
            if name.is_empty() || is_ea_shared_name(&name) {
                continue;
            }
            let command = reg_string(&key, "UninstallString");
            if !command_has_executable(&command) {
                continue;
            }
            let raw_icon = reg_string(&key, "DisplayIcon");
            let registered = reg_string(&key, "InstallLocation");
            let registered = if registered.is_empty() {
                reg_string(&key, "InstallDir")
            } else {
                registered
            };
            let registered = if registered.is_empty() {
                reg_string(&key, "InstallPath")
            } else {
                registered
            };
            let Some((location, product)) = ea_location_and_product(&registered, &raw_icon, &command)
            else {
                continue;
            };
            if !seen.insert(format!("{}|{}", product, location.to_ascii_lowercase())) {
                continue;
            }
            let icon = icon_path_from(&raw_icon, &location);
            let mut icons = Vec::new();
            push_icon(&mut icons, &raw_icon);
            push_icon(&mut icons, &icon);
            let mut program = Program::empty(&name);
            program.publisher = publisher.clone();
            program.version = reg_string(&key, "DisplayVersion");
            program.location = location.clone();
            program.size_kb = reg_size_kb(&key, "EstimatedSize");
            program.size_bytes = program.size_kb.map(|kb| kb.saturating_mul(1024));
            program.icon_path = icon;
            program.icon_candidates = icons;
            program.uninstall = command;
            program.source = "EA".into();
            program.identifier = format!("ea:{}", product);
            program.app_id = product.clone();
            program.registry_key = format!(
                r"{}\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{}",
                hive, key_name
            );
            program.registry_subkey = key_name;
            program.is_game = true;
            program.is_launcher_game = true;
            program.id = program_id("ea", &product, &location);
            out.push(program);
        }
    }
    out
}

// ---------------------------------------------------------------------------
// Battle.net (Agent product.db protobuf)
// ---------------------------------------------------------------------------

struct ProtoField {
    number: u32,
    value: u64,
    bytes: Option<Vec<u8>>,
}

struct BattleNetProduct {
    uid: String,
    location: String,
    version: String,
    installed: bool,
}

fn parse_proto_fields(data: &[u8]) -> Result<Vec<ProtoField>, String> {
    fn varint(data: &[u8], offset: &mut usize) -> Result<u64, String> {
        let mut value = 0u64;
        let mut shift = 0u32;
        loop {
            if *offset >= data.len() {
                return Err("Truncated protobuf varint.".into());
            }
            let byte = data[*offset];
            *offset += 1;
            if shift == 63 && byte > 1 {
                return Err("Overflowing protobuf varint.".into());
            }
            value |= ((byte & 0x7f) as u64) << shift;
            if byte & 0x80 == 0 {
                return Ok(value);
            }
            shift += 7;
            if shift >= 70 {
                return Err("Invalid protobuf varint.".into());
            }
        }
    }
    let mut fields = Vec::new();
    let mut offset = 0usize;
    while offset < data.len() {
        let tag = varint(data, &mut offset)?;
        let raw_number = tag >> 3;
        if raw_number == 0 || raw_number > i32::MAX as u64 {
            return Err("Invalid protobuf field.".into());
        }
        let number = raw_number as u32;
        let wire = (tag & 7) as u8;
        if wire == 0 {
            let value = varint(data, &mut offset)?;
            fields.push(ProtoField {
                number,
                value,
                bytes: None,
            });
        } else {
            let length: usize = match wire {
                1 => 8,
                5 => 4,
                2 => {
                    let raw = varint(data, &mut offset)?;
                    usize::try_from(raw).map_err(|_| "Truncated protobuf field.".to_string())?
                }
                _ => return Err("Unsupported protobuf wire type.".into()),
            };
            if length > data.len().saturating_sub(offset) {
                return Err("Truncated protobuf field.".into());
            }
            if wire == 2 {
                fields.push(ProtoField {
                    number,
                    value: 0,
                    bytes: Some(data[offset..offset + length].to_vec()),
                });
            }
            offset += length;
        }
    }
    Ok(fields)
}

fn proto_bytes(fields: &[ProtoField], number: u32) -> &[u8] {
    fields
        .iter()
        .find(|field| field.number == number && field.bytes.is_some())
        .and_then(|field| field.bytes.as_deref())
        .unwrap_or(&[])
}

fn proto_string(fields: &[ProtoField], number: u32) -> Result<String, String> {
    match fields
        .iter()
        .find(|field| field.number == number && field.bytes.is_some())
    {
        None => Ok(String::new()),
        Some(field) => std::str::from_utf8(field.bytes.as_deref().unwrap_or(&[]))
            .map(|value| value.to_string())
            .map_err(|_| "Invalid UTF-8 in the Battle.net Agent database.".to_string()),
    }
}

fn read_battlenet_products(data: &[u8]) -> Result<Vec<BattleNetProduct>, String> {
    let top = parse_proto_fields(data)?;
    let mut products = Vec::new();
    for field in top
        .into_iter()
        .filter(|field| field.number == 1 && field.bytes.is_some())
    {
        let product = parse_proto_fields(field.bytes.as_deref().unwrap_or(&[]))?;
        let uid = proto_string(&product, 1)?;
        let code = proto_string(&product, 2)?;
        let settings = parse_proto_fields(proto_bytes(&product, 3))?;
        let location = proto_string(&settings, 1)?;
        let state = parse_proto_fields(proto_bytes(&product, 4))?;
        let base_state = parse_proto_fields(proto_bytes(&state, 1))?;
        let installed = base_state
            .iter()
            .any(|field| field.number == 1 && field.value == 1);
        let version = proto_string(&base_state, 7)?;
        if uid.is_empty() || code.is_empty() {
            continue;
        }
        let lower_code = code.to_ascii_lowercase();
        if matches!(lower_code.as_str(), "agent" | "bna" | "battle.net") {
            continue;
        }
        products.push(BattleNetProduct {
            uid,
            location,
            version,
            installed,
        });
    }
    Ok(products)
}

/// Conservative presence check used by removal verification: any Agent
/// product record naming this UID or installation path counts as present,
/// even when its installed-state flag was cleared.
pub(crate) fn battlenet_present_in(
    database: &Path,
    uid: &str,
    location: &str,
) -> Result<bool, String> {
    let meta = match fs::metadata(database) {
        Ok(meta) => meta,
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => return Ok(false),
        Err(error) => return Err(error.to_string()),
    };
    if meta.len() > MAX_PROTOBUF_BYTES as u64 {
        return Err("Battle.net Agent database exceeds the read limit.".into());
    }
    let data = fs::read(database).map_err(|error| error.to_string())?;
    let top = parse_proto_fields(&data)?;
    for field in top
        .into_iter()
        .filter(|field| field.number == 1 && field.bytes.is_some())
    {
        let product = parse_proto_fields(field.bytes.as_deref().unwrap_or(&[]))?;
        let product_uid = proto_string(&product, 1)?;
        let settings = parse_proto_fields(proto_bytes(&product, 3))?;
        let installed_at = proto_string(&settings, 1)?;
        if (!uid.is_empty() && product_uid.eq_ignore_ascii_case(uid))
            || (!location.trim().is_empty()
                && !installed_at.trim().is_empty()
                && equal_path(&installed_at, location))
        {
            return Ok(true);
        }
    }
    Ok(false)
}

fn battlenet_database_path() -> Option<PathBuf> {
    std::env::var_os("ProgramData")
        .map(|value| PathBuf::from(value).join(r"Battle.net\Agent\product.db"))
}

pub(crate) fn battlenet_present(uid: &str, location: &str) -> bool {
    let Some(database) = battlenet_database_path() else {
        return true;
    };
    // An unreadable or malformed Agent database fails closed.
    battlenet_present_in(&database, uid, location).unwrap_or(true)
}

fn scan_battlenet_in(database: &Path) -> Vec<Program> {
    let Ok(meta) = fs::metadata(database) else {
        return Vec::new();
    };
    if meta.len() > MAX_PROTOBUF_BYTES as u64 {
        return Vec::new();
    }
    let Ok(data) = fs::read(database) else {
        return Vec::new();
    };
    let Ok(products) = read_battlenet_products(&data) else {
        return Vec::new();
    };
    let mut out = Vec::new();
    let mut seen = HashSet::new();
    for product in products {
        if !product.installed || !safe_token(&product.uid) {
            continue;
        }
        let location = normalize_full_path(&product.location);
        if location.is_empty()
            || !Path::new(&location).is_dir()
            || has_reparse_point(Path::new(&location))
        {
            continue;
        }
        if !Path::new(&location).join(".build.info").is_file() || !has_payload(&location) {
            continue;
        }
        let name = folder_name(&location);
        if name.is_empty() || !seen.insert(product.uid.to_ascii_lowercase()) {
            continue;
        }
        let mut program = Program::empty(&name);
        program.publisher = "Blizzard Entertainment".into();
        program.version = product.version.trim().to_string();
        program.location = location.clone();
        program.source = "Battle.net".into();
        program.identifier = format!("battlenet:{}", product.uid);
        program.app_id = product.uid.clone();
        program.is_game = true;
        program.is_launcher_game = true;
        program.id = program_id("battlenet", &product.uid, &location);
        out.push(program);
    }
    out
}

fn scan_battlenet() -> Vec<Program> {
    match battlenet_database_path() {
        Some(database) => scan_battlenet_in(&database),
        None => Vec::new(),
    }
}

// ---------------------------------------------------------------------------
// Riot Games (Riot Client)
// ---------------------------------------------------------------------------

fn riot_installs_json_path() -> PathBuf {
    join_env("ProgramData", r"Riot Games\RiotClientInstalls.json")
}

fn riot_metadata_directory() -> PathBuf {
    join_env("ProgramData", r"Riot Games\Metadata")
}

fn normalize_riot_product(value: &str) -> String {
    crate::inventory::normalize_product(value)
}

/// Parses the verified `--uninstall-product=<product>` value from a registered
/// Riot uninstall command.
pub(crate) fn parse_riot_product_id(command: &str) -> String {
    if command.trim().is_empty() {
        return String::new();
    }
    let lower = command.to_ascii_lowercase();
    let needle = "--uninstall-product=";
    let Some(position) = lower.find(needle) else {
        return String::new();
    };
    let rest = &command[position + needle.len()..];
    let value = if let Some(after_quote) = rest.strip_prefix('"') {
        match after_quote.find('"') {
            Some(end) => &after_quote[..end],
            None => "",
        }
    } else {
        match rest.find(|c: char| c.is_whitespace() || c == '"') {
            Some(end) => &rest[..end],
            None => rest,
        }
    };
    normalize_riot_product(value.trim().trim_matches('"'))
}

fn is_riot_game_mode(product: &str) -> bool {
    normalize_riot_product(product) == "teamfighttactics"
}

fn display_name_for_riot(product: &str, path: &str) -> String {
    match normalize_riot_product(product).as_str() {
        "valorant" => return "VALORANT".into(),
        "leagueoflegends" => return "League of Legends".into(),
        "bacon" => return "Legends of Runeterra".into(),
        "lion" => return "2XKO".into(),
        "teamfighttactics" => return "Teamfight Tactics".into(),
        _ => {}
    }
    let mut folder = folder_name(&normalize_full_path(path));
    if folder.eq_ignore_ascii_case("live") {
        let normalized = normalize_full_path(path);
        if let Some(parent) = Path::new(&normalized).parent() {
            if let Some(name) = parent.file_name() {
                folder = name.to_string_lossy().to_string();
            }
        }
    }
    if folder.is_empty() {
        product.to_string()
    } else {
        folder
    }
}

fn riot_protected_component_name(name: &str, location: &str) -> bool {
    let normalized = normalize_riot_product(name);
    if matches!(normalized.as_str(), "riotclient" | "riotvanguard" | "vanguard") {
        return true;
    }
    let path = normalize_full_path(location);
    if path.is_empty() {
        return false;
    }
    let common = env_path("ProgramData");
    let local = env_path("LOCALAPPDATA");
    let program_files = env_path("ProgramFiles");
    if !common.is_empty() && within_path(&path, &format!("{}\\Riot Games", common)) {
        return true;
    }
    if !local.is_empty() && within_path(&path, &format!("{}\\Riot Games\\Riot Client", local)) {
        return true;
    }
    if !program_files.is_empty() && within_path(&path, &format!("{}\\Riot Vanguard", program_files))
    {
        return true;
    }
    if !path.to_ascii_lowercase().contains("riot") {
        return false;
    }
    if let Some(client) = riot_find_client_executable() {
        if let Some(directory) = client.parent() {
            if within_path(&path, &directory.to_string_lossy()) {
                return true;
            }
        }
    }
    false
}

fn riot_is_root(path: &str) -> bool {
    let full = normalize_full_path(path);
    if full.is_empty() {
        return false;
    }
    let path = Path::new(&full);
    if !path
        .file_name()
        .map(|name| name.to_string_lossy().eq_ignore_ascii_case("Riot Games"))
        .unwrap_or(false)
    {
        return false;
    }
    let Some(parent) = path.parent() else {
        return true;
    };
    let parent_text = parent.to_string_lossy().to_string();
    if parent_text.len() == 3 && parent_text.ends_with(":\\") {
        return true;
    }
    if parent.parent().is_none() {
        return true;
    }
    ["ProgramFiles", "ProgramFiles(x86)", "LOCALAPPDATA", "ProgramData"]
        .iter()
        .any(|var| equal_path(&parent_text, &env_path(var)))
}

fn find_riot_executable(
    root: &Path,
    target: Option<&str>,
    max_depth: usize,
    budget: usize,
) -> Option<PathBuf> {
    let mut pending = VecDeque::new();
    pending.push_back((root.to_path_buf(), 0usize));
    let mut examined = 0usize;
    while let Some((directory, depth)) = pending.pop_front() {
        if examined >= budget {
            break;
        }
        let Ok(entries) = fs::read_dir(&directory) else {
            continue;
        };
        let mut children = Vec::new();
        let mut files_in_directory = 0usize;
        for entry in entries.flatten() {
            if files_in_directory >= 64 {
                break;
            }
            let path = entry.path();
            let Ok(meta) = fs::symlink_metadata(&path) else {
                continue;
            };
            if meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0 {
                continue;
            }
            if meta.is_file() {
                let file_name = entry.file_name().to_string_lossy().to_string();
                let lower = file_name.to_ascii_lowercase();
                if !lower.ends_with(".exe") {
                    continue;
                }
                files_in_directory += 1;
                examined += 1;
                if examined > budget {
                    break;
                }
                match target {
                    Some(expected) if file_name.eq_ignore_ascii_case(expected) => return Some(path),
                    Some(_) => {}
                    None => {
                        if lower.contains("unins")
                            || lower == "riotclientservices.exe"
                            || lower == "update.exe"
                            || lower == "riotclientcrashhandler.exe"
                        {
                            continue;
                        }
                        return Some(path);
                    }
                }
            } else if meta.is_dir() && depth < max_depth && children.len() < 32 {
                children.push(path);
            }
        }
        for child in children {
            pending.push_back((child, depth + 1));
        }
    }
    None
}

fn riot_primary_executable(location: &Path, product: &str) -> Option<PathBuf> {
    let preferred: &[&str] = match normalize_riot_product(product).as_str() {
        "valorant" => &["VALORANT-Win64-Shipping.exe", "VALORANT.exe"],
        "leagueoflegends" => &["LeagueClient.exe", "League of Legends.exe"],
        "bacon" => &["LoR.exe", "Legends of Runeterra.exe"],
        _ => &[],
    };
    for name in preferred {
        if let Some(found) = find_riot_executable(location, Some(name), 5, 1200) {
            return Some(found);
        }
    }
    find_riot_executable(location, None, 3, 600)
}

fn riot_is_plausible_install(location: &str, product: &str) -> bool {
    let full = normalize_full_path(location);
    if full.is_empty()
        || !Path::new(&full).is_dir()
        || has_reparse_point(Path::new(&full))
    {
        return false;
    }
    if riot_protected_component_name("", &full) || riot_is_root(&full) {
        return false;
    }
    let normalized = normalize_riot_product(product);
    let preferred: &[&str] = match normalized.as_str() {
        "valorant" => &["VALORANT-Win64-Shipping.exe", "VALORANT.exe"],
        "leagueoflegends" => &["LeagueClient.exe", "League of Legends.exe"],
        "bacon" => &["LoR.exe", "Legends of Runeterra.exe"],
        _ => &[],
    };
    if !preferred.is_empty()
        && preferred
            .iter()
            .any(|name| find_riot_executable(Path::new(&full), Some(name), 5, 1200).is_some())
    {
        return true;
    }
    find_riot_executable(Path::new(&full), None, 3, 600).is_some()
}

fn riot_installs_json_client_paths(installs_json: &Path) -> Vec<PathBuf> {
    let mut out = Vec::new();
    let Ok(raw) = fs::read_to_string(installs_json) else {
        return out;
    };
    let Ok(value) = serde_json::from_str::<Value>(&raw) else {
        return out;
    };
    for key in ["rc_default", "rc_live"] {
        if let Some(path) = value.get(key).and_then(|entry| entry.as_str()) {
            let path = path.trim().replace('/', "\\");
            if !path.is_empty() {
                out.push(PathBuf::from(path));
            }
        }
    }
    out
}

fn riot_find_client_executable_with(installs_json: &Path) -> Option<PathBuf> {
    let mut candidates = riot_installs_json_client_paths(installs_json);
    for (root, _, flags) in views() {
        let Ok(uninstall) = root
            .open_subkey_with_flags(r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", flags)
        else {
            continue;
        };
        for key_name in uninstall.enum_keys().flatten() {
            let Ok(item) = uninstall.open_subkey_with_flags(&key_name, flags) else {
                continue;
            };
            let name = reg_string(&item, "DisplayName");
            if !name.to_ascii_lowercase().contains("riot client") {
                continue;
            }
            let location = reg_string(&item, "InstallLocation").replace('/', "\\");
            if !location.is_empty() {
                candidates.push(
                    PathBuf::from(location.trim_end_matches('\\'))
                        .join("RiotClientServices.exe"),
                );
            }
        }
    }
    if let Ok(local) = std::env::var("LOCALAPPDATA") {
        candidates.push(
            PathBuf::from(local).join(r"Riot Games\Riot Client\RiotClientServices.exe"),
        );
    }
    if let Ok(program_files_x86) = std::env::var("ProgramFiles(x86)") {
        candidates.push(
            PathBuf::from(program_files_x86)
                .join(r"Riot Games\Riot Client\RiotClientServices.exe"),
        );
    }
    if let Ok(program_files) = std::env::var("ProgramFiles") {
        candidates.push(
            PathBuf::from(program_files).join(r"Riot Games\Riot Client\RiotClientServices.exe"),
        );
    }
    if let Ok(system_drive) = std::env::var("SystemDrive") {
        if !system_drive.trim().is_empty() {
            candidates.push(
                PathBuf::from(format!("{}\\", system_drive.trim_end_matches('\\')))
                    .join(r"Riot Games\Riot Client\RiotClientServices.exe"),
            );
        }
    }
    candidates.into_iter().find(|candidate| candidate.is_file())
}

fn riot_find_client_executable() -> Option<PathBuf> {
    riot_find_client_executable_with(&riot_installs_json_path())
}

fn read_riot_product_settings(directory: &Path) -> Result<Option<HashMap<String, String>>, String> {
    let entries = fs::read_dir(directory).map_err(|error| error.to_string())?;
    let mut settings_file: Option<PathBuf> = None;
    for entry in entries.flatten() {
        let name = entry.file_name().to_string_lossy().to_ascii_lowercase();
        if name.ends_with(".product_settings.yaml") {
            settings_file = Some(entry.path());
            break;
        }
    }
    let Some(file) = settings_file else {
        return Ok(None);
    };
    let meta = fs::metadata(&file).map_err(|error| error.to_string())?;
    if !meta.is_file() || meta.len() > 2 * 1024 * 1024 || has_reparse_point(&file) {
        return Ok(None);
    }
    let raw = fs::read_to_string(&file).map_err(|error| error.to_string())?;
    let mut values = HashMap::new();
    for line in raw.lines() {
        if line.is_empty() || line.trim_start().starts_with('#') {
            continue;
        }
        if line.chars().next().map(|c| c.is_whitespace()).unwrap_or(false) {
            continue;
        }
        let Some(colon) = line.find(':') else {
            continue;
        };
        if colon == 0 {
            continue;
        }
        let key = line[..colon].trim().to_string();
        let mut value = line[colon + 1..].trim().to_string();
        if value.len() >= 2 && value.starts_with('"') && value.ends_with('"') {
            value = value[1..value.len() - 1].to_string();
        }
        if !key.is_empty() {
            values.insert(key, value);
        }
    }
    Ok(Some(values))
}

fn settings_value<'a>(values: &'a HashMap<String, String>, key: &str) -> &'a str {
    values
        .iter()
        .find(|(name, _)| name.eq_ignore_ascii_case(key))
        .map(|(_, value)| value.as_str())
        .unwrap_or("")
}

/// True when Riot Client metadata or the install index still points to a live
/// installation of this game. Unreadable records fail closed (present).
fn riot_metadata_present_with(
    program: &Program,
    metadata_directory: &Path,
    installs_json: &Path,
) -> bool {
    let identifier = program.identifier.trim();
    let product = match identifier
        .get(..5)
        .filter(|prefix| prefix.eq_ignore_ascii_case("riot:"))
    {
        Some(_) => normalize_riot_product(&identifier[5..]),
        None => normalize_riot_product(&program.name),
    };
    if product.is_empty() {
        return false;
    }
    let location = normalize_full_path(&program.location);
    let location_key = location.to_ascii_lowercase();

    let metadata_check = (|| -> Result<bool, String> {
        if !metadata_directory.is_dir() {
            return Ok(false);
        }
        let directories = fs::read_dir(metadata_directory).map_err(|error| error.to_string())?;
        for entry in directories.flatten() {
            let directory = entry.path();
            if !directory.is_dir() {
                continue;
            }
            let folder = entry.file_name().to_string_lossy().to_string();
            let folder_product = folder.split('.').next().unwrap_or("");
            if normalize_riot_product(folder_product) != product {
                continue;
            }
            let Some(values) = read_riot_product_settings(&directory)? else {
                continue;
            };
            let install = normalize_full_path(settings_value(&values, "product_install_full_path"));
            if install.is_empty() || !Path::new(&install).is_dir() {
                continue;
            }
            if location_key.is_empty() {
                return Ok(true);
            }
            if equal_path(&install, &location)
                || within_path(&location, &install)
                || within_path(&install, &location)
            {
                return Ok(true);
            }
        }
        Ok(false)
    })();
    match metadata_check {
        Ok(true) => return true,
        Err(_) => return true,
        Ok(false) => {}
    }

    let association_check = (|| -> Result<bool, String> {
        if !installs_json.is_file() {
            return Ok(false);
        }
        let raw = fs::read_to_string(installs_json).map_err(|error| error.to_string())?;
        let value: Value = serde_json::from_str(&raw).map_err(|error| error.to_string())?;
        let Some(associated) = value.get("associated_client").and_then(|v| v.as_object()) else {
            return Ok(false);
        };
        for (raw_path, _) in associated {
            let candidate = normalize_full_path(&raw_path.replace('/', "\\"));
            if candidate.is_empty() || !Path::new(&candidate).is_dir() {
                continue;
            }
            if location_key.is_empty() {
                return Ok(true);
            }
            if equal_path(&candidate, &location)
                || within_path(&location, &candidate)
                || within_path(&candidate, &location)
            {
                return Ok(true);
            }
        }
        Ok(false)
    })();
    match association_check {
        Ok(found) => found,
        // An unreadable shared client index is not proof of removal.
        Err(_) => true,
    }
}

pub(crate) fn riot_metadata_present(program: &Program) -> bool {
    riot_metadata_present_with(
        program,
        &riot_metadata_directory(),
        &riot_installs_json_path(),
    )
}

#[derive(Clone)]
struct RiotCandidate {
    product_id: String,
    name: String,
    location: String,
    root: String,
    publisher: String,
    version: String,
    uninstall: String,
    icon: String,
    size_kb: Option<u64>,
    priority: u8,
    icons: Vec<String>,
}

fn riot_registered_games() -> Vec<RiotCandidate> {
    let mut results = Vec::new();
    for (root, _, flags) in views() {
        let Ok(uninstall) = root
            .open_subkey_with_flags(r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", flags)
        else {
            continue;
        };
        for key_name in uninstall.enum_keys().flatten() {
            let Ok(item) = uninstall.open_subkey_with_flags(&key_name, flags) else {
                continue;
            };
            let name = reg_string(&item, "DisplayName");
            let publisher = reg_string(&item, "Publisher");
            let command = reg_string(&item, "UninstallString");
            let location = reg_string(&item, "InstallLocation");
            if name.is_empty() {
                continue;
            }
            let is_riot = publisher.to_ascii_lowercase().contains("riot games")
                || name.to_ascii_lowercase().contains("riot")
                || command.to_ascii_lowercase().contains("riotclientservices.exe");
            if !is_riot {
                continue;
            }
            if riot_protected_component_name(&name, &location) {
                continue;
            }
            let mut product = parse_riot_product_id(&command);
            let normalized_location = normalize_full_path(&location);
            if product.is_empty()
                && (normalized_location.is_empty() || !Path::new(&normalized_location).is_dir())
            {
                continue;
            }
            if product.is_empty() {
                product = normalize_riot_product(&name);
            }
            if product.is_empty() || is_riot_game_mode(&product) {
                continue;
            }
            let size_kb = reg_size_kb(&item, "EstimatedSize");
            let icon_raw = reg_string(&item, "DisplayIcon");
            let icon = icon_path_from(&icon_raw, &normalized_location);
            let mut icons = Vec::new();
            push_icon(&mut icons, &icon_raw);
            push_icon(&mut icons, &icon);
            let root_dir = if normalized_location.is_empty() {
                String::new()
            } else {
                Path::new(&normalized_location)
                    .parent()
                    .map(|p| p.to_string_lossy().to_string())
                    .unwrap_or_default()
            };
            results.push(RiotCandidate {
                product_id: product,
                name: name.trim().to_string(),
                location: normalized_location,
                root: root_dir,
                publisher: if publisher.is_empty() {
                    "Riot Games".into()
                } else {
                    publisher
                },
                version: reg_string(&item, "DisplayVersion"),
                uninstall: command,
                icon,
                size_kb,
                priority: 3,
                icons,
            });
        }
    }
    results
}

fn riot_metadata_games(metadata_directory: &Path) -> Vec<RiotCandidate> {
    let mut results = Vec::new();
    if !metadata_directory.is_dir() {
        return results;
    }
    let Ok(directories) = fs::read_dir(metadata_directory) else {
        return results;
    };
    for entry in directories.flatten() {
        let directory = entry.path();
        if !directory.is_dir() {
            continue;
        }
        let folder = entry.file_name().to_string_lossy().to_string();
        if folder.to_ascii_lowercase().contains("riot client") {
            continue;
        }
        let product_raw = folder.split('.').next().unwrap_or("");
        let product = normalize_riot_product(product_raw);
        if product.is_empty()
            || is_riot_game_mode(&product)
            || riot_protected_component_name(product_raw, "")
        {
            continue;
        }
        let Ok(Some(values)) = read_riot_product_settings(&directory) else {
            continue;
        };
        let install_raw = settings_value(&values, "product_install_full_path").to_string();
        let install = normalize_full_path(&install_raw);
        if install.is_empty() {
            continue;
        }
        let root = normalize_full_path(settings_value(&values, "product_install_root"));
        results.push(RiotCandidate {
            product_id: product.clone(),
            name: display_name_for_riot(&product, &install),
            location: install,
            root,
            publisher: "Riot Games".into(),
            version: String::new(),
            uninstall: String::new(),
            icon: String::new(),
            size_kb: None,
            priority: 2,
            icons: Vec::new(),
        });
    }
    results
}

fn riot_association_games(installs_json: &Path) -> Vec<RiotCandidate> {
    let mut results = Vec::new();
    let Ok(raw) = fs::read_to_string(installs_json) else {
        return results;
    };
    let Ok(value) = serde_json::from_str::<Value>(&raw) else {
        return results;
    };
    let Some(associated) = value.get("associated_client").and_then(|v| v.as_object()) else {
        return results;
    };
    for (raw_path, _) in associated {
        let location = normalize_full_path(&raw_path.replace('/', "\\"));
        if location.is_empty() || !Path::new(&location).is_dir() {
            continue;
        }
        let mut folder = folder_name(&location);
        if folder.eq_ignore_ascii_case("live") {
            if let Some(parent) = Path::new(&location).parent() {
                if let Some(name) = parent.file_name() {
                    folder = name.to_string_lossy().to_string();
                }
            }
        }
        let product = normalize_riot_product(&folder);
        if product.is_empty()
            || is_riot_game_mode(&product)
            || riot_protected_component_name(&folder, &location)
        {
            continue;
        }
        let root = Path::new(&location)
            .parent()
            .map(|p| p.to_string_lossy().to_string())
            .unwrap_or_default();
        results.push(RiotCandidate {
            product_id: product.clone(),
            name: display_name_for_riot(&product, &location),
            location,
            root,
            publisher: "Riot Games".into(),
            version: String::new(),
            uninstall: String::new(),
            icon: String::new(),
            size_kb: None,
            priority: 1,
            icons: Vec::new(),
        });
    }
    results
}

fn riot_directory_games(roots: &[PathBuf]) -> Vec<RiotCandidate> {
    let mut results = Vec::new();
    let mut seen_roots: HashSet<String> = HashSet::new();
    for root in roots {
        let root_key = root.to_string_lossy().to_ascii_lowercase();
        if !seen_roots.insert(root_key) || !root.is_dir() {
            continue;
        }
        let Ok(entries) = fs::read_dir(root) else {
            continue;
        };
        for entry in entries.flatten().take(256) {
            let directory = entry.path();
            if !directory.is_dir() {
                continue;
            }
            let location = normalize_full_path(&directory.to_string_lossy());
            if location.is_empty() {
                continue;
            }
            let folder = entry.file_name().to_string_lossy().to_string();
            if riot_protected_component_name(&folder, &location) {
                continue;
            }
            let product = normalize_riot_product(&folder);
            if product.is_empty() || is_riot_game_mode(&product) {
                continue;
            }
            if !riot_is_plausible_install(&location, &product) {
                continue;
            }
            results.push(RiotCandidate {
                product_id: product.clone(),
                name: display_name_for_riot(&product, &location),
                location,
                root: root.to_string_lossy().to_string(),
                publisher: "Riot Games".into(),
                version: String::new(),
                uninstall: String::new(),
                icon: String::new(),
                size_kb: None,
                priority: 0,
                icons: Vec::new(),
            });
        }
    }
    results
}

fn riot_same_game(a: &RiotCandidate, b: &RiotCandidate) -> bool {
    if !a.product_id.is_empty()
        && !b.product_id.is_empty()
        && a.product_id.eq_ignore_ascii_case(&b.product_id)
    {
        return true;
    }
    let first = path_key(&a.location);
    let second = path_key(&b.location);
    if first.is_empty() || second.is_empty() {
        return false;
    }
    if first == second {
        return true;
    }
    within_path(&a.location, &b.location) || within_path(&b.location, &a.location)
}

fn merge_riot(candidates: Vec<RiotCandidate>) -> Vec<Program> {
    let mut ordered = candidates;
    ordered.sort_by(|a, b| b.priority.cmp(&a.priority));
    let mut groups: Vec<Vec<RiotCandidate>> = Vec::new();
    for candidate in ordered {
        if let Some(group) = groups
            .iter_mut()
            .find(|group| group.first().map(|first| riot_same_game(first, &candidate)).unwrap_or(false))
        {
            group.push(candidate);
        } else {
            groups.push(vec![candidate]);
        }
    }
    let mut out = Vec::new();
    for group in groups {
        let best = group
            .iter()
            .reduce(|a, b| if a.priority >= b.priority { a } else { b })
            .cloned()
            .unwrap_or_else(|| group[0].clone());
        let deepest = group
            .iter()
            .filter(|item| !item.location.is_empty() && Path::new(&item.location).is_dir())
            .max_by_key(|item| item.location.len());
        let location = deepest
            .map(|item| item.location.clone())
            .unwrap_or_else(|| best.location.clone());
        if !riot_is_plausible_install(&location, &best.product_id) {
            continue;
        }
        let name = group
            .iter()
            .filter(|item| item.priority >= 3)
            .map(|item| item.name.clone())
            .find(|name| !name.is_empty())
            .or_else(|| group.iter().map(|item| item.name.clone()).find(|name| !name.is_empty()))
            .unwrap_or_else(|| display_name_for_riot(&best.product_id, &location));
        let publisher = group
            .iter()
            .map(|item| item.publisher.clone())
            .find(|publisher| !publisher.is_empty())
            .unwrap_or_else(|| "Riot Games".into());
        let version = group
            .iter()
            .map(|item| item.version.clone())
            .find(|version| !version.is_empty())
            .unwrap_or_default();
        let uninstall = group
            .iter()
            .map(|item| item.uninstall.clone())
            .find(|uninstall| !uninstall.is_empty())
            .unwrap_or_default();
        let mut icons = Vec::new();
        let mut icon_path = String::new();
        for item in &group {
            for icon in &item.icons {
                push_icon(&mut icons, icon);
            }
            if icon_path.is_empty() && !item.icon.is_empty() && Path::new(&item.icon).is_file() {
                icon_path = item.icon.clone();
            }
        }
        if let Some(executable) = riot_primary_executable(Path::new(&location), &best.product_id) {
            let executable_text = executable.to_string_lossy().to_string();
            push_icon(&mut icons, &executable_text);
            if icon_path.is_empty() {
                icon_path = executable_text;
            }
        }
        let size_kb = group.iter().find_map(|item| item.size_kb);
        let mut program = Program::empty(&name);
        program.publisher = publisher;
        program.version = version;
        program.location = location.clone();
        program.size_kb = size_kb;
        program.size_bytes = size_kb.map(|kb| kb.saturating_mul(1024));
        program.uninstall = uninstall;
        program.icon_path = icon_path;
        program.icon_candidates = icons;
        program.source = "Riot Games".into();
        program.identifier = format!("riot:{}", best.product_id);
        program.app_id = best.product_id.clone();
        program.is_game = true;
        program.is_launcher_game = true;
        program.id = program_id("riot", &best.product_id, &location);
        out.push(program);
    }
    out
}

fn scan_riot_with(
    metadata_directory: &Path,
    installs_json: &Path,
    extra_roots: &[PathBuf],
) -> Vec<Program> {
    let mut candidates = Vec::new();
    candidates.extend(riot_registered_games());
    candidates.extend(riot_metadata_games(metadata_directory));
    candidates.extend(riot_association_games(installs_json));
    let mut roots: Vec<PathBuf> = Vec::new();
    let mut known: HashSet<String> = HashSet::new();
    let add_root = |path: PathBuf, roots: &mut Vec<PathBuf>, known: &mut HashSet<String>| {
        let text = path.to_string_lossy().to_string();
        if !text.is_empty() && known.insert(text.to_ascii_lowercase()) {
            roots.push(path);
        }
    };
    for candidate in &candidates {
        if !candidate.root.is_empty() {
            add_root(PathBuf::from(&candidate.root), &mut roots, &mut known);
        }
    }
    for root in extra_roots {
        add_root(root.clone(), &mut roots, &mut known);
    }
    for (_, _, root, _, _, kind) in crate::winapi::list_drives_raw() {
        if kind == 3 {
            let drive = PathBuf::from(&root);
            add_root(drive.join("Riot Games"), &mut roots, &mut known);
        }
    }
    for var in ["ProgramFiles", "ProgramFiles(x86)", "LOCALAPPDATA", "ProgramData"] {
        let base = env_path(var);
        if !base.is_empty() {
            add_root(PathBuf::from(base).join("Riot Games"), &mut roots, &mut known);
        }
    }
    if let Some(client) = riot_find_client_executable_with(installs_json) {
        if let Some(directory) = client.parent() {
            if let Some(parent) = directory.parent() {
                add_root(parent.to_path_buf(), &mut roots, &mut known);
            }
        }
    }
    candidates.extend(riot_directory_games(&roots));
    merge_riot(candidates)
}

fn scan_riot() -> Vec<Program> {
    scan_riot_with(
        &riot_metadata_directory(),
        &riot_installs_json_path(),
        &[],
    )
}

// ---------------------------------------------------------------------------
// Epic Games Launcher (all data roots, launcher index and EGL v2 logs)
// ---------------------------------------------------------------------------

fn safe_epic_token(value: &str) -> bool {
    let value = value.trim();
    !value.is_empty()
        && value.len() <= 128
        && value
            .chars()
            .all(|c| c.is_ascii_alphanumeric() || matches!(c, '-' | '_' | '.'))
}

fn valid_epic_installation_id(value: &str) -> bool {
    value.len() == 32 && value.chars().all(|c| c.is_ascii_hexdigit())
}

pub(crate) fn epic_data_roots() -> Vec<PathBuf> {
    let mut roots: Vec<PathBuf> = Vec::new();
    let mut seen: HashSet<String> = HashSet::new();
    let add = |path: PathBuf, roots: &mut Vec<PathBuf>, seen: &mut HashSet<String>| {
        let normalized = normalize_full_path(&path.to_string_lossy());
        if normalized.is_empty() {
            return;
        }
        if seen.insert(normalized.to_ascii_lowercase()) {
            roots.push(PathBuf::from(normalized));
        }
    };
    if let Some(program_data) = std::env::var_os("ProgramData") {
        add(
            PathBuf::from(program_data).join(r"Epic\EpicGamesLauncher\Data"),
            &mut roots,
            &mut seen,
        );
    }
    if let Some(local) = std::env::var_os("LOCALAPPDATA") {
        add(
            PathBuf::from(local).join(r"EpicGamesLauncher\Saved\Data"),
            &mut roots,
            &mut seen,
        );
    }
    for (root, _, flags) in views() {
        let Ok(key) = root.open_subkey_with_flags(r"SOFTWARE\Epic Games\EpicGamesLauncher", flags)
        else {
            continue;
        };
        let raw = reg_string(&key, "AppDataPath");
        let normalized = normalize_full_path(&raw);
        if normalized.is_empty() {
            continue;
        }
        add(PathBuf::from(&normalized), &mut roots, &mut seen);
        add(PathBuf::from(&normalized).join("Data"), &mut roots, &mut seen);
    }
    roots
}

pub(crate) fn epic_index_files() -> Vec<PathBuf> {
    let mut out: Vec<PathBuf> = Vec::new();
    let mut seen: HashSet<String> = HashSet::new();
    let add = |path: PathBuf, out: &mut Vec<PathBuf>, seen: &mut HashSet<String>| {
        let key = path.to_string_lossy().to_ascii_lowercase();
        if seen.insert(key) {
            out.push(path);
        }
    };
    if let Some(program_data) = std::env::var_os("ProgramData") {
        add(
            PathBuf::from(program_data).join(r"Epic\UnrealEngineLauncher\LauncherInstalled.dat"),
            &mut out,
            &mut seen,
        );
    }
    for root in epic_data_roots() {
        add(root.join("LauncherInstalled.dat"), &mut out, &mut seen);
    }
    out
}

pub(crate) fn epic_log_file() -> Option<PathBuf> {
    std::env::var_os("LOCALAPPDATA")
        .map(|value| PathBuf::from(value).join(r"com.epicgames.eglv2\installations.jsonl"))
}

fn collect_epic_item_files(dir: &Path, depth: usize, out: &mut Vec<PathBuf>) -> Result<(), String> {
    let entries = match fs::read_dir(dir) {
        Ok(entries) => entries,
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => return Ok(()),
        Err(error) => return Err(error.to_string()),
    };
    for entry in entries {
        let entry = entry.map_err(|error| error.to_string())?;
        let path = entry.path();
        let Ok(meta) = fs::symlink_metadata(&path) else {
            continue;
        };
        if meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0 {
            continue;
        }
        if meta.is_dir() {
            if depth < 8 {
                collect_epic_item_files(&path, depth + 1, out)?;
            }
        } else if meta.is_file()
            && path
                .extension()
                .map(|extension| extension.to_string_lossy().eq_ignore_ascii_case("item"))
                .unwrap_or(false)
        {
            out.push(path);
        }
    }
    Ok(())
}

/// Every Epic manifest file under every official data root. Any unreadable
/// manifest directory is reported as an error so callers can fail closed.
pub(crate) fn epic_manifest_files() -> Result<Vec<PathBuf>, String> {
    let mut out = Vec::new();
    for root in epic_data_roots() {
        collect_epic_item_files(&root.join("Manifests"), 0, &mut out)?;
    }
    Ok(out)
}

struct EpicInstallationLogEntry {
    installation_id: String,
    complete: bool,
    directory: String,
    namespace: String,
    item_id: String,
    artifact_id: String,
    launch_executable: String,
    version: String,
}

fn read_epic_installation_logs(
    logs: &[PathBuf],
) -> Result<(HashMap<String, EpicInstallationLogEntry>, Vec<String>), String> {
    let mut latest: HashMap<String, EpicInstallationLogEntry> = HashMap::new();
    let mut malformed: Vec<String> = Vec::new();
    for file in logs {
        let raw = match fs::read_to_string(file) {
            Ok(raw) => raw,
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => continue,
            Err(error) => return Err(error.to_string()),
        };
        for line in raw.lines() {
            if line.trim().is_empty() {
                continue;
            }
            let Ok(value) = serde_json::from_str::<Value>(line) else {
                malformed.push(line.to_string());
                continue;
            };
            let Some(object) = value.as_object() else {
                malformed.push(line.to_string());
                continue;
            };
            let text = |key: &str| {
                object
                    .get(key)
                    .and_then(|value| value.as_str())
                    .map(|value| value.trim().to_string())
                    .unwrap_or_default()
            };
            let installation_id = text("installationId");
            if !valid_epic_installation_id(&installation_id) {
                malformed.push(line.to_string());
                continue;
            }
            let complete = object
                .get("complete")
                .and_then(|value| value.as_bool())
                .unwrap_or(false);
            latest.insert(
                installation_id.to_ascii_lowercase(),
                EpicInstallationLogEntry {
                    installation_id,
                    complete,
                    directory: text("dir"),
                    namespace: text("namespace"),
                    item_id: text("itemId"),
                    artifact_id: text("artifactId"),
                    launch_executable: text("launchExecutable"),
                    version: text("version"),
                },
            );
        }
    }
    Ok((latest, malformed))
}

fn epic_manifest_magic_present(location: &str, installation_id: &str) -> bool {
    if !valid_epic_installation_id(installation_id) {
        return false;
    }
    let file = Path::new(location)
        .join(".egstore")
        .join(format!("{}.manifest", installation_id));
    let Ok(meta) = fs::symlink_metadata(&file) else {
        return false;
    };
    if !meta.is_file() || meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0 {
        return false;
    }
    let Ok(mut stream) = fs::File::open(&file) else {
        return false;
    };
    let mut magic = [0u8; 4];
    use std::io::Read;
    if stream.read_exact(&mut magic).is_err() {
        return false;
    }
    u32::from_le_bytes(magic) == 0x44BEC00C
}

fn epic_launch_path(root: &str, relative: &str) -> Option<String> {
    let relative = relative.trim();
    if relative.is_empty()
        || relative.contains('\0')
        || relative.contains(':')
        || Path::new(relative).is_absolute()
    {
        return None;
    }
    let root = normalize_full_path(root);
    if root.is_empty() {
        return None;
    }
    let candidate = normalize_full_path(&format!(
        "{}\\{}",
        root.trim_end_matches('\\'),
        relative.replace('/', "\\").trim_start_matches('\\')
    ));
    if candidate.is_empty() || !within_path(&candidate, &root) || path_key(&candidate) == path_key(&root) {
        return None;
    }
    let path = Path::new(&candidate);
    if !path.is_file() || has_reparse_point(path) {
        return None;
    }
    Some(candidate)
}

fn epic_size_bytes(value: &Value) -> Option<u64> {
    let field = value.get("InstallSize")?;
    let size = field
        .as_u64()
        .or_else(|| field.as_str().and_then(|text| text.trim().parse::<u64>().ok()))?;
    (size > 0).then_some(size)
}

fn epic_program_from_value(value: &Value, index_entry: bool) -> Option<Program> {
    if value.get("bIsIncompleteInstall").and_then(|v| v.as_bool()) == Some(true) {
        return None;
    }
    if value.get("bIsInstallationComplete").and_then(|v| v.as_bool()) == Some(false) {
        return None;
    }
    let text = |key: &str| {
        value
            .get(key)
            .and_then(|v| v.as_str())
            .map(|s| s.trim())
            .unwrap_or("")
    };
    let app_name = text("AppName");
    let catalog_item = {
        let catalog = text("CatalogItemId");
        if catalog.is_empty() {
            text("ItemId")
        } else {
            catalog
        }
    };
    if app_name.is_empty() && catalog_item.is_empty() {
        return None;
    }
    let namespace = {
        let catalog_namespace = text("CatalogNamespace");
        if catalog_namespace.is_empty() {
            text("NamespaceId")
        } else {
            catalog_namespace
        }
    };
    let location = normalize_full_path(text("InstallLocation"));
    if location.is_empty() || !Path::new(&location).is_dir() {
        return None;
    }
    let launch_relative = text("LaunchExecutable").replace('/', "\\");
    let launch = if !launch_relative.is_empty() {
        Some(epic_launch_path(&location, &launch_relative)?)
    } else {
        if !has_payload(&location) {
            return None;
        }
        None
    };
    if index_entry {
        // The launcher index alone can survive an interrupted download or an
        // unrelated edit. Require the game's own installed `.mancpn` metadata
        // to agree with the indexed AppName.
        if app_name.is_empty() {
            return None;
        }
        let metadata = Path::new(&location).join(".egstore");
        if !metadata.is_dir() {
            return None;
        }
        let Ok(entries) = fs::read_dir(&metadata) else {
            return None;
        };
        let mut confirmed = false;
        for entry in entries.flatten() {
            let path = entry.path();
            if !path
                .extension()
                .map(|extension| extension.to_string_lossy().eq_ignore_ascii_case("mancpn"))
                .unwrap_or(false)
            {
                continue;
            }
            if has_reparse_point(&path) {
                continue;
            }
            let Ok(raw) = fs::read_to_string(&path) else {
                continue;
            };
            let Ok(manifest) = serde_json::from_str::<Value>(&raw) else {
                continue;
            };
            let manifest_app = manifest
                .get("AppName")
                .and_then(|v| v.as_str())
                .unwrap_or("")
                .trim();
            if manifest_app.eq_ignore_ascii_case(&app_name) {
                confirmed = true;
                break;
            }
        }
        if !confirmed {
            return None;
        }
    }
    let displayed = text("DisplayName");
    let name = if displayed.is_empty() {
        folder_name(&location)
    } else {
        displayed.to_string()
    };
    if name.is_empty() {
        return None;
    }
    let size_bytes = epic_size_bytes(value);
    let identifier = if !catalog_item.is_empty() {
        format!("epic:{}", catalog_item)
    } else {
        format!("epic:{}", app_name)
    };
    let mut program = Program::empty(&name);
    program.id = format!(
        "{:016x}",
        fnv1a(&format!(
            "epic|{}",
            if app_name.is_empty() {
                name.as_str()
            } else {
                app_name
            }
        ))
    );
    program.publisher = "Epic Games".into();
    program.version = text("AppVersionString").to_string();
    program.location = location;
    program.size_bytes = size_bytes;
    program.size_kb = size_bytes.map(|bytes| bytes / 1024);
    program.source = "Epic Games".into();
    program.identifier = identifier;
    program.app_id = app_name.to_string();
    program.uninstall = crate::inventory::epic_uninstall_uri(
        &app_name,
        &name,
        &namespace,
        &catalog_item,
    );
    if let Some(launch) = launch {
        program.icon_candidates.push(launch);
    }
    program.is_game = true;
    program.is_launcher_game = true;
    Some(program)
}

/// Discovers Epic Games installations from the supplied manifest files, the
/// launcher installation index (`LauncherInstalled.dat`) and the EGL v2
/// installation log. Every row is backed by the launcher's own metadata.
fn scan_epic_games_with(
    manifest_files: &[PathBuf],
    index_files: &[PathBuf],
    log: Option<&Path>,
) -> Vec<Program> {
    let mut out: Vec<Program> = Vec::new();
    let mut seen: HashSet<String> = HashSet::new();
    let push = |program: Program, out: &mut Vec<Program>, seen: &mut HashSet<String>| {
        let key = path_key(&program.location);
        if !key.is_empty() && seen.insert(key) {
            out.push(program);
        }
    };
    for file in manifest_files {
        let Ok(raw) = fs::read_to_string(file) else {
            continue;
        };
        let Ok(value) = serde_json::from_str::<Value>(&raw) else {
            continue;
        };
        if let Some(program) = epic_program_from_value(&value, false) {
            push(program, &mut out, &mut seen);
        }
    }
    for file in index_files {
        if !file.is_file() {
            continue;
        }
        let Ok(raw) = fs::read_to_string(file) else {
            continue;
        };
        let Ok(value) = serde_json::from_str::<Value>(&raw) else {
            continue;
        };
        let Some(entries) = value
            .get("InstallationList")
            .and_then(|list| list.as_array())
        else {
            continue;
        };
        for entry in entries {
            if let Some(program) = epic_program_from_value(entry, true) {
                push(program, &mut out, &mut seen);
            }
        }
    }
    if let Some(log) = log {
        if log.is_file() {
            if let Ok((latest, _)) = read_epic_installation_logs(&[log.to_path_buf()]) {
                for entry in latest.values() {
                    if !entry.complete {
                        continue;
                    }
                    if !safe_epic_token(&entry.namespace)
                        || !safe_epic_token(&entry.item_id)
                        || !safe_epic_token(&entry.artifact_id)
                    {
                        continue;
                    }
                    let location = normalize_full_path(&entry.directory);
                    if location.is_empty() || !Path::new(&location).is_dir() {
                        continue;
                    }
                    let Some(launch) = epic_launch_path(&location, &entry.launch_executable)
                    else {
                        continue;
                    };
                    if !epic_manifest_magic_present(&location, &entry.installation_id) {
                        continue;
                    }
                    if !seen.insert(path_key(&location)) {
                        continue;
                    }
                    let name = folder_name(&location);
                    if name.is_empty() {
                        continue;
                    }
                    let mut program = Program::empty(&name);
                    program.id = format!(
                        "{:016x}",
                        fnv1a(&format!("epic|{}", entry.item_id))
                    );
                    program.publisher = "Epic Games".into();
                    program.version = entry.version.clone();
                    program.location = location;
                    program.source = "Epic Games".into();
                    program.identifier = format!("epic:{}", entry.item_id);
                    program.app_id = entry.item_id.clone();
                    program.uninstall = crate::inventory::epic_uninstall_uri(
                        &entry.artifact_id,
                        &name,
                        &entry.namespace,
                        &entry.item_id,
                    );
                    program.icon_candidates.push(launch);
                    program.is_game = true;
                    program.is_launcher_game = true;
                    out.push(program);
                }
            }
        }
    }
    out
}

/// Discovers Epic Games installations from every official manifest root, the
/// launcher installation index (`LauncherInstalled.dat`) and the EGL v2
/// installation log.
pub(crate) fn scan_epic_games() -> Vec<Program> {
    let manifests = epic_manifest_files().unwrap_or_default();
    let indexes = epic_index_files();
    let log = epic_log_file();
    scan_epic_games_with(&manifests, &indexes, log.as_deref())
}

fn epic_installation_present_with(
    program: &Program,
    manifests: Result<Vec<PathBuf>, String>,
    indexes: &[PathBuf],
    log: Option<&Path>,
) -> Result<bool, String> {
    let identifier = program.identifier.trim();
    let catalog_id = identifier
        .get(..5)
        .filter(|prefix| prefix.eq_ignore_ascii_case("epic:"))
        .map(|_| identifier[5..].trim())
        .unwrap_or("");
    let app_name = program.app_id.trim();
    let location_key = path_key(&program.location);

    let matches_text = |text: &str| -> bool {
        if text.is_empty() {
            return false;
        }
        let lower = text.to_ascii_lowercase();
        (!catalog_id.is_empty() && lower == catalog_id.to_ascii_lowercase())
            || (!app_name.is_empty() && lower == app_name.to_ascii_lowercase())
    };
    let raw_mentions_product = |raw: &str| -> bool {
        let lower = raw.to_ascii_lowercase();
        (!catalog_id.is_empty() && lower.contains(&catalog_id.to_ascii_lowercase()))
            || (!app_name.is_empty() && lower.contains(&app_name.to_ascii_lowercase()))
            || (!location_key.is_empty() && lower.contains(&location_key))
    };

    for file in manifests? {
        let bytes = fs::read(&file)
            .map_err(|_| "An Epic Games manifest could not be read.".to_string())?;
        let raw = String::from_utf8_lossy(&bytes);
        match serde_json::from_str::<Value>(&raw) {
            Ok(value) => {
                let item_catalog = value
                    .get("CatalogItemId")
                    .or_else(|| value.get("ItemId"))
                    .and_then(|v| v.as_str())
                    .unwrap_or("")
                    .trim();
                let item_app = value
                    .get("AppName")
                    .and_then(|v| v.as_str())
                    .unwrap_or("")
                    .trim();
                let item_location = value
                    .get("InstallLocation")
                    .and_then(|v| v.as_str())
                    .unwrap_or("")
                    .trim();
                if matches_text(item_catalog)
                    || matches_text(item_app)
                    || (!location_key.is_empty() && !item_location.is_empty() && path_key(item_location) == location_key)
                {
                    return Ok(true);
                }
            }
            Err(_) => {
                if raw_mentions_product(&raw) {
                    return Ok(true);
                }
            }
        }
    }

    for file in indexes {
        if !file.is_file() {
            continue;
        }
        let bytes = fs::read(&file)
            .map_err(|_| "The Epic Games installation index could not be read.".to_string())?;
        let raw = String::from_utf8_lossy(&bytes);
        let Ok(value) = serde_json::from_str::<Value>(&raw) else {
            if raw_mentions_product(&raw) {
                return Ok(true);
            }
            return Err("The Epic Games installation index has an unsupported format.".into());
        };
        let Some(entries) = value.get("InstallationList").and_then(|v| v.as_array()) else {
            continue;
        };
        for entry in entries {
            let item_catalog = entry
                .get("CatalogItemId")
                .or_else(|| entry.get("ItemId"))
                .and_then(|v| v.as_str())
                .unwrap_or("")
                .trim();
            let item_app = entry
                .get("AppName")
                .and_then(|v| v.as_str())
                .unwrap_or("")
                .trim();
            let item_location = entry
                .get("InstallLocation")
                .and_then(|v| v.as_str())
                .unwrap_or("")
                .trim();
            if matches_text(item_catalog)
                || matches_text(item_app)
                || (!location_key.is_empty() && !item_location.is_empty() && path_key(item_location) == location_key)
            {
                return Ok(true);
            }
        }
    }

    if let Some(log) = log {
        if log.is_file() {
            let (latest, malformed) =
                read_epic_installation_logs(&[log.to_path_buf()])?;
            for entry in latest.values() {
                if matches_text(&entry.item_id)
                    || (!location_key.is_empty()
                        && !entry.directory.trim().is_empty()
                        && path_key(&entry.directory) == location_key)
                {
                    return Ok(true);
                }
            }
            for raw in malformed {
                if raw_mentions_product(&raw) {
                    return Ok(true);
                }
            }
        }
    }
    Ok(false)
}

/// Conservative, read-only Epic removal check across all manifest roots,
/// launcher indexes and EGL v2 installation logs. Returns an error when the
/// records cannot be read; callers treat that as still installed.
pub(crate) fn epic_installation_present(program: &Program) -> Result<bool, String> {
    let indexes = epic_index_files();
    let log = epic_log_file();
    epic_installation_present_with(
        program,
        epic_manifest_files(),
        &indexes,
        log.as_deref(),
    )
}

/// True when a protocol handler (`SOFTWARE\Classes\<scheme>\shell\open\command`)
/// is registered for the current user or machine.
pub(crate) fn protocol_registered(scheme: &str) -> bool {
    let scheme = scheme.trim();
    if scheme.is_empty()
        || !scheme
            .chars()
            .all(|c| c.is_ascii_alphanumeric() || matches!(c, '-' | '.'))
    {
        return false;
    }
    let path = format!(r"SOFTWARE\Classes\{}\shell\open\command", scheme);
    for (root, _, flags) in views() {
        let Ok(key) = root.open_subkey_with_flags(&path, flags) else {
            continue;
        };
        if key
            .get_value::<String, _>("")
            .map(|value| !value.trim().is_empty())
            .unwrap_or(false)
        {
            return true;
        }
    }
    false
}

// ---------------------------------------------------------------------------
// ARP identifier detection and umbrella entry points
// ---------------------------------------------------------------------------

fn has_single_blizzard_uid(command: &str) -> Option<String> {
    if !command.to_ascii_lowercase().contains("blizzard uninstaller.exe") {
        return None;
    }
    let lower = command.to_ascii_lowercase();
    let needle = "--uid=";
    let mut found: Vec<String> = Vec::new();
    let mut search = 0usize;
    while let Some(relative) = lower[search..].find(needle) {
        let start = search + relative + needle.len();
        let rest = &command[start..];
        let value = if let Some(after_quote) = rest.strip_prefix('"') {
            match after_quote.find('"') {
                Some(end) => &after_quote[..end],
                None => "",
            }
        } else {
            match rest.find(|c: char| c.is_whitespace() || c == '"') {
                Some(end) => &rest[..end],
                None => rest,
            }
        };
        let value = value.trim().trim_matches('"').to_string();
        if !value.is_empty() {
            found.push(value);
        }
        search = start;
        if search >= command.len() {
            break;
        }
    }
    if found.len() != 1 {
        return None;
    }
    let uid = found.remove(0);
    let lower_uid = uid.to_ascii_lowercase();
    if !safe_token(&uid) || matches!(lower_uid.as_str(), "battle.net" | "agent" | "bna") {
        return None;
    }
    Some(uid)
}

fn is_gog_arp_key(key_name: &str) -> bool {
    let lower = key_name.trim().to_ascii_lowercase();
    if let Some(rest) = lower.strip_prefix("gog game ") {
        if !rest.is_empty() && rest.chars().all(|c| c.is_ascii_digit()) {
            return true;
        }
        if let Some(digits) = rest.strip_suffix("_is1") {
            return !digits.is_empty() && digits.chars().all(|c| c.is_ascii_digit());
        }
        return false;
    }
    if let Some(digits) = lower.strip_suffix("_is1") {
        return !digits.is_empty() && digits.chars().all(|c| c.is_ascii_digit());
    }
    false
}

fn epic_identifier_from_uninstall(command: &str) -> String {
    let lower = command.to_ascii_lowercase();
    let needle = "com.epicgames.launcher://apps/";
    let Some(position) = lower.find(needle) else {
        return String::new();
    };
    let rest = &command[position + needle.len()..];
    let token = rest
        .split(|c: char| matches!(c, '/' | '?' | '#' | ' ' | '"' | '\''))
        .next()
        .unwrap_or("");
    let parts: Vec<&str> = token.split(':').collect();
    if parts.len() != 3 {
        return String::new();
    }
    let namespace = parts[0];
    let catalog = parts[1];
    let app = parts[2];
    let is_hex32 = |value: &str| value.len() == 32 && value.chars().all(|c| c.is_ascii_hexdigit());
    let safe_app = |value: &str| {
        !value.is_empty()
            && value.len() <= 128
            && value
                .chars()
                .all(|c| c.is_ascii_alphanumeric() || matches!(c, '.' | '_' | '-'))
    };
    if is_hex32(namespace) && is_hex32(catalog) && safe_app(app) {
        format!("epic:{}", catalog)
    } else {
        String::new()
    }
}

/// Reads the official product identity exposed by a Windows uninstall
/// registration, without trusting a display name alone.
pub(crate) fn identifier_for_registration(
    name: &str,
    key_name: &str,
    publisher: &str,
    location: &str,
    command: &str,
) -> String {
    if key_name.trim().is_empty() && command.trim().is_empty() {
        return String::new();
    }
    let protected_riot = riot_protected_component_name(name, location);
    if !protected_riot {
        let riot = parse_riot_product_id(command);
        if !riot.is_empty() {
            return format!("riot:{}", riot);
        }
    }
    let epic = epic_identifier_from_uninstall(command);
    if !epic.is_empty() {
        return epic;
    }
    let lower_command = command.to_ascii_lowercase();
    let lower_publisher = publisher.to_ascii_lowercase();
    let key_lower = key_name.trim().to_ascii_lowercase();

    // Ubisoft registers each game as "Uplay Install <productId>".
    if let Some(rest) = key_lower.strip_prefix("uplay install ") {
        let token = key_name.trim()[("uplay install ".len())..].trim();
        if safe_token(token)
            && (lower_publisher.contains("ubisoft")
                || lower_command.contains("ubisoft")
                || lower_command.contains("uplay")
                || !ubisoft_id_at_location(location).is_empty())
        {
            let _ = rest;
            return format!("ubisoft:{}", token);
        }
    }
    // Battle.net uses Blizzard Uninstaller.exe --uid=<productId>.
    if let Some(uid) = has_single_blizzard_uid(command) {
        return format!("battlenet:{}", uid);
    }
    // GOG games carry their exact numeric product id in goggame-<id>.info.
    let normalized_location = normalize_full_path(location);
    if !normalized_location.is_empty() && Path::new(&normalized_location).is_dir() {
        let gog_context = lower_publisher.contains("gog")
            || is_gog_arp_key(key_name)
            || lower_command.contains("gog");
        if gog_context {
            let gog_id = gog_info_id(&normalized_location);
            if !gog_id.is_empty() {
                return format!("gog:{}", gog_id);
            }
        }
    }
    if lower_publisher.contains("ubisoft")
        || lower_command.contains("ubisoft")
        || lower_command.contains("uplay")
    {
        let id = ubisoft_id_at_location(location);
        if !id.is_empty() {
            return format!("ubisoft:{}", id);
        }
    }
    if lower_publisher.contains("rockstar") || lower_command.contains("rockstar") {
        let name = rockstar_name_at_location(location);
        if !name.is_empty() {
            return format!("rockstar:{}", name);
        }
    }
    if (lower_publisher.contains("electronic arts") || lower_publisher == "ea")
        && command_has_executable(command)
    {
        let product = ea_location_and_product(location, "", command)
            .map(|(_, product)| product)
            .unwrap_or_default();
        if !product.is_empty() {
            return format!("ea:{}", product);
        }
    }
    String::new()
}

/// Discovers games managed by all supported launchers except Steam and Epic
/// Games (which have their own manifest/index scanners in `inventory`).
pub(crate) fn scan_launcher_games() -> Vec<Program> {
    let mut out = Vec::new();
    out.extend(scan_ubisoft());
    out.extend(scan_ea());
    out.extend(scan_battlenet());
    out.extend(scan_rockstar());
    out.extend(scan_gog());
    out.extend(scan_riot());
    out
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::{AtomicU64, Ordering};

    use winreg::enums::KEY_ALL_ACCESS;

    static TEST_SEQ: AtomicU64 = AtomicU64::new(0);

    struct TempDir {
        path: PathBuf,
    }

    impl TempDir {
        fn new(tag: &str) -> Self {
            let seq = TEST_SEQ.fetch_add(1, Ordering::Relaxed);
            let path = std::env::temp_dir().join(format!(
                "PolarLauncherTest {}-{}-{}",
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

    fn unique(tag: &str) -> String {
        let seq = TEST_SEQ.fetch_add(1, Ordering::Relaxed);
        format!("Polar{}{}{}", tag, std::process::id(), seq)
    }

    /// Creates a disposable HKCU key tree and removes the exact key plus any
    /// ancestors that did not exist before the test created them.
    struct RegTree {
        subkey: String,
        missing_ancestors: Vec<String>,
    }

    impl RegTree {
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
                missing_ancestors,
            }
        }
    }

    impl Drop for RegTree {
        fn drop(&mut self) {
            let hkcu = RegKey::predef(HKEY_CURRENT_USER);
            let _ = hkcu.delete_subkey_all(&self.subkey);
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

    fn arp_key(prefix: &str, values: &[(&str, &str)]) -> (RegTree, String) {
        let name = unique(prefix);
        let subkey = format!(
            r"Software\Microsoft\Windows\CurrentVersion\Uninstall\{}",
            name
        );
        (RegTree::create(&subkey, values), name)
    }

    fn write_file(path: &Path, content: &str) {
        if let Some(parent) = path.parent() {
            fs::create_dir_all(parent).unwrap();
        }
        fs::write(path, content).unwrap();
    }

    fn fresh_numeric_id(base: &str) -> u64 {
        let mut candidate = 9_000_000_000u64
            + (std::process::id() as u64) * 10_000
            + TEST_SEQ.fetch_add(1, Ordering::Relaxed);
        let hkcu = RegKey::predef(HKEY_CURRENT_USER);
        while hkcu
            .open_subkey(format!(r"{}\{}", base, candidate))
            .is_ok()
        {
            candidate += 1;
        }
        candidate
    }

    #[test]
    fn ubisoft_rockstar_gog_and_ea_discovery_from_official_registrations() {
        let tmp = TempDir::new("discover");

        // Ubisoft Connect registration under HKCU.
        let ubisoft_id = unique("Ubi");
        let ubisoft_dir = tmp.path().join("Ubisoft Fixture Game");
        write_file(&ubisoft_dir.join("ubigame.exe"), "fixture");
        let ubisoft_location = normalize_full_path(&ubisoft_dir.to_string_lossy());
        let ubisoft_icon = ubisoft_dir.join("ubigame.exe");
        let _ubisoft_key = RegTree::create(
            &format!(r"Software\Ubisoft\Launcher\Installs\{}", ubisoft_id),
            &[
                ("DisplayName", "Polar Ubisoft Fixture"),
                ("InstallDir", &ubisoft_location),
                ("DisplayIcon", &ubisoft_icon.to_string_lossy()),
            ],
        );
        let ubisoft = scan_ubisoft();
        let row = ubisoft
            .iter()
            .find(|p| p.identifier == format!("ubisoft:{}", ubisoft_id))
            .expect("Ubisoft registration should be discovered");
        assert_eq!(row.name, "Polar Ubisoft Fixture");
        assert_eq!(row.source, "Ubisoft");
        assert_eq!(row.publisher, "Ubisoft");
        assert_eq!(row.location, ubisoft_location);
        assert!(row.is_game && row.is_launcher_game);
        assert!(ubisoft_install_present(&ubisoft_id));
        assert_eq!(
            identifier_for_registration(
                "Polar Ubisoft Fixture",
                &format!("Uplay Install {}", ubisoft_id),
                "Ubisoft",
                &ubisoft_location,
                "",
            ),
            format!("ubisoft:{}", ubisoft_id)
        );

        // Rockstar Games Launcher registration under HKCU.
        let rockstar_name = unique("Rockstar");
        let rockstar_dir = tmp.path().join("Rockstar Fixture Game");
        write_file(&rockstar_dir.join("rockstargame.exe"), "fixture");
        let rockstar_location = normalize_full_path(&rockstar_dir.to_string_lossy());
        let _rockstar_key = RegTree::create(
            &format!(r"Software\Rockstar Games\{}", rockstar_name),
            &[
                ("InstallFolder", &rockstar_location),
                ("DisplayIcon", "rockstargame.exe"),
            ],
        );
        let rockstar = scan_rockstar();
        let row = rockstar
            .iter()
            .find(|p| p.identifier == format!("rockstar:{}", rockstar_name))
            .expect("Rockstar registration should be discovered");
        assert_eq!(row.source, "Rockstar Games");
        assert_eq!(row.location, rockstar_location);
        assert!(rockstar_install_present(&rockstar_name));
        assert_eq!(
            identifier_for_registration(
                "Polar Rockstar Fixture",
                &unique("RockstarArp"),
                "Rockstar Games",
                &rockstar_location,
                "",
            ),
            format!("rockstar:{}", rockstar_name)
        );

        // GOG Galaxy registration plus goggame-<id>.info metadata.
        let gog_id = fresh_numeric_id(r"Software\GOG.com\Games");
        let gog_dir = tmp.path().join("GOG Fixture Game");
        write_file(&gog_dir.join("goggame.exe"), "fixture");
        let gog_location = normalize_full_path(&gog_dir.to_string_lossy());
        write_file(
            &gog_dir.join(format!("goggame-{}.info", gog_id)),
            &format!(r#"{{"gameId": "{}", "name": "Polar GOG Fixture"}}"#, gog_id),
        );
        let _gog_key = RegTree::create(
            &format!(r"Software\GOG.com\Games\{}", gog_id),
            &[
                ("path", &gog_location),
                ("gameName", "Polar GOG Fixture"),
                ("exe", "goggame.exe"),
                ("buildId", "556677"),
            ],
        );
        let gog = scan_gog();
        let row = gog
            .iter()
            .find(|p| p.identifier == format!("gog:{}", gog_id))
            .expect("GOG registration should be discovered");
        assert_eq!(row.source, "GOG");
        assert_eq!(row.version, "556677");
        assert_eq!(row.location, gog_location);
        assert!(gog_install_present(&gog_id.to_string()));
        assert_eq!(
            identifier_for_registration(
                "Polar GOG Fixture",
                &format!("GOG Game {}", gog_id),
                "GOG.com",
                &gog_location,
                "",
            ),
            format!("gog:{}", gog_id)
        );
        // GOG verified payload fallback requires both uninstaller files.
        let gog_program = Program {
            location: gog_location.clone(),
            identifier: format!("gog:{}", gog_id),
            ..Program::empty("Polar GOG Fixture")
        };
        assert!(gog_payload_uninstaller(&gog_program).is_none());
        write_file(&gog_dir.join("unins000.exe"), "fixture");
        assert!(gog_payload_uninstaller(&gog_program).is_none());
        write_file(&gog_dir.join("unins000.dat"), "fixture");
        assert_eq!(
            gog_payload_uninstaller(&gog_program),
            Some(gog_dir.join("unins000.exe"))
        );
        // A second, unrelated info file makes the identity ambiguous.
        write_file(
            &gog_dir.join("goggame-123.info"),
            r#"{"gameId": "123"}"#,
        );
        assert!(gog_payload_uninstaller(&gog_program).is_none());
        assert_eq!(
            identifier_for_registration(
                "Polar GOG Fixture",
                &format!("GOG Game {}", gog_id),
                "GOG.com",
                &gog_location,
                "",
            ),
            ""
        );

        // EA app registration identified by game-specific installerdata.xml.
        let ea_product = format!("EA-FIXTURE-{}", TEST_SEQ.fetch_add(1, Ordering::Relaxed));
        let ea_dir = tmp.path().join("EA Fixture Game");
        write_file(&ea_dir.join("eagame.exe"), "fixture");
        write_file(
            &ea_dir.join(r"__Installer\installerdata.xml"),
            &format!("<DiPManifest><gameId>{}</gameId></DiPManifest>", ea_product),
        );
        let ea_location = normalize_full_path(&ea_dir.to_string_lossy());
        let ea_exe = ea_dir.join("eagame.exe");
        let ea_command = format!("\"{}\" /uninstall", ea_exe.to_string_lossy());
        let (ea_registration, ea_key_name) = arp_key(
            "EAFixture",
            &[
                ("DisplayName", "Polar EA Fixture"),
                ("Publisher", "Electronic Arts"),
                ("DisplayVersion", "3.4.5"),
                ("InstallLocation", &ea_location),
                ("DisplayIcon", &ea_exe.to_string_lossy()),
                ("UninstallString", &ea_command),
            ],
        );
        let ea_rows = scan_ea();
        let row = ea_rows
            .iter()
            .find(|p| p.identifier == format!("ea:{}", ea_product))
            .expect("EA registration should be discovered");
        assert_eq!(row.source, "EA");
        assert_eq!(row.publisher, "Electronic Arts");
        assert_eq!(row.version, "3.4.5");
        assert_eq!(row.location, ea_location);
        assert_eq!(row.uninstall, ea_command);
        assert!(row.registry_key.ends_with(&ea_key_name));
        assert_eq!(
            identifier_for_registration(
                "Polar EA Fixture",
                &ea_key_name,
                "Electronic Arts",
                &ea_location,
                &ea_command,
            ),
            format!("ea:{}", ea_product)
        );
        drop(ea_registration);
    }

    fn encode_varint(mut value: u64) -> Vec<u8> {
        let mut out = Vec::new();
        loop {
            let mut current = (value & 0x7f) as u8;
            value >>= 7;
            if value != 0 {
                current |= 0x80;
            }
            out.push(current);
            if value == 0 {
                break;
            }
        }
        out
    }

    fn pb_varint(field: u32, value: u64) -> Vec<u8> {
        let mut out = encode_varint(((field << 3) | 0) as u64);
        out.extend(encode_varint(value));
        out
    }

    fn pb_bytes(field: u32, bytes: &[u8]) -> Vec<u8> {
        let mut out = encode_varint(((field << 3) | 2) as u64);
        out.extend(encode_varint(bytes.len() as u64));
        out.extend_from_slice(bytes);
        out
    }

    fn battle_net_product(uid: &str, location: &str, installed_flag: u64) -> Vec<u8> {
        let settings = pb_bytes(1, location.as_bytes());
        let mut base_state = pb_varint(1, installed_flag);
        base_state.extend(pb_bytes(7, b"1.2.3.4"));
        let state = pb_bytes(1, &base_state);
        let mut product = pb_bytes(1, uid.as_bytes());
        product.extend(pb_bytes(2, b"FIXTURE"));
        product.extend(pb_bytes(3, &settings));
        product.extend(pb_bytes(4, &state));
        pb_bytes(1, &product)
    }

    #[test]
    fn battle_net_product_db_parsing_and_fail_closed_probe() {
        let tmp = TempDir::new("bnet");
        let game_dir = tmp.path().join("Diablo Fixture");
        write_file(&game_dir.join(".build.info"), "fixture");
        write_file(&game_dir.join("Diablo Fixture.exe"), "fixture");
        let location = normalize_full_path(&game_dir.to_string_lossy());
        let uid = unique("BattleNetUID");
        let db = tmp.path().join("product.db");

        fs::write(&db, battle_net_product(&uid, &location, 1)).unwrap();
        let rows = scan_battlenet_in(&db);
        assert_eq!(rows.len(), 1);
        assert_eq!(rows[0].identifier, format!("battlenet:{}", uid));
        assert_eq!(rows[0].source, "Battle.net");
        assert_eq!(rows[0].location, location);
        assert_eq!(rows[0].version, "1.2.3.4");
        assert_eq!(rows[0].name, "Diablo Fixture");
        assert!(rows[0].is_game && rows[0].is_launcher_game);
        assert_eq!(battlenet_present_in(&db, &uid, &location), Ok(true));

        // A cleared install bit hides the row from inventory, but the UID and
        // path still count as present evidence for removal verification.
        fs::write(&db, battle_net_product(&uid, &location, 0)).unwrap();
        assert!(scan_battlenet_in(&db).is_empty());
        assert_eq!(battlenet_present_in(&db, &uid, &location), Ok(true));

        // Missing and unrelated databases are absent; malformed data errors.
        assert_eq!(
            battlenet_present_in(&tmp.path().join("missing.db"), &uid, &location),
            Ok(false)
        );
        fs::write(&db, battle_net_product("OtherUid", &tmp.path().join("Other").to_string_lossy(), 1)).unwrap();
        assert_eq!(battlenet_present_in(&db, &uid, &location), Ok(false));
        fs::write(&db, [0x0a, 0x05, 0x01]).unwrap();
        assert!(battlenet_present_in(&db, &uid, &location).is_err());
        assert!(scan_battlenet_in(&db).is_empty());

        // ARP identifier from Blizzard's own --uid switch.
        let command = r#""C:\Program Files\Battle.net\Blizzard Uninstaller.exe" --uid=ABC_123-x"#;
        assert_eq!(
            identifier_for_registration("Fixture", "PolarBattleNetKey", "", &location, command),
            "battlenet:ABC_123-x"
        );
        let two_uids = r#"Blizzard Uninstaller.exe --uid=ONE --uid=TWO"#;
        assert_eq!(
            identifier_for_registration("Fixture", "PolarBattleNetKey", "", &location, two_uids),
            ""
        );
    }

    #[test]
    fn riot_discovery_metadata_presence_and_route_guards() {
        let tmp = TempDir::new("riot");
        let riot_root = tmp.path().join("Riot Games");
        let valorant = riot_root.join("valorant").join("live");
        write_file(
            &valorant.join("VALORANT-Win64-Shipping.exe"),
            "fixture",
        );
        let valorant_location = normalize_full_path(&valorant.to_string_lossy());

        // Protected shared components and TFT game mode must be ignored.
        let client_dir = riot_root.join("Riot Client");
        write_file(&client_dir.join("RiotClientServices.exe"), "fixture");
        let tft_dir = riot_root.join("teamfighttactics").join("live");
        write_file(&tft_dir.join("TFT.exe"), "fixture");

        let metadata = tmp.path().join("Metadata");
        let metadata_values = |location: &str, root: &str| {
            format!(
                "product_install_full_path: \"{}\"\nproduct_install_root: \"{}\"\n",
                location, root
            )
        };
        write_file(
            &metadata.join("valorant.live").join("valorant.live.product_settings.yaml"),
            &metadata_values(&valorant_location, &normalize_full_path(&riot_root.to_string_lossy())),
        );
        write_file(
            &metadata.join("Riot.Client.abc").join("valorant.live.product_settings.yaml"),
            &metadata_values(
                &normalize_full_path(&client_dir.to_string_lossy()),
                &normalize_full_path(&riot_root.to_string_lossy()),
            ),
        );
        write_file(
            &metadata.join("teamfighttactics.live").join("valorant.live.product_settings.yaml"),
            &metadata_values(
                &normalize_full_path(&tft_dir.to_string_lossy()),
                &normalize_full_path(&riot_root.to_string_lossy()),
            ),
        );
        let installs_json = tmp.path().join("RiotClientInstalls.json");
        let rows = scan_riot_with(&metadata, &installs_json, std::slice::from_ref(&riot_root));
        let root_key = path_key(&riot_root.to_string_lossy());
        let fixture_rows: Vec<&Program> = rows
            .iter()
            .filter(|p| path_key(&p.location).starts_with(&root_key))
            .collect();
        assert_eq!(fixture_rows.len(), 1, "unexpected Riot rows: {:?}", fixture_rows);
        let program = fixture_rows[0];
        assert_eq!(program.identifier, "riot:valorant");
        assert_eq!(program.name, "VALORANT");
        assert_eq!(program.location, valorant_location);
        assert_eq!(program.source, "Riot Games");
        assert!(program.uninstall.is_empty());
        assert!(riot_metadata_present_with(program, &metadata, &installs_json));

        // Association index also counts while its folder exists.
        let association_json = format!(
            "{{\"associated_client\":{{\"{}\":{{}}}}}}",
            valorant_location.replace('\\', "\\\\")
        );
        write_file(&installs_json, &association_json);
        fs::remove_file(
            metadata
                .join("valorant.live")
                .join("valorant.live.product_settings.yaml"),
        )
        .unwrap();
        assert!(riot_metadata_present_with(program, &metadata, &installs_json));
        fs::remove_file(&installs_json).unwrap();
        assert!(!riot_metadata_present_with(program, &metadata, &installs_json));

        // Once the folder is gone, stale metadata / association no longer
        // counts as a live install.
        write_file(
            &metadata.join("valorant.live").join("valorant.live.product_settings.yaml"),
            &metadata_values(&valorant_location, &normalize_full_path(&riot_root.to_string_lossy())),
        );
        write_file(&installs_json, &association_json);
        fs::remove_dir_all(&valorant).unwrap();
        assert!(!riot_metadata_present_with(program, &metadata, &installs_json));

        // Command parsing and protected component classification.
        assert_eq!(
            parse_riot_product_id(
                r#""C:\Riot Games\Riot Client\RiotClientServices.exe" --uninstall-product=VALORANT"#
            ),
            "valorant"
        );
        assert_eq!(
            parse_riot_product_id(r#"--uninstall-product="Teamfight Tactics" --x"#),
            "teamfighttactics"
        );
        assert!(riot_protected_component_name(
            "Riot Client",
            r"C:\Riot Games\Riot Client"
        ));
        assert!(riot_protected_component_name("Riot Vanguard", r"C:\Program Files\Riot Vanguard"));
        assert!(!riot_protected_component_name("VALORANT", &valorant_location));
        assert_eq!(
            identifier_for_registration(
                "VALORANT",
                "PolarRiotKey",
                "Riot Games",
                &valorant_location,
                r#""C:\Riot Games\Riot Client\RiotClientServices.exe" --uninstall-product=valorant"#,
            ),
            "riot:valorant"
        );
        assert_eq!(
            identifier_for_registration(
                "Riot Client",
                "PolarRiotClientKey",
                "Riot Games",
                r"C:\Riot Games\Riot Client",
                r#""C:\Riot Games\Riot Client\RiotClientServices.exe" --uninstall-product=riotclient"#,
            ),
            ""
        );
    }

    #[test]
    fn epic_discovery_identity_and_verification_across_manifest_index_and_egl_log() {
        let tmp = TempDir::new("epic");
        let ns = "a".repeat(32);
        let catalog = "b".repeat(32);
        let installation_id = "c".repeat(32);
        let app = "PolarEpicApp";

        let location = tmp.path().join("PolarEpicGame");
        write_file(&location.join("game.exe"), "fixture");
        let location_text = normalize_full_path(&location.to_string_lossy());
        let manifest_value = serde_json::json!({
            "DisplayName": "Polar Epic Fixture",
            "AppName": app,
            "CatalogNamespace": ns,
            "CatalogItemId": catalog,
            "InstallLocation": location_text,
            "LaunchExecutable": "game.exe",
            "AppVersionString": "1.0.0",
            "InstallSize": 123456u64
        });
        let manifest = tmp.path().join("manifests").join("fixture.item");
        write_file(&manifest, &manifest_value.to_string());
        let index = tmp.path().join("LauncherInstalled.dat");
        write_file(
            &index,
            &serde_json::json!({ "InstallationList": [manifest_value] }).to_string(),
        );

        let v2_location = tmp.path().join("PolarEpicV2");
        write_file(&v2_location.join("eglv2.exe"), "fixture");
        let v2_text = normalize_full_path(&v2_location.to_string_lossy());
        let magic_manifest = v2_location
            .join(".egstore")
            .join(format!("{}.manifest", installation_id));
        if let Some(parent) = magic_manifest.parent() {
            fs::create_dir_all(parent).unwrap();
        }
        fs::write(&magic_manifest, [0x0C, 0xC0, 0xBE, 0x44, 0, 0, 0, 0]).unwrap();
        let log = tmp.path().join("installations.jsonl");
        write_file(
            &log,
            &serde_json::json!({
                "installationId": installation_id,
                "complete": true,
                "dir": v2_text,
                "namespace": ns,
                "itemId": catalog,
                "artifactId": "PolarEpicV2",
                "launchExecutable": "eglv2.exe",
                "version": "2.0.0"
            })
            .to_string(),
        );

        // Index entries are accepted only when .egstore\*.mancpn agrees.
        let index_only = scan_epic_games_with(&[], std::slice::from_ref(&index), None);
        assert!(index_only.is_empty());
        write_file(
            &location.join(".egstore").join("fixture.mancpn"),
            &serde_json::json!({ "AppName": app }).to_string(),
        );
        let rows = scan_epic_games_with(
            std::slice::from_ref(&manifest),
            std::slice::from_ref(&index),
            Some(&log),
        );
        assert_eq!(rows.len(), 2, "rows: {:?}", rows);
        let program = rows
            .iter()
            .find(|p| p.location == location_text)
            .expect("manifest/index game missing");
        assert_eq!(program.identifier, format!("epic:{}", catalog));
        assert_eq!(program.source, "Epic Games");
        assert_eq!(program.publisher, "Epic Games");
        assert_eq!(program.version, "1.0.0");
        assert_eq!(program.app_id, app);
        assert_eq!(
            program.uninstall,
            format!(
                "com.epicgames.launcher://apps/{}:{}:{}?action=uninstall",
                ns, catalog, app
            )
        );
        let v2 = rows
            .iter()
            .find(|p| p.location == v2_text)
            .expect("EGL v2 game missing");
        assert_eq!(v2.identifier, format!("epic:{}", catalog));
        assert_eq!(v2.version, "2.0.0");
        assert_eq!(
            v2.uninstall,
            format!(
                "com.epicgames.launcher://apps/{}:{}:PolarEpicV2?action=uninstall",
                ns, catalog
            )
        );

        // Verification sees manifests, malformed manifests naming the product,
        // indexes, EGL logs and malformed log lines that mention the product.
        assert_eq!(
            epic_installation_present_with(
                program,
                Ok(vec![manifest.clone()]),
                &[],
                None
            ),
            Ok(true)
        );
        let broken_manifest = tmp.path().join("broken.item");
        write_file(
            &broken_manifest,
            &format!("{{\"CatalogItemId\":\"{}\", broken", catalog),
        );
        assert_eq!(
            epic_installation_present_with(
                program,
                Ok(vec![broken_manifest]),
                &[],
                None
            ),
            Ok(true)
        );
        assert_eq!(
            epic_installation_present_with(
                program,
                Ok(vec![]),
                std::slice::from_ref(&index),
                None
            ),
            Ok(true)
        );
        assert_eq!(
            epic_installation_present_with(v2, Ok(vec![]), &[], Some(&log)),
            Ok(true)
        );
        let bad_log = tmp.path().join("bad.jsonl");
        write_file(&bad_log, &format!("not-json {}", catalog));
        assert_eq!(
            epic_installation_present_with(program, Ok(vec![]), &[], Some(&bad_log)),
            Ok(true)
        );
        assert_eq!(
            epic_installation_present_with(
                program,
                Ok(vec![]),
                &[],
                None
            ),
            Ok(false)
        );
        assert!(epic_installation_present_with(program, Err("denied".into()), &[], None).is_err());

        // Wrong magic is not an EGL v2 installation manifest.
        let bad_magic = tmp.path().join("bad.manifest");
        fs::write(&bad_magic, [0u8; 4]).unwrap();
        let wrong_id = "d".repeat(32);
        let wrong_dir = tmp.path().join("WrongMagic");
        fs::create_dir_all(wrong_dir.join(".egstore")).unwrap();
        fs::write(wrong_dir.join(".egstore").join(format!("{}.manifest", wrong_id)), [0u8; 4]).unwrap();
        assert!(!epic_manifest_magic_present(
            &wrong_dir.to_string_lossy(),
            &wrong_id
        ));
        assert!(epic_manifest_magic_present(&v2_text, &installation_id));

        // ARP identity from the launcher protocol URI.
        let valid_uri = format!(
            "com.epicgames.launcher://apps/{}:{}:{}?action=uninstall",
            ns, catalog, app
        );
        assert_eq!(
            identifier_for_registration("Epic Fixture", "PolarEpicKey", "", &location_text, &valid_uri),
            format!("epic:{}", catalog)
        );
        let invalid_uri = format!(
            "com.epicgames.launcher://apps/{}:{}:{}:extra?action=uninstall",
            ns, catalog, app
        );
        assert_eq!(
            identifier_for_registration("Epic Fixture", "PolarEpicKey", "", &location_text, &invalid_uri),
            ""
        );
        let _ = bad_magic;
    }

    #[test]
    fn protocol_registration_is_read_from_user_classes() {
        let scheme = unique("polarfixtureproto").to_ascii_lowercase();
        assert!(!protocol_registered(&scheme));
        let key = RegTree::create(
            &format!(r"Software\Classes\{}\shell\open\command", scheme),
            &[("", "\"C:\\Windows\\System32\\notepad.exe\" \"%1\"")],
        );
        assert!(protocol_registered(&scheme));
        assert!(!protocol_registered("not a scheme"));
        drop(key);
        assert!(!protocol_registered(&scheme));
    }
}
