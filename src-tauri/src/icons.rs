//! Real program icon extraction for the Deep Uninstaller.
//!
//! Mirrors the WPF edition's `LocalIconSources` / `LocalIconDecoder` chain:
//! registered DisplayIcon, Steam's own executable, main executables inside the
//! install folder, the uninstaller executable, MSI cached icons (ProductIcon /
//! DisplayIcon registry values and `%WINDIR%\Installer\{ProductCode}\*.ico`),
//! Microsoft Store manifest logo variants, inventory icon candidates and a
//! final shell lookup. Runtimes/components without a real vendor logo get the
//! neutral component chip instead of a letter badge.

use std::collections::{HashMap, HashSet, VecDeque};
use std::ffi::c_void;
use std::fs;
use std::path::{Path, PathBuf};
use std::sync::{Mutex, OnceLock};

use serde::{Deserialize, Serialize};
use winreg::enums::{
    HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_READ, KEY_WOW64_32KEY, KEY_WOW64_64KEY,
};
use winreg::RegKey;

#[derive(Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ProgramIcon {
    pub data_url: Option<String>,
    pub tone: Option<String>,
    #[serde(default)]
    pub component: bool,
}

impl ProgramIcon {
    fn none() -> Self {
        Self {
            data_url: None,
            tone: None,
            component: false,
        }
    }
    fn neutral() -> Self {
        Self {
            data_url: None,
            tone: None,
            component: true,
        }
    }
    fn from_data_url(data_url: String) -> Self {
        Self {
            data_url: Some(data_url),
            tone: None,
            component: false,
        }
    }
}

#[derive(Deserialize, Default, Clone)]
#[serde(rename_all = "camelCase", default)]
pub struct IconRequest {
    pub name: String,
    pub location: String,
    pub icon_path: String,
    pub icon_candidates: Vec<String>,
    pub uninstall: String,
    pub source: String,
    pub identifier: String,
    pub registry_key: String,
    pub registry_subkey: String,
    pub package_full_name: String,
    pub is_game: bool,
    pub publisher: String,
}

impl IconRequest {
    /// Builds the same icon request the Deep Uninstaller page sends, so a
    /// history icon can be captured before the program files are removed.
    pub fn for_program(program: &crate::models::Program) -> Self {
        Self {
            name: program.name.clone(),
            location: program.location.clone(),
            icon_path: program.icon_path.clone(),
            icon_candidates: program.icon_candidates.clone(),
            uninstall: program.uninstall.clone(),
            source: program.source.clone(),
            identifier: program.identifier.clone(),
            registry_key: program.registry_key.clone(),
            registry_subkey: program.registry_subkey.clone(),
            package_full_name: program.package_full_name.clone(),
            is_game: program.is_game,
            publisher: program.publisher.clone(),
        }
    }
}

#[repr(C)]
struct IconInfo {
    f_icon: i32,
    x_hotspot: u32,
    y_hotspot: u32,
    hbm_mask: *mut c_void,
    hbm_color: *mut c_void,
}

#[repr(C)]
struct BitmapHeader {
    bi_size: u32,
    bi_width: i32,
    bi_height: i32,
    bi_planes: u16,
    bi_bit_count: u16,
    bi_compression: u32,
    bi_size_image: u32,
    bi_x_pels: i32,
    bi_y_pels: i32,
    bi_clr_used: u32,
    bi_clr_important: u32,
}

#[repr(C)]
struct ShFileInfoW {
    hicon: *mut c_void,
    i_icon: i32,
    dw_attributes: u32,
    sz_display_name: [u16; 260],
    sz_type_name: [u16; 80],
}

#[link(name = "user32")]
unsafe extern "system" {
    fn PrivateExtractIconsW(
        lpsz_file: *const u16,
        n_icon_index: i32,
        cx_icon: i32,
        cy_icon: i32,
        phicon: *mut *mut c_void,
        piconid: *mut u32,
        n_icons: u32,
        flags: u32,
    ) -> u32;
    fn LoadImageW(
        hinst: *mut c_void,
        name: *const u16,
        typ: u32,
        cx: i32,
        cy: i32,
        flags: u32,
    ) -> *mut c_void;
    fn DestroyIcon(hicon: *mut c_void) -> i32;
    fn GetIconInfo(hicon: *mut c_void, info: *mut IconInfo) -> i32;
}

#[link(name = "shell32")]
unsafe extern "system" {
    fn ExtractIconExW(
        lpsz_file: *const u16,
        n_icon_index: i32,
        phicon_large: *mut *mut c_void,
        phicon_small: *mut *mut c_void,
        n_icons: u32,
    ) -> u32;
    fn SHGetFileInfoW(
        psz_path: *const u16,
        dw_file_attributes: u32,
        psfi: *mut ShFileInfoW,
        cb_file_info: u32,
        u_flags: u32,
    ) -> usize;
}

#[link(name = "gdi32")]
unsafe extern "system" {
    fn CreateCompatibleDC(hdc: *mut c_void) -> *mut c_void;
    fn DeleteDC(hdc: *mut c_void) -> i32;
    fn GetDIBits(
        hdc: *mut c_void,
        hbm: *mut c_void,
        start: u32,
        c_lines: u32,
        bits: *mut c_void,
        bmi: *mut BitmapHeader,
        usage: u32,
    ) -> i32;
    fn DeleteObject(ho: *mut c_void) -> i32;
}

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetLastError() -> u32;
}

fn wide(path: &str) -> Vec<u16> {
    use std::os::windows::ffi::OsStrExt;
    std::ffi::OsStr::new(path)
        .encode_wide()
        .chain(std::iter::once(0))
        .collect()
}

fn cache() -> &'static Mutex<HashMap<String, ProgramIcon>> {
    static CACHE: OnceLock<Mutex<HashMap<String, ProgramIcon>>> = OnceLock::new();
    CACHE.get_or_init(|| Mutex::new(HashMap::new()))
}

pub fn program_icon(req: &IconRequest) -> ProgramIcon {
    let key = format!(
        "{}|{}|{}|{}|{}|{}",
        req.icon_path, req.location, req.name, req.uninstall, req.identifier, req.source
    );
    if let Ok(map) = cache().lock() {
        if let Some(found) = map.get(&key) {
            return found.clone();
        }
    }
    let result = extract_program_icon(req);
    if let Some(data) = result.data_url.as_deref() {
        remember_program_icon(req, data);
    }
    if let Ok(mut map) = cache().lock() {
        if map.len() > 2048 {
            map.clear();
        }
        map.insert(key, result.clone());
    }
    result
}

fn valid_icon_url(data: &str) -> bool {
    data.starts_with("data:image/") && data.len() > 32 && data.len() <= 512 * 1024
}

fn icon_cache_token(value: &str) -> String {
    value
        .chars()
        .filter(|c| c.is_alphanumeric())
        .flat_map(|c| c.to_lowercase())
        .collect()
}

fn icon_cache_keys(identifier: &str, name: &str) -> Vec<String> {
    let mut keys: Vec<String> = Vec::new();
    let id = identifier.trim().to_ascii_lowercase();
    if !id.is_empty() {
        keys.push(format!("id:{id}"));
    }
    let normalized = icon_cache_token(name);
    if normalized.len() >= 2 {
        keys.push(format!("name:{normalized}"));
    }
    keys
}

fn icon_cache_file() -> PathBuf {
    crate::util::app_data_dir().join("icon-cache.json")
}

fn icon_cache_state() -> &'static Mutex<Option<HashMap<String, String>>> {
    static STATE: OnceLock<Mutex<Option<HashMap<String, String>>>> = OnceLock::new();
    STATE.get_or_init(|| Mutex::new(None))
}

fn ensure_icon_cache(guard: &mut Option<HashMap<String, String>>) -> &mut HashMap<String, String> {
    if guard.is_none() {
        let loaded = fs::read_to_string(icon_cache_file())
            .ok()
            .and_then(|raw| serde_json::from_str::<HashMap<String, String>>(&raw).ok())
            .unwrap_or_default();
        *guard = Some(loaded);
    }
    guard.as_mut().expect("icon cache initialized")
}

/// Remembers every resolved program logo on disk. This keeps the real logo
/// available even when a history entry was saved by an older build that did
/// not embed the icon, or when the source files disappear before cleanup.
fn remember_program_icon(req: &IconRequest, data_url: &str) {
    if !valid_icon_url(data_url) {
        return;
    }
    let keys = icon_cache_keys(&req.identifier, &req.name);
    if keys.is_empty() {
        return;
    }
    let Ok(mut guard) = icon_cache_state().lock() else {
        return;
    };
    let map = ensure_icon_cache(&mut guard);
    let mut changed = false;
    for key in keys {
        if map.get(&key).map(|existing| existing == data_url) != Some(true) {
            map.insert(key, data_url.to_string());
            changed = true;
        }
    }
    if !changed {
        return;
    }
    if let Ok(raw) = serde_json::to_string(map) {
        let _ = crate::util::atomic_write(&icon_cache_file(), &raw);
    }
}

fn cached_program_icon(identifier: &str, name: &str) -> Option<String> {
    let keys = icon_cache_keys(identifier, name);
    if keys.is_empty() {
        return None;
    }
    let mut guard = icon_cache_state().lock().ok()?;
    let map = ensure_icon_cache(&mut guard);
    for key in keys {
        if let Some(data) = map.get(&key) {
            if valid_icon_url(data) {
                return Some(data.clone());
            }
        }
    }
    None
}

/// Steam library-cache artwork paths for an AppID (the game folder may already
/// be gone after uninstall, but Steam keeps its cached icon/logo images).
pub(crate) fn steam_icon_candidates(app_id: &str) -> Vec<String> {
    let app = app_id.trim();
    if app.is_empty() || !app.chars().all(|c| c.is_ascii_digit()) {
        return Vec::new();
    }
    let mut out: Vec<String> = Vec::new();
    let mut push_file = |path: PathBuf| {
        if path.is_file() {
            let text = path.to_string_lossy().to_string();
            if !out.iter().any(|existing| existing.eq_ignore_ascii_case(&text)) {
                out.push(text);
            }
        }
    };
    for library in crate::inventory::steam_library_dirs() {
        for cache in [
            library.join("appcache").join("librarycache"),
            library.join("steamapps").join("librarycache"),
        ] {
            for name in [
                format!("{app}_icon.jpg"),
                format!("{app}_logo.png"),
                format!("{app}_header.jpg"),
                format!("{app}_library_600x900.jpg"),
                format!("{app}_hero.jpg"),
                format!("{app}/icon.jpg"),
                format!("{app}/icon.png"),
            ] {
                push_file(cache.join(name));
            }
            let per_game = cache.join(app);
            if per_game.is_dir() {
                let mut files: Vec<PathBuf> = Vec::new();
                if let Ok(entries) = fs::read_dir(&per_game) {
                    for entry in entries.flatten() {
                        let path = entry.path();
                        if !path.is_file() {
                            continue;
                        }
                        let is_image = path
                            .extension()
                            .and_then(|e| e.to_str())
                            .map(|e| {
                                matches!(
                                    e.to_ascii_lowercase().as_str(),
                                    "png" | "jpg" | "jpeg" | "ico"
                                )
                            })
                            .unwrap_or(false);
                        if is_image {
                            files.push(path);
                        }
                    }
                }
                // Files named "icon" first, then stable alphabetical order.
                files.sort_by(|a, b| {
                    let a_icon = a
                        .file_name()
                        .map(|n| n.to_string_lossy().to_ascii_lowercase().contains("icon"))
                        .unwrap_or(false);
                    let b_icon = b
                        .file_name()
                        .map(|n| n.to_string_lossy().to_ascii_lowercase().contains("icon"))
                        .unwrap_or(false);
                    b_icon
                        .cmp(&a_icon)
                        .then_with(|| a.file_name().cmp(&b.file_name()))
                });
                for file in files.into_iter().take(32) {
                    push_file(file);
                }
            }
        }
    }
    out
}

fn history_icon_request(entry: &crate::models::HistoryEntry) -> IconRequest {
    let mut request = IconRequest {
        name: entry.name.clone(),
        location: entry.location.clone(),
        identifier: entry.identifier.clone(),
        source: entry.source.clone(),
        publisher: entry.publisher.clone(),
        ..Default::default()
    };
    let identifier = entry.identifier.trim();
    let lower = identifier.to_ascii_lowercase();
    if let Some(app_id) = lower.strip_prefix("steam:") {
        request.icon_candidates = steam_icon_candidates(app_id);
    }
    request
}

fn ps_literal(value: &str) -> String {
    format!("'{}'", value.replace('\'', "''").replace(['\r', '\n'], " "))
}

/// Finds Start Menu / Desktop shortcuts with the same application name and
/// extracts their icon/target paths. Recovers logos for older history entries
/// whose installed files are already gone but whose shortcut still exists.
fn shortcut_icon_candidates(entry: &crate::models::HistoryEntry) -> Vec<String> {
    let target = icon_cache_token(&entry.name);
    if target.len() < 4 {
        return Vec::new();
    }
    let mut roots = crate::util::desktop_dirs();
    roots.extend(crate::util::start_menu_program_dirs());
    let mut matches: Vec<(i32, PathBuf)> = Vec::new();
    for root in roots {
        for item in walkdir::WalkDir::new(&root)
            .max_depth(6)
            .follow_links(false)
            .into_iter()
            .flatten()
        {
            if !item.file_type().is_file() {
                continue;
            }
            let path = item.path();
            if path.extension().map(|e| e.to_string_lossy().to_lowercase()).as_deref() != Some("lnk") {
                continue;
            }
            let stem = path
                .file_stem()
                .map(|s| s.to_string_lossy().to_string())
                .unwrap_or_default();
            let normalized = icon_cache_token(&stem);
            let score = if normalized == target {
                100
            } else if normalized.starts_with(&target) && normalized.len() <= target.len() + 12 {
                70
            } else if target.len() >= 6 && normalized.contains(&target) {
                55
            } else {
                continue;
            };
            matches.push((score, path.to_path_buf()));
        }
    }
    matches.sort_by(|a, b| {
        b.0.cmp(&a.0)
            .then_with(|| a.1.as_os_str().len().cmp(&b.1.as_os_str().len()))
    });
    matches.truncate(8);
    if matches.is_empty() {
        return Vec::new();
    }
    let mut script = String::from(
        "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; $sh=New-Object -ComObject WScript.Shell; $out=@(); ",
    );
    for (_, path) in &matches {
        let literal = ps_literal(&path.to_string_lossy());
        script.push_str(&format!(
            "try{{$s=$sh.CreateShortcut({literal});$out+=[pscustomobject]@{{target=$s.TargetPath;icon=$s.IconLocation}}}}catch{{}};"
        ));
    }
    script.push_str("if($out.Count -eq 0){''}else{$out|ConvertTo-Json -Compress -Depth 3}");
    let Ok((code, stdout, _)) = crate::util::run_powershell(&script, 8000) else {
        return Vec::new();
    };
    if code != 0 {
        return Vec::new();
    }
    let trimmed = stdout.trim();
    if trimmed.is_empty() {
        return Vec::new();
    }
    let Ok(value) = serde_json::from_str::<serde_json::Value>(trimmed) else {
        return Vec::new();
    };
    let items: Vec<serde_json::Value> = match value {
        serde_json::Value::Array(list) => list,
        serde_json::Value::Object(_) => vec![value],
        _ => Vec::new(),
    };
    let mut out: Vec<String> = Vec::new();
    let mut push = |raw: &str| {
        let value = raw.trim().trim_matches('"').to_string();
        if value.is_empty() || value.starts_with(',') {
            return;
        }
        if !out.iter().any(|existing| existing.eq_ignore_ascii_case(&value)) {
            out.push(value);
        }
    };
    for item in items {
        if let Some(icon) = item.get("icon").and_then(|v| v.as_str()) {
            push(icon);
        }
        if let Some(target) = item.get("target").and_then(|v| v.as_str()) {
            push(target);
        }
    }
    out
}

/// Recovers a logo from a still-downloaded installer or icon file whose name
/// matches the removed application (for example `DiscordCanarySetup.exe`).
fn installer_icon_candidates(entry: &crate::models::HistoryEntry) -> Vec<String> {
    let target = icon_cache_token(&entry.name);
    if target.len() < 3 {
        return Vec::new();
    }
    let mut dirs = crate::util::download_dirs();
    dirs.extend(crate::util::desktop_dirs());
    let mut seen_dirs: Vec<String> = Vec::new();
    let mut scored: Vec<(i32, String)> = Vec::new();
    let mut scanned = 0usize;
    for dir in dirs {
        let key = dir.to_string_lossy().to_lowercase();
        if seen_dirs.contains(&key) {
            continue;
        }
        seen_dirs.push(key);
        if !dir.is_dir() {
            continue;
        }
        for item in walkdir::WalkDir::new(&dir)
            .max_depth(2)
            .follow_links(false)
            .into_iter()
            .flatten()
        {
            scanned += 1;
            if scanned > 4000 {
                break;
            }
            if !item.file_type().is_file() {
                continue;
            }
            let path = item.path();
            let extension = path
                .extension()
                .and_then(|e| e.to_str())
                .map(|e| e.to_ascii_lowercase())
                .unwrap_or_default();
            let media = matches!(extension.as_str(), "ico" | "png" | "jpg" | "jpeg" | "webp");
            if !media && extension != "exe" {
                continue;
            }
            let stem = path
                .file_stem()
                .and_then(|s| s.to_str())
                .unwrap_or("");
            let normalized = icon_cache_token(stem);
            if normalized.is_empty() {
                continue;
            }
            let score = if media {
                if normalized == target {
                    115
                } else if normalized.starts_with(&target) || normalized.contains(&target) {
                    80
                } else {
                    continue;
                }
            } else {
                let setup = normalized.contains("setup")
                    || normalized.contains("install")
                    || normalized.contains("installer")
                    || normalized.contains("online");
                if normalized == target {
                    90
                } else if normalized.starts_with(&target) && setup {
                    100
                } else if normalized.contains(&target) && setup {
                    80
                } else {
                    continue;
                }
            };
            scored.push((score, path.to_string_lossy().to_string()));
        }
    }
    scored.sort_by(|a, b| b.0.cmp(&a.0).then_with(|| a.1.len().cmp(&b.1.len())));
    let mut out: Vec<String> = Vec::new();
    for (_, path) in scored {
        if !out.iter().any(|existing| existing.eq_ignore_ascii_case(&path)) {
            out.push(path);
        }
        if out.len() >= 6 {
            break;
        }
    }
    out
}

fn icon_data_from_candidate_path(raw: &str) -> Option<String> {
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return None;
    }
    let (path, index) = match parse_display_icon(trimmed) {
        Some(value) => value,
        None => {
            let plain = trimmed.trim_matches('"');
            if is_fully_qualified(plain) && Path::new(plain).exists() {
                (plain.to_string(), 0)
            } else {
                return None;
            }
        }
    };
    if !Path::new(&path).exists() {
        return None;
    }
    let candidate = Candidate {
        path: path.clone(),
        index,
        kind: SourceKind::Registry,
        shell: false,
    };
    let decoded = decode_candidate(&candidate)
        .and_then(|icon| icon.data_url)
        .filter(|data| valid_icon_url(data));
    if let Some(data) = decoded {
        return Some(data);
    }
    let shell = extract_shell_icon(&path);
    shell.data_url.filter(|data| valid_icon_url(data))
}

fn resolve_history_icon_data(entry: &crate::models::HistoryEntry) -> Option<String> {
    if let Some(data) = cached_program_icon(&entry.identifier, &entry.name) {
        return Some(data);
    }
    let request = history_icon_request(entry);
    let icon = extract_program_icon(&request);
    if let Some(data) = icon.data_url.as_deref().filter(|d| valid_icon_url(d)) {
        remember_program_icon(&request, data);
        return Some(data.to_string());
    }
    for raw in shortcut_icon_candidates(entry)
        .into_iter()
        .chain(installer_icon_candidates(entry))
    {
        if let Some(data) = icon_data_from_candidate_path(&raw) {
            remember_program_icon(&request, &data);
            return Some(data);
        }
    }
    None
}

/// Resolves the logo for a history entry: uses the snapshot saved at removal
/// time, the persistent icon cache, cached Steam artwork / remaining files,
/// matching shortcuts, or a matching downloaded installer; persists the result
/// so later launches show it immediately.
pub fn history_icon(operation_id: &str) -> ProgramIcon {
    if operation_id.trim().is_empty() {
        return ProgramIcon::none();
    }
    let entries = crate::store::load_history();
    let Some(entry) = entries
        .into_iter()
        .find(|e| e.operation_id == operation_id)
    else {
        return ProgramIcon::none();
    };
    if let Some(data) = entry.icon_data_url.as_deref().filter(|d| valid_icon_url(d)) {
        return ProgramIcon::from_data_url(data.to_string());
    }
    match resolve_history_icon_data(&entry) {
        Some(data) => {
            crate::store::replace_history_icon(&entry.operation_id, &data);
            ProgramIcon::from_data_url(data)
        }
        None => ProgramIcon::none(),
    }
}

/// Captures the real logo before removal with the full fallback chain, so every
/// program and game removed from now on keeps its logo in Recent Uninstalls.
pub(crate) fn capture_program_icon(program: &crate::models::Program) -> Option<String> {
    let request = IconRequest::for_program(program);
    let icon = program_icon(&request);
    if let Some(data) = icon.data_url.as_deref().filter(|d| valid_icon_url(d)) {
        return Some(data.to_string());
    }
    if let Some(data) = cached_program_icon(&program.identifier, &program.name) {
        return Some(data);
    }
    let provisional = crate::models::HistoryEntry {
        operation_id: String::new(),
        name: program.name.clone(),
        publisher: program.publisher.clone(),
        source: program.source.clone(),
        identifier: program.identifier.clone(),
        location: program.location.clone(),
        size_bytes: None,
        removed_at: String::new(),
        message: String::new(),
        leftovers_bytes: 0,
        icon_data_url: None,
    };
    for raw in shortcut_icon_candidates(&provisional)
        .into_iter()
        .chain(installer_icon_candidates(&provisional))
    {
        if let Some(data) = icon_data_from_candidate_path(&raw) {
            remember_program_icon(&request, &data);
            return Some(data);
        }
    }
    None
}

fn shell_cache() -> &'static Mutex<HashMap<String, ProgramIcon>> {
    static CACHE: OnceLock<Mutex<HashMap<String, ProgramIcon>>> = OnceLock::new();
    CACHE.get_or_init(|| Mutex::new(HashMap::new()))
}

/// Shell icon for any file-system entry (folders, files, drives), mirroring
/// WPF ProgramIconService.LoadAsync: SHGetFileInfo for folders/other files and
/// ExtractIconEx for executables/libraries, rendered as a cached PNG data URL.
pub fn shell_icon(path: &str) -> ProgramIcon {
    let key = path.trim().trim_matches('"').to_string();
    if key.is_empty() {
        return ProgramIcon::none();
    }
    if let Ok(map) = shell_cache().lock() {
        if let Some(found) = map.get(&key) {
            return found.clone();
        }
    }
    let result = extract_shell_icon(&key);
    if let Ok(mut map) = shell_cache().lock() {
        if map.len() > 4096 {
            map.clear();
        }
        map.insert(key, result.clone());
    }
    result
}

fn extract_shell_icon(path: &str) -> ProgramIcon {
    let p = Path::new(path);
    if !p.exists() {
        return ProgramIcon::none();
    }
    let lower = path.to_ascii_lowercase();
    if let Some(mime) = image_mime(&lower) {
        if let Ok(bytes) = fs::read(p) {
            if !bytes.is_empty() && bytes.len() < 16 * 1024 * 1024 {
                return ProgramIcon {
                    data_url: Some(format!("data:{};base64,{}", mime, base64_encode(&bytes))),
                    tone: None,
                    component: false,
                };
            }
        }
    }
    if lower.ends_with(".exe") || lower.ends_with(".dll") {
        if let Some(png) = extract_icon_png(path, 0) {
            return png;
        }
    }
    if let Some((rgba, width, height)) = shell_file_rgba(path) {
        return png_icon(rgba, width, height);
    }
    ProgramIcon::none()
}

fn png_icon(rgba: Vec<u8>, width: u32, height: u32) -> ProgramIcon {
    let tone = dominant_tone(&rgba);
    let png = encode_png(width, height, &rgba);
    ProgramIcon {
        data_url: Some(format!("data:image/png;base64,{}", base64_encode(&png))),
        tone: Some(tone),
        component: false,
    }
}

fn raw_image_icon(mime: &str, bytes: &[u8]) -> ProgramIcon {
    ProgramIcon {
        data_url: Some(format!("data:{};base64,{}", mime, base64_encode(bytes))),
        tone: None,
        component: false,
    }
}

fn image_mime(lower: &str) -> Option<&'static str> {
    if lower.ends_with(".png") {
        Some("image/png")
    } else if lower.ends_with(".jpg") || lower.ends_with(".jpeg") {
        Some("image/jpeg")
    } else if lower.ends_with(".webp") {
        Some("image/webp")
    } else if lower.ends_with(".gif") {
        Some("image/gif")
    } else if lower.ends_with(".bmp") {
        Some("image/bmp")
    } else {
        None
    }
}

// ---------------------------------------------------------------------------
// Candidate sources (WPF LocalIconSources.Candidates order)
// ---------------------------------------------------------------------------

#[derive(Clone, Copy, PartialEq, Eq)]
enum SourceKind {
    Registry,
    Executable,
    Uninstaller,
    Msi,
    Store,
    Shell,
}

struct Candidate {
    path: String,
    index: i32,
    kind: SourceKind,
    shell: bool,
}

fn is_fully_qualified(path: &str) -> bool {
    let bytes = path.as_bytes();
    if bytes.len() >= 3
        && bytes[0].is_ascii_alphabetic()
        && bytes[1] == b':'
        && (bytes[2] == b'\\' || bytes[2] == b'/')
    {
        return true;
    }
    path.starts_with("\\\\")
}

/// WPF `LocalIconSources.TryParseDisplayIcon`: expands `%VARS%`, takes the
/// trailing `,index`, removes quotes and rejects relative/UNC/network paths.
fn parse_display_icon(input: &str) -> Option<(String, i32)> {
    if input.trim().is_empty()
        || input.contains('\r')
        || input.contains('\n')
        || input.contains('\0')
    {
        return None;
    }
    let expanded = crate::util::expand_env(input.trim());
    let mut value = expanded.trim().to_string();
    let mut index = 0i32;
    let trimmed = value.trim_end();
    if let Some(comma) = trimmed.rfind(',') {
        let suffix = trimmed[comma + 1..].trim();
        if !suffix.is_empty() && suffix.parse::<i32>().is_ok() {
            index = suffix.parse::<i32>().unwrap_or(0);
            value = trimmed[..comma].to_string();
        }
    }
    let value = value.trim().trim_matches('"').trim();
    if value.is_empty() || !is_fully_qualified(value) || value.starts_with("\\\\") {
        return None;
    }
    // Network shares and mapped network drives are rejected by WPF.
    let bytes = value.as_bytes();
    if bytes.len() >= 2 && bytes[1] == b':' {
        let drive = format!("{}:\\", (bytes[0] as char).to_ascii_uppercase());
        if !Path::new(&drive).exists() {
            return None;
        }
    }
    Some((value.to_string(), index))
}

fn executable_from_command(input: &str) -> String {
    let expanded = crate::util::expand_env(input.trim());
    let text = expanded.trim();
    if let Some(rest) = text.strip_prefix('"') {
        if let Some(end) = rest.find('"') {
            return rest[..end].to_string();
        }
        return rest.to_string();
    }
    let lower = text.to_ascii_lowercase();
    for ext in [".exe", ".ico", ".dll"] {
        if let Some(pos) = lower.find(ext) {
            return text[..pos + ext.len()].trim().to_string();
        }
    }
    String::new()
}

fn within(child: &str, parent: &str) -> bool {
    let c = child.trim_end_matches(['\\', '/']);
    let p = parent.trim_end_matches(['\\', '/']);
    if c.is_empty() || p.is_empty() || c.len() < p.len() {
        return false;
    }
    c[..p.len()].eq_ignore_ascii_case(p)
        && (c.len() == p.len() || matches!(c.as_bytes().get(p.len()), Some(b'\\') | Some(b'/')))
}

fn normalize_root(location: &str) -> String {
    let value = crate::util::expand_env(location.trim().trim_matches('"'))
        .replace('/', "\\")
        .trim()
        .to_string();
    if !is_fully_qualified(&value) || value.starts_with("\\\\") {
        return String::new();
    }
    let mut path = value;
    while path.len() > 3 && path.ends_with('\\') {
        path.pop();
    }
    path
}

fn dir_env(name: &str) -> String {
    std::env::var(name).unwrap_or_default()
}

fn main_image(stem: &str) -> bool {
    let s = stem.to_ascii_lowercase();
    if s.is_empty() {
        return false;
    }
    if s.contains("crashhandler") {
        return false;
    }
    const EXCLUDED_PREFIXES: &[&str] = &[
        "unins",
        "uninstall",
        "setup",
        "install",
        "update",
        "helper",
        "crash",
        "msiexec",
        "rundll32",
    ];
    !EXCLUDED_PREFIXES.iter().any(|prefix| s.starts_with(prefix))
}

fn exe_stem(path: &Path) -> String {
    path.file_stem()
        .and_then(|s| s.to_str())
        .unwrap_or("")
        .to_string()
}

/// WPF `LocalIconSources.MainExecutables`: breadth-first scan of the install
/// folder, scored by matching the product's normalized name.
fn main_executables(location: &str, name: &str) -> Vec<String> {
    let root = normalize_root(location);
    if root.is_empty() || !Path::new(&root).is_dir() {
        return Vec::new();
    }
    let root_path = Path::new(&root);
    let mut found: Vec<String> = Vec::new();
    let mut queue: VecDeque<(PathBuf, u8)> = VecDeque::new();
    queue.push_back((root_path.to_path_buf(), 0));
    let mut folders = 0usize;
    while let Some((dir, depth)) = queue.pop_front() {
        folders += 1;
        if folders > 48 {
            break;
        }
        let meta = match fs::symlink_metadata(&dir) {
            Ok(m) => m,
            Err(_) => continue,
        };
        if meta.file_type().is_symlink() {
            continue;
        }
        if let Ok(entries) = fs::read_dir(&dir) {
            for entry in entries.flatten().take(if depth == 0 { 2048 } else { 512 }) {
                let p = entry.path();
                let is_file = entry.file_type().map(|t| t.is_file()).unwrap_or(false);
                if !is_file {
                    continue;
                }
                if p.extension()
                    .and_then(|e| e.to_str())
                    .map(|e| e.eq_ignore_ascii_case("exe"))
                    .unwrap_or(false)
                {
                    let stem = exe_stem(&p);
                    if main_image(&stem) {
                        found.push(p.to_string_lossy().to_string());
                        if found.len() >= 4096 {
                            break;
                        }
                    }
                }
            }
        }
        if depth < 3 {
            if let Ok(dirs) = fs::read_dir(&dir) {
                let mut count = 0usize;
                for entry in dirs.flatten() {
                    if count >= 16 {
                        break;
                    }
                    let is_dir = entry.file_type().map(|t| t.is_dir()).unwrap_or(false);
                    if is_dir {
                        let p = entry.path();
                        if let Ok(m) = fs::symlink_metadata(&p) {
                            if m.file_type().is_symlink() {
                                continue;
                            }
                        }
                        queue.push_back((p, depth + 1));
                        count += 1;
                    }
                }
            }
        }
    }
    let product = crate::inventory::normalize_product(name);
    let shared = {
        let windows = dir_env("WINDIR");
        let pf = dir_env("ProgramFiles");
        let pf86 = dir_env("ProgramFiles(x86)");
        let profile = dir_env("USERPROFILE");
        let pd = dir_env("ProgramData");
        let drive_root = root.len() == 3 && root.ends_with(":\\");
        drive_root
            || [windows, pf, pf86, profile, pd]
                .iter()
                .any(|parent| !parent.is_empty() && within(&root, parent))
    };
    let mut scored: Vec<(i32, usize, String)> = Vec::new();
    for file in found {
        let stem = crate::inventory::normalize_product(&exe_stem(Path::new(&file)));
        if stem.is_empty() {
            continue;
        }
        let mut score = if !product.is_empty() && stem == product {
            1000
        } else if product.len() > stem.len()
            && stem.len() > 2
            && product.to_ascii_lowercase().contains(&stem.to_ascii_lowercase())
        {
            400
        } else {
            0
        };
        if score == 0 {
            // FileVersionInfo fallback is handled lazily by matching the file's
            // version resource through the shell metadata is unavailable here.
        }
        if shared && score <= 0 {
            continue;
        }
        if shared {
            score = score.max(1);
        }
        let len = file.len();
        scored.push((score, len, file));
    }
    scored.sort_by(|a, b| b.0.cmp(&a.0).then_with(|| a.1.cmp(&b.1)));
    let mut out = Vec::new();
    let mut seen = HashSet::new();
    for (_, _, file) in scored {
        let key = file.to_ascii_lowercase();
        if seen.insert(key) {
            out.push(file);
            if out.len() >= 24 {
                break;
            }
        }
    }
    out
}

/// WPF `IconSourceGuard.LauncherExecutable`: Valve's exact Steam client path.
fn steam_executable(name: &str) -> String {
    if crate::inventory::normalize_product(name) != "steam" {
        return String::new();
    }
    let candidates: [(winreg::HKEY, u32, &str, &str); 4] = [
        (
            HKEY_CURRENT_USER,
            KEY_WOW64_64KEY,
            r"Software\Valve\Steam",
            "SteamExe",
        ),
        (
            HKEY_CURRENT_USER,
            KEY_WOW64_64KEY,
            r"Software\Valve\Steam",
            "SteamPath",
        ),
        (
            HKEY_LOCAL_MACHINE,
            KEY_WOW64_32KEY,
            r"SOFTWARE\Valve\Steam",
            "InstallPath",
        ),
        (
            HKEY_LOCAL_MACHINE,
            KEY_WOW64_64KEY,
            r"SOFTWARE\Valve\Steam",
            "InstallPath",
        ),
    ];
    for (hive, flags, key_name, field) in candidates {
        let base = RegKey::predef(hive);
        let Ok(key) = base.open_subkey_with_flags(key_name, KEY_READ | flags) else {
            continue;
        };
        let Ok(value) = key.get_value::<String, _>(field) else {
            continue;
        };
        let trimmed = value.trim().trim_matches('"');
        if trimmed.is_empty() {
            continue;
        }
        let expanded = crate::util::expand_env(trimmed).replace('/', "\\");
        let mut candidate = expanded;
        if Path::new(&candidate).is_dir() {
            candidate = Path::new(&candidate)
                .join("steam.exe")
                .to_string_lossy()
                .to_string();
        }
        if is_fully_qualified(&candidate) && Path::new(&candidate).is_file() {
            return candidate;
        }
    }
    String::new()
}

// ---------------------------------------------------------------------------
// MSI cached icons (WPF LocalIconSources.MsiIcons)
// ---------------------------------------------------------------------------

fn msi_product_code(req: &IconRequest) -> String {
    let source = if !req.uninstall.trim().is_empty() {
        req.uninstall.as_str()
    } else if !req.registry_key.trim().is_empty() {
        req.registry_key.as_str()
    } else {
        req.registry_subkey.as_str()
    };
    let bytes = source.as_bytes();
    let mut i = 0usize;
    while i + 38 <= bytes.len() {
        if bytes[i] == b'{' {
            let inner = &source[i + 1..i + 37];
            let shape_ok = inner.as_bytes().iter().enumerate().all(|(idx, b)| {
                if idx == 8 || idx == 13 || idx == 18 || idx == 23 {
                    *b == b'-'
                } else {
                    b.is_ascii_hexdigit()
                }
            });
            if shape_ok && bytes[i + 37] == b'}' {
                return source[i..i + 38].to_string();
            }
        }
        i += 1;
    }
    String::new()
}

/// WPF `LocalIconSources.PackedProductId`.
pub(crate) fn packed_product_id(guid: &str) -> String {
    let hex: String = guid
        .chars()
        .filter(|c| c.is_ascii_hexdigit())
        .map(|c| c.to_ascii_uppercase())
        .collect();
    if hex.len() != 32 {
        return String::new();
    }
    let rev = |s: &str| s.chars().rev().collect::<String>();
    let mut out = String::new();
    out.push_str(&rev(&hex[0..8]));
    out.push_str(&rev(&hex[8..12]));
    out.push_str(&rev(&hex[12..16]));
    for i in 0..8 {
        out.push_str(&rev(&hex[16 + i * 2..18 + i * 2]));
    }
    out
}

fn add_reg_icon_values(key: &RegKey, out: &mut Vec<String>) {
    for field in ["ProductIcon", "DisplayIcon"] {
        if let Ok(value) = key.get_value::<String, _>(field) {
            if !value.trim().is_empty() {
                out.push(value);
            }
        }
    }
}

fn msi_icons(req: &IconRequest) -> Vec<String> {
    let code = msi_product_code(req);
    if code.is_empty() {
        return Vec::new();
    }
    let packed = packed_product_id(&code);
    if packed.is_empty() {
        return Vec::new();
    }
    let mut out = Vec::new();
    let hives = [
        (HKEY_LOCAL_MACHINE, KEY_WOW64_64KEY),
        (HKEY_LOCAL_MACHINE, KEY_WOW64_32KEY),
        (HKEY_CURRENT_USER, KEY_WOW64_64KEY),
        (HKEY_CURRENT_USER, KEY_WOW64_32KEY),
    ];
    for (hive, flags) in hives {
        let base = RegKey::predef(hive);
        for key_path in [
            format!(r"SOFTWARE\Classes\Installer\Products\{}", packed),
            format!(r"SOFTWARE\Microsoft\Installer\Products\{}", packed),
        ] {
            if let Ok(key) = base.open_subkey_with_flags(&key_path, KEY_READ | flags) {
                add_reg_icon_values(&key, &mut out);
            }
        }
        let userdata = r"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData";
        if let Ok(ud) = base.open_subkey_with_flags(userdata, KEY_READ | flags) {
            let mut sids: Vec<String> = ud.enum_keys().flatten().take(64).collect();
            sids.sort();
            for sid in sids {
                let path =
                    format!(r"{}\{}\Products\{}\InstallProperties", userdata, sid, packed);
                if let Ok(key) = base.open_subkey_with_flags(&path, KEY_READ | flags) {
                    add_reg_icon_values(&key, &mut out);
                }
            }
        }
    }
    // `%WINDIR%\Installer\{ProductCode}\*.ico` cache (WPF MsiIcons).
    let windows = {
        let w = dir_env("WINDIR");
        if w.is_empty() {
            dir_env("SystemRoot")
        } else {
            w
        }
    };
    if !windows.is_empty() {
        let dir = Path::new(&windows).join("Installer").join(&code);
        if let Ok(entries) = fs::read_dir(&dir) {
            let mut icos: Vec<String> = entries
                .flatten()
                .map(|e| e.path())
                .filter(|p| {
                    p.is_file()
                        && p.extension()
                            .and_then(|e| e.to_str())
                            .map(|e| e.eq_ignore_ascii_case("ico"))
                            .unwrap_or(false)
                })
                .map(|p| p.to_string_lossy().to_string())
                .collect();
            icos.sort();
            out.extend(icos.into_iter().take(8));
        }
    }
    out
}

// ---------------------------------------------------------------------------
// Microsoft Store manifest logos (WPF LocalIconSources.StoreIcons)
// ---------------------------------------------------------------------------

fn xml_attr(tag: &str, attr: &str) -> String {
    let bytes = tag.as_bytes();
    let mut from = 0usize;
    while let Some(rel) = tag[from..].find(attr) {
        let pos = from + rel;
        let before_ok = pos == 0 || bytes[pos - 1].is_ascii_whitespace();
        let after = pos + attr.len();
        if before_ok && after < bytes.len() && (bytes[after] == b'=' || bytes[after].is_ascii_whitespace()) {
            let mut i = after;
            while i < bytes.len() && bytes[i].is_ascii_whitespace() {
                i += 1;
            }
            if i < bytes.len() && bytes[i] == b'=' {
                i += 1;
                while i < bytes.len() && bytes[i].is_ascii_whitespace() {
                    i += 1;
                }
                if i < bytes.len() && (bytes[i] == b'"' || bytes[i] == b'\'') {
                    let quote = bytes[i] as char;
                    let value_start = i + 1;
                    if let Some(end_rel) = tag[value_start..].find(quote) {
                        return tag[value_start..value_start + end_rel].trim().to_string();
                    }
                }
            }
        }
        from = pos + attr.len();
    }
    String::new()
}

fn logo_size_score(file_name: &str) -> i32 {
    let lower = file_name.to_ascii_lowercase();
    for marker in ["targetsize-", "scale-"] {
        if let Some(pos) = lower.find(marker) {
            let digits: String = lower[pos + marker.len()..]
                .chars()
                .take_while(|c| c.is_ascii_digit())
                .collect();
            if let Ok(value) = digits.parse::<i32>() {
                return (value - 100).abs();
            }
        }
    }
    100i32.abs()
}

fn store_icons(req: &IconRequest) -> Vec<String> {
    let root = normalize_root(&req.location);
    if root.is_empty() {
        return Vec::new();
    }
    let manifest = Path::new(&root).join("AppxManifest.xml");
    let Ok(meta) = fs::metadata(&manifest) else {
        return Vec::new();
    };
    if !meta.is_file() || meta.len() > 2 * 1024 * 1024 {
        return Vec::new();
    }
    let Ok(raw) = fs::read(&manifest) else {
        return Vec::new();
    };
    let text = String::from_utf8_lossy(&raw).to_string();
    let mut logos: Vec<String> = Vec::new();
    let mut search = 0usize;
    while let Some(rel) = text[search..].find('<') {
        let start = search + rel;
        let bytes = text.as_bytes();
        let mut i = start + 1;
        if i < bytes.len() && (bytes[i] == b'/' || bytes[i] == b'!' || bytes[i] == b'?') {
            search = start + 1;
            continue;
        }
        let name_start = i;
        while i < bytes.len() && !bytes[i].is_ascii_whitespace() && bytes[i] != b'>' && bytes[i] != b'/' {
            i += 1;
        }
        let Some(tag_end_rel) = text[start..].find('>') else {
            break;
        };
        let tag = &text[start..start + tag_end_rel + 1];
        let qname = &text[name_start..i];
        if qname.rsplit(':').next().unwrap_or(qname) == "VisualElements" {
            for key in ["Square44x44Logo", "Square150x150Logo", "Logo"] {
                let value = xml_attr(tag, key);
                if !value.is_empty()
                    && !value.to_ascii_lowercase().starts_with("ms-resource:")
                    && !logos.iter().any(|v| v.eq_ignore_ascii_case(&value))
                {
                    logos.push(value);
                }
            }
        }
        search = start + tag_end_rel + 1;
    }
    let mut out = Vec::new();
    let root_path = Path::new(&root);
    for logo in logos {
        let relative = logo.replace('/', "\\");
        let asset = root_path.join(&relative);
        let asset_str = asset.to_string_lossy().to_string();
        if within(&asset_str, &root) && asset.is_file() {
            if let (Some(parent), Some(file_name)) =
                (asset.parent(), asset.file_name().and_then(|n| n.to_str()))
            {
                let stem = Path::new(file_name)
                    .file_stem()
                    .and_then(|s| s.to_str())
                    .unwrap_or("")
                    .to_ascii_lowercase();
                let ext = Path::new(file_name)
                    .extension()
                    .and_then(|s| s.to_str())
                    .unwrap_or("")
                    .to_ascii_lowercase();
                let mut variants: Vec<(i32, String)> = Vec::new();
                if let Ok(entries) = fs::read_dir(parent) {
                    for entry in entries.flatten() {
                        let name = entry.file_name().to_string_lossy().to_string();
                        let lower = name.to_ascii_lowercase();
                        let name_ext = Path::new(&name)
                            .extension()
                            .and_then(|s| s.to_str())
                            .map(|s| s.to_ascii_lowercase())
                            .unwrap_or_default();
                        if name_ext == ext && lower.starts_with(&stem) && !stem.is_empty() {
                            let score = logo_size_score(&name);
                            variants.push((score, entry.path().to_string_lossy().to_string()));
                        }
                    }
                }
                variants.sort_by(|a, b| a.0.cmp(&b.0).then_with(|| a.1.cmp(&b.1)));
                for (_, path) in variants.into_iter().take(8) {
                    out.push(path);
                }
            }
            out.push(asset_str);
        }
    }
    out
}

fn push_candidate(
    out: &mut Vec<Candidate>,
    seen: &mut HashSet<String>,
    path: String,
    index: i32,
    kind: SourceKind,
    shell: bool,
) {
    let key = format!("{}|{}|{}", path.to_ascii_lowercase(), index, shell);
    if seen.insert(key) {
        out.push(Candidate {
            path,
            index,
            kind,
            shell,
        });
    }
}

fn build_candidates(req: &IconRequest) -> Vec<Candidate> {
    let mut out: Vec<Candidate> = Vec::new();
    let mut seen: HashSet<String> = HashSet::new();

    // 1. Registered DisplayIcon / IconPath.
    if let Some((path, index)) = parse_display_icon(&req.icon_path) {
        if Path::new(&path).exists() {
            push_candidate(&mut out, &mut seen, path, index, SourceKind::Registry, false);
        }
    }

    // 2. Valve's own Steam executable (when the entry is Steam itself).
    let steam = steam_executable(&req.name);
    if !steam.is_empty() {
        push_candidate(&mut out, &mut seen, steam, 0, SourceKind::Executable, false);
    }

    // 3. Main executables inside the install folder.
    let main_exes = main_executables(&req.location, &req.name);
    for exe in &main_exes {
        push_candidate(
            &mut out,
            &mut seen,
            exe.clone(),
            0,
            SourceKind::Executable,
            false,
        );
    }

    // 4. The registered uninstaller executable when it lives inside the install folder.
    let root = normalize_root(&req.location);
    let uninstaller = executable_from_command(&req.uninstall);
    if !root.is_empty() && !uninstaller.is_empty() && Path::new(&uninstaller).is_file() {
        let file_name = Path::new(&uninstaller)
            .file_name()
            .and_then(|n| n.to_str())
            .unwrap_or("");
        if within(&uninstaller, &root) && !file_name.eq_ignore_ascii_case("msiexec.exe") {
            push_candidate(
                &mut out,
                &mut seen,
                uninstaller,
                0,
                SourceKind::Uninstaller,
                false,
            );
        }
    }

    // 5. MSI ProductIcon / DisplayIcon values and the cached icon folder.
    for raw in msi_icons(req) {
        if let Some((path, index)) = parse_display_icon(&raw) {
            if Path::new(&path).exists() {
                push_candidate(&mut out, &mut seen, path, index, SourceKind::Msi, false);
            }
        }
    }

    // 6. Microsoft Store manifest logos (nearest targetsize/scale variant first).
    for path in store_icons(req) {
        push_candidate(&mut out, &mut seen, path, 0, SourceKind::Store, false);
    }

    // 7. Inventory icon candidates (App Paths, App Paths target, uninstaller).
    for candidate in &req.icon_candidates {
        if let Some((path, index)) = parse_display_icon(candidate) {
            if Path::new(&path).exists() {
                push_candidate(&mut out, &mut seen, path, index, SourceKind::Registry, false);
            }
        } else {
            let trimmed = candidate.trim().trim_matches('"');
            if is_fully_qualified(trimmed) && Path::new(trimmed).exists() {
                push_candidate(
                    &mut out,
                    &mut seen,
                    trimmed.to_string(),
                    0,
                    SourceKind::Registry,
                    false,
                );
            }
        }
    }

    // 8. Shell lookup: registered icon, first main executable, install root.
    let mut shell_paths: Vec<String> = Vec::new();
    if let Some((path, _)) = parse_display_icon(&req.icon_path) {
        shell_paths.push(path);
    } else {
        let raw = req.icon_path.trim().trim_matches('"');
        if !raw.is_empty() {
            shell_paths.push(raw.to_string());
        }
    }
    if let Some(first) = main_exes.first() {
        shell_paths.push(first.clone());
    }
    if !root.is_empty() && Path::new(&root).is_dir() {
        shell_paths.push(root.clone());
    }
    for path in shell_paths {
        if Path::new(&path).exists() {
            push_candidate(&mut out, &mut seen, path, 0, SourceKind::Shell, true);
        }
    }

    out
}

// ---------------------------------------------------------------------------
// Component policy (WPF ComponentIconPolicy)
// ---------------------------------------------------------------------------

fn is_component_name(name: &str) -> bool {
    let lower = name.to_lowercase();
    if lower.contains("redistributable")
        || lower.contains("visual c++")
        || lower.contains(".net")
        || lower.contains("gameinput")
    {
        return true;
    }
    let tokens: Vec<&str> = lower
        .split(|c: char| !c.is_ascii_alphanumeric() && c != '.')
        .filter(|t| !t.is_empty())
        .collect();
    tokens
        .iter()
        .any(|t| *t == "runtime" || *t == "driver" || *t == "sdk")
}

fn generic_installer_source(path: &str, kind: SourceKind) -> bool {
    if kind == SourceKind::Msi {
        return true;
    }
    let name = Path::new(path)
        .file_name()
        .and_then(|n| n.to_str())
        .unwrap_or("")
        .to_ascii_lowercase();
    if name == "installer.ico" || name == "msiexec.exe" {
        return true;
    }
    if name.ends_with(".exe") && (name.starts_with("vcredist") || name.starts_with("vc_redist") || name.starts_with("vcredist")) {
        return true;
    }
    if name.ends_with(".exe") && name.starts_with("vc") && name.contains("redist") {
        return true;
    }
    false
}

// ---------------------------------------------------------------------------
// Decoding
// ---------------------------------------------------------------------------

fn read_magic(path: &Path, len: usize) -> Vec<u8> {
    use std::io::Read;
    let Ok(mut f) = fs::File::open(path) else {
        return Vec::new();
    };
    let mut buf = vec![0u8; len];
    match f.read(&mut buf) {
        Ok(n) => {
            buf.truncate(n);
            buf
        }
        Err(_) => Vec::new(),
    }
}

fn load_ico_file(path: &str) -> Option<(Vec<u8>, u32, u32)> {
    let w = wide(path);
    const IMAGE_ICON: u32 = 1;
    const LR_LOADFROMFILE: u32 = 0x0000_0010;
    let mut hicon = unsafe {
        LoadImageW(
            std::ptr::null_mut(),
            w.as_ptr(),
            IMAGE_ICON,
            64,
            64,
            LR_LOADFROMFILE,
        )
    };
    if hicon.is_null() {
        hicon = unsafe {
            LoadImageW(
                std::ptr::null_mut(),
                w.as_ptr(),
                IMAGE_ICON,
                0,
                0,
                LR_LOADFROMFILE,
            )
        };
    }
    if hicon.is_null() {
        return None;
    }
    let result = hicon_to_rgba(hicon);
    unsafe {
        DestroyIcon(hicon);
    }
    result
}

fn extract_program_icon(req: &IconRequest) -> ProgramIcon {
    let component = is_component_name(&req.name);
    for candidate in build_candidates(req) {
        let Some(icon) = decode_candidate(&candidate) else {
            continue;
        };
        if component
            && (generic_installer_source(&candidate.path, candidate.kind)
                || matches!(candidate.kind, SourceKind::Msi))
        {
            return ProgramIcon::neutral();
        }
        return icon;
    }
    if component {
        return ProgramIcon::neutral();
    }
    ProgramIcon::none()
}

fn decode_candidate(cand: &Candidate) -> Option<ProgramIcon> {
    let path = &cand.path;
    let meta = fs::metadata(path).ok()?;
    if cand.shell {
        let (rgba, w, h) = shell_file_rgba(path)?;
        return Some(png_icon(rgba, w, h));
    }
    if meta.is_dir() {
        return None;
    }
    let lower = path.to_ascii_lowercase();
    if let Some(mime) = image_mime(&lower) {
        if meta.len() == 0 || meta.len() > 16 * 1024 * 1024 {
            return None;
        }
        let bytes = fs::read(path).ok()?;
        return Some(raw_image_icon(mime, &bytes));
    }
    if meta.len() > 512 * 1024 * 1024 {
        return None;
    }
    let magic = read_magic(Path::new(path), 4);
    let is_ico = lower.ends_with(".ico") || magic.as_slice() == [0, 0, 1, 0];
    if is_ico {
        if let Some((rgba, w, h)) = load_ico_file(path) {
            return Some(png_icon(rgba, w, h));
        }
    }
    let is_pe = lower.ends_with(".exe")
        || lower.ends_with(".dll")
        || lower.ends_with(".cpl")
        || lower.ends_with(".scr")
        || (magic.len() >= 2 && magic[0] == b'M' && magic[1] == b'Z');
    if is_pe {
        if let Some(icon) = extract_icon_png_indexed(path, cand.index) {
            return Some(icon);
        }
    }
    None
}

fn extract_icon_png(path: &str, index: i32) -> Option<ProgramIcon> {
    extract_icon_png_indexed(path, index)
}

fn extract_icon_png_indexed(path: &str, index: i32) -> Option<ProgramIcon> {
    let w = wide(path);
    let mut hicon: *mut c_void = std::ptr::null_mut();
    let mut icon_id: u32 = 0;
    let count = unsafe {
        PrivateExtractIconsW(
            w.as_ptr(),
            index,
            64,
            64,
            &mut hicon,
            &mut icon_id,
            1,
            0,
        )
    };
    if count == 0 || hicon.is_null() {
        let mut small: *mut c_void = std::ptr::null_mut();
        unsafe {
            ExtractIconExW(w.as_ptr(), index, &mut hicon, &mut small, 1);
            if !small.is_null() {
                DestroyIcon(small);
            }
        }
    }
    if !hicon.is_null() {
        let result = hicon_to_rgba(hicon);
        unsafe {
            DestroyIcon(hicon);
        }
        if let Some((rgba, width, height)) = result {
            return Some(png_icon(rgba, width, height));
        }
    }
    // Shell fallback for unusual image types.
    let (rgba, width, height) = shell_file_rgba(path)?;
    Some(png_icon(rgba, width, height))
}

/// WPF `SHGetFileInfo` shell lookup with generic Windows icon rejection.
fn shell_file_rgba(path: &str) -> Option<(Vec<u8>, u32, u32)> {
    let w = wide(path);
    let mut info = ShFileInfoW {
        hicon: std::ptr::null_mut(),
        i_icon: 0,
        dw_attributes: 0,
        sz_display_name: [0; 260],
        sz_type_name: [0; 80],
    };
    let ok = unsafe {
        SHGetFileInfoW(
            w.as_ptr(),
            0,
            &mut info,
            std::mem::size_of::<ShFileInfoW>() as u32,
            0x0000_0100 | 0x0000_4000,
        )
    };
    if ok == 0 || info.hicon.is_null() {
        return None;
    }
    let generic = ["PolarUnknown.exe", "PolarUnknown.unrecognized"]
        .iter()
        .any(|dummy| {
            let dw = wide(dummy);
            let mut fallback = ShFileInfoW {
                hicon: std::ptr::null_mut(),
                i_icon: 0,
                dw_attributes: 0,
                sz_display_name: [0; 260],
                sz_type_name: [0; 80],
            };
            let fok = unsafe {
                SHGetFileInfoW(
                    dw.as_ptr(),
                    0x0000_0080,
                    &mut fallback,
                    std::mem::size_of::<ShFileInfoW>() as u32,
                    0x0000_0010 | 0x0000_4000,
                )
            };
            fok != 0 && fallback.i_icon == info.i_icon
        });
    if generic {
        unsafe {
            DestroyIcon(info.hicon);
        }
        return None;
    }
    let rgba = hicon_to_rgba(info.hicon);
    unsafe {
        DestroyIcon(info.hicon);
    }
    let (data, w, h) = rgba?;
    let has_alpha = data.chunks_exact(4).any(|px| px[3] != 0);
    if !has_alpha {
        return None;
    }
    Some((data, w, h))
}

fn hicon_to_rgba(hicon: *mut c_void) -> Option<(Vec<u8>, u32, u32)> {
    let mut info = IconInfo {
        f_icon: 0,
        x_hotspot: 0,
        y_hotspot: 0,
        hbm_mask: std::ptr::null_mut(),
        hbm_color: std::ptr::null_mut(),
    };
    let ok = unsafe { GetIconInfo(hicon, &mut info) };
    if ok == 0 || info.hbm_color.is_null() {
        if !info.hbm_mask.is_null() {
            unsafe { DeleteObject(info.hbm_mask) };
        }
        return None;
    }

    #[repr(C)]
    struct BitmapLite {
        bm_type: i32,
        bm_width: i32,
        bm_height: i32,
        bm_width_bytes: i32,
        bm_planes: u16,
        bm_bits_pixel: u16,
        bm_bits: *mut c_void,
    }
    let mut bmp = BitmapLite {
        bm_type: 0,
        bm_width: 0,
        bm_height: 0,
        bm_width_bytes: 0,
        bm_planes: 0,
        bm_bits_pixel: 0,
        bm_bits: std::ptr::null_mut(),
    };
    let got = unsafe {
        GetObjectW_local(
            info.hbm_color,
            std::mem::size_of::<BitmapLite>() as i32,
            &mut bmp as *mut _ as *mut c_void,
        )
    };
    if got == 0 || bmp.bm_width <= 0 || bmp.bm_height <= 0 {
        unsafe {
            DeleteObject(info.hbm_color);
            if !info.hbm_mask.is_null() {
                DeleteObject(info.hbm_mask);
            }
        }
        return None;
    }
    let width = bmp.bm_width as u32;
    let height = bmp.bm_height as u32;
    let mut bmi = BitmapHeader {
        bi_size: std::mem::size_of::<BitmapHeader>() as u32,
        bi_width: width as i32,
        bi_height: -(height as i32),
        bi_planes: 1,
        bi_bit_count: 32,
        bi_compression: 0,
        bi_size_image: width * height * 4,
        bi_x_pels: 0,
        bi_y_pels: 0,
        bi_clr_used: 0,
        bi_clr_important: 0,
    };
    let mut bgra = vec![0u8; (width * height * 4) as usize];
    let hdc = unsafe { CreateCompatibleDC(std::ptr::null_mut()) };
    if hdc.is_null() {
        unsafe {
            DeleteObject(info.hbm_color);
            if !info.hbm_mask.is_null() {
                DeleteObject(info.hbm_mask);
            }
        }
        return None;
    }
    let lines = unsafe {
        GetDIBits(
            hdc,
            info.hbm_color,
            0,
            height,
            bgra.as_mut_ptr() as *mut c_void,
            &mut bmi,
            0,
        )
    };
    unsafe {
        DeleteDC(hdc);
        DeleteObject(info.hbm_color);
        if !info.hbm_mask.is_null() {
            DeleteObject(info.hbm_mask);
        }
    }
    if lines == 0 {
        return None;
    }
    let mut rgba = vec![0u8; (width * height * 4) as usize];
    let has_alpha = bgra.chunks_exact(4).any(|px| px[3] != 0);
    for i in 0..(width * height) as usize {
        let b = bgra[i * 4];
        let g = bgra[i * 4 + 1];
        let r = bgra[i * 4 + 2];
        let a = bgra[i * 4 + 3];
        rgba[i * 4] = r;
        rgba[i * 4 + 1] = g;
        rgba[i * 4 + 2] = b;
        rgba[i * 4 + 3] = if has_alpha {
            a
        } else if r == 0 && g == 0 && b == 0 {
            0
        } else {
            255
        };
    }
    Some((rgba, width, height))
}

#[link(name = "gdi32")]
unsafe extern "system" {
    #[link_name = "GetObjectW"]
    fn GetObjectW_local(h: *mut c_void, c: i32, pv: *mut c_void) -> i32;
}

fn dominant_tone(rgba: &[u8]) -> String {
    let mut sr = 0u64;
    let mut sg = 0u64;
    let mut sb = 0u64;
    let mut sw = 0u64;
    let mut ar = 0u64;
    let mut ag = 0u64;
    let mut ab = 0u64;
    let mut aw = 0u64;
    for px in rgba.chunks_exact(4) {
        let a = px[3] as u64;
        if a < 90 {
            continue;
        }
        let r = px[0] as u64;
        let g = px[1] as u64;
        let b = px[2] as u64;
        ar += r * a;
        ag += g * a;
        ab += b * a;
        aw += a;
        let max = r.max(g).max(b);
        let min = r.min(g).min(b);
        let sat = max - min;
        if sat > 28 {
            // Weight colourful pixels strongly: the wash follows the brand colour.
            let w = a * (sat + 20);
            sr += r * w;
            sg += g * w;
            sb += b * w;
            sw += w;
        }
    }
    let (r, g, b) = if sw > 0 {
        ((sr / sw) as u8, (sg / sw) as u8, (sb / sw) as u8)
    } else if aw > 0 {
        ((ar / aw) as u8, (ag / aw) as u8, (ab / aw) as u8)
    } else {
        return "#3a3a3a".to_string();
    };
    // Keep the wash visible even for dark icons.
    let max = r.max(g).max(b);
    let boost = if max < 70 && max > 0 {
        90.0 / max as f32
    } else {
        1.0
    };
    let r = ((r as f32 * boost).min(255.0)) as u8;
    let g = ((g as f32 * boost).min(255.0)) as u8;
    let b = ((b as f32 * boost).min(255.0)) as u8;
    format!("#{:02x}{:02x}{:02x}", r, g, b)
}

// ---------- Minimal PNG + base64 encoders ----------

fn crc32(data: &[u8]) -> u32 {
    let mut crc = 0xFFFF_FFFFu32;
    for &byte in data {
        crc ^= byte as u32;
        for _ in 0..8 {
            if crc & 1 != 0 {
                crc = (crc >> 1) ^ 0xEDB8_8320;
            } else {
                crc >>= 1;
            }
        }
    }
    !crc
}

fn adler32(data: &[u8]) -> u32 {
    let mut a: u32 = 1;
    let mut b: u32 = 0;
    for &byte in data {
        a = (a + byte as u32) % 65521;
        b = (b + a) % 65521;
    }
    (b << 16) | a
}

fn write_chunk(out: &mut Vec<u8>, kind: &[u8; 4], data: &[u8]) {
    out.extend_from_slice(&(data.len() as u32).to_be_bytes());
    let start = out.len();
    out.extend_from_slice(kind);
    out.extend_from_slice(data);
    let crc = crc32(&out[start..]);
    out.extend_from_slice(&crc.to_be_bytes());
}

fn encode_png(width: u32, height: u32, rgba: &[u8]) -> Vec<u8> {
    let row_len = (width as usize) * 4;
    let mut raw = Vec::with_capacity((row_len + 1) * height as usize);
    for y in 0..height as usize {
        raw.push(0u8); // filter: none
        raw.extend_from_slice(&rgba[y * row_len..(y + 1) * row_len]);
    }

    // zlib stream with stored (uncompressed) deflate blocks.
    let mut zlib = Vec::with_capacity(raw.len() + 64);
    zlib.push(0x78);
    zlib.push(0x01);
    let mut offset = 0usize;
    if raw.is_empty() {
        zlib.extend_from_slice(&[1, 0, 0, 0xFF, 0xFF]);
    } else {
        while offset < raw.len() {
            let len = std::cmp::min(65535, raw.len() - offset);
            let final_block = offset + len >= raw.len();
            zlib.push(if final_block { 1 } else { 0 });
            zlib.extend_from_slice(&(len as u16).to_le_bytes());
            zlib.extend_from_slice(&(!(len as u16)).to_le_bytes());
            zlib.extend_from_slice(&raw[offset..offset + len]);
            offset += len;
        }
    }
    zlib.extend_from_slice(&adler32(&raw).to_be_bytes());

    let mut out = Vec::with_capacity(zlib.len() + 128);
    out.extend_from_slice(&[0x89, b'P', b'N', b'G', 0x0D, 0x0A, 0x1A, 0x0A]);
    let mut ihdr = Vec::with_capacity(13);
    ihdr.extend_from_slice(&width.to_be_bytes());
    ihdr.extend_from_slice(&height.to_be_bytes());
    ihdr.push(8); // bit depth
    ihdr.push(6); // RGBA
    ihdr.push(0);
    ihdr.push(0);
    ihdr.push(0);
    write_chunk(&mut out, b"IHDR", &ihdr);
    write_chunk(&mut out, b"IDAT", &zlib);
    write_chunk(&mut out, b"IEND", &[]);
    out
}

fn base64_encode(data: &[u8]) -> String {
    const TABLE: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::with_capacity(data.len().div_ceil(3) * 4);
    let mut i = 0usize;
    while i + 3 <= data.len() {
        let n = ((data[i] as u32) << 16) | ((data[i + 1] as u32) << 8) | data[i + 2] as u32;
        out.push(TABLE[((n >> 18) & 63) as usize] as char);
        out.push(TABLE[((n >> 12) & 63) as usize] as char);
        out.push(TABLE[((n >> 6) & 63) as usize] as char);
        out.push(TABLE[(n & 63) as usize] as char);
        i += 3;
    }
    let rem = data.len() - i;
    if rem == 1 {
        let n = (data[i] as u32) << 16;
        out.push(TABLE[((n >> 18) & 63) as usize] as char);
        out.push(TABLE[((n >> 12) & 63) as usize] as char);
        out.push('=');
        out.push('=');
    } else if rem == 2 {
        let n = ((data[i] as u32) << 16) | ((data[i + 1] as u32) << 8);
        out.push(TABLE[((n >> 18) & 63) as usize] as char);
        out.push(TABLE[((n >> 12) & 63) as usize] as char);
        out.push(TABLE[((n >> 6) & 63) as usize] as char);
        out.push('=');
    }
    out
}

// Keep GetLastError referenced (used for diagnostics when icon extraction fails).
#[allow(dead_code)]
fn last_error() -> u32 {
    unsafe { GetLastError() }
}
