//! Compatibility with the update helper protocol of the WPF edition.
//!
//! The previous WPF release verifies the standalone `PolarUninstaller.exe`
//! asset from GitHub, then launches it with `--apply-update` to replace the
//! running executable, update the uninstall entry and restart the app. This
//! module implements the same helper mode (argument validation, published
//! asset check, safe replacement with backup/rollback) so existing WPF
//! installations can update themselves to this edition without manual steps.

use std::collections::HashMap;
use std::ffi::c_void;
use std::fs;
use std::io::Read;
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::time::Duration;

use serde_json::Value;
use sha2::{Digest, Sha256};
use winreg::enums::{
    HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_READ, KEY_WOW64_32KEY, KEY_WOW64_64KEY, KEY_WRITE,
};
use winreg::RegKey;

use crate::util::{normalize_path, to_wide, CREATE_NO_WINDOW};

const API_BASE: &str = "https://api.github.com/repos/Ayh-m1/Polar-Uninstaller";
const STANDALONE_ASSET: &str = "PolarUninstaller.exe";
const APPLY_UPDATE_ARG: &str = "--apply-update";
const WAIT_PARENT_MS: u32 = 30_000;
const REPLACE_ATTEMPTS: u32 = 20;
const UNINSTALL_ROOT: &str = r"Software\Microsoft\Windows\CurrentVersion\Uninstall";

#[link(name = "kernel32")]
unsafe extern "system" {
    fn OpenProcess(desired_access: u32, inherit_handle: i32, process_id: u32) -> *mut c_void;
    fn CloseHandle(handle: *mut c_void) -> i32;
    fn WaitForSingleObject(handle: *mut c_void, milliseconds: u32) -> u32;
    fn QueryFullProcessImageNameW(
        handle: *mut c_void,
        flags: u32,
        exe_name: *mut u16,
        size: *mut u32,
    ) -> i32;
    fn GetDiskFreeSpaceExW(
        directory: *const u16,
        free_available: *mut u64,
        total: *mut u64,
        total_free: *mut u64,
    ) -> i32;
}

#[link(name = "version")]
unsafe extern "system" {
    fn GetFileVersionInfoSizeW(filename: *const u16, handle: *mut u32) -> u32;
    fn GetFileVersionInfoW(filename: *const u16, handle: u32, len: u32, data: *mut c_void) -> i32;
    fn VerQueryValueW(
        block: *mut c_void,
        sub_block: *const u16,
        buffer: *mut *mut c_void,
        len: *mut u32,
    ) -> i32;
}

pub fn has_apply_update_arg(args: &[String]) -> bool {
    args.iter().any(|a| a.eq_ignore_ascii_case(APPLY_UPDATE_ARG))
}

pub(crate) fn log_line(message: &str) {
    let path = std::env::temp_dir().join("PolarUninstaller-Update.log");
    let stamp = chrono::Local::now().format("%Y-%m-%dT%H:%M:%S%.3f%:z");
    if let Ok(mut file) = fs::OpenOptions::new().create(true).append(true).open(path) {
        use std::io::Write;
        let _ = writeln!(file, "[{stamp}] {message}");
    }
}

fn write_status(path: Option<&String>, text: &str) {
    let Some(path) = path else { return };
    let tmp = format!(
        "{path}.{}.tmp",
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map(|d| d.as_nanos())
            .unwrap_or(0)
    );
    if fs::write(&tmp, text).is_ok() {
        if fs::rename(&tmp, path).is_err() {
            let _ = fs::copy(&tmp, path);
            let _ = fs::remove_file(&tmp);
        }
    }
}

fn parse_options(args: &[String]) -> HashMap<String, String> {
    let mut result = HashMap::new();
    let mut i = 0;
    while i < args.len() {
        let arg = &args[i];
        if !arg.starts_with("--") {
            i += 1;
            continue;
        }
        let key = arg.to_ascii_lowercase();
        if i + 1 < args.len() && !args[i + 1].starts_with("--") {
            result.insert(key, args[i + 1].clone());
            i += 2;
        } else {
            result.insert(key, String::new());
            i += 1;
        }
    }
    result
}

fn option<'a>(options: &'a HashMap<String, String>, key: &str) -> &'a str {
    options.get(key).map(|s| s.as_str()).unwrap_or("")
}

pub(crate) fn parse_version(text: &str) -> Option<(u64, u64, u64)> {
    let trimmed = text.trim().trim_start_matches(['v', 'V']);
    let parts: Vec<&str> = trimmed.split('.').collect();
    if parts.len() < 2 || parts.len() > 4 {
        return None;
    }
    let mut numbers = [0u64; 3];
    for (index, part) in parts.iter().take(3).enumerate() {
        if part.is_empty() || !part.chars().all(|c| c.is_ascii_digit()) {
            return None;
        }
        numbers[index] = part.parse().ok()?;
    }
    Some((numbers[0], numbers[1], numbers[2]))
}

pub(crate) fn file_version(path: &Path) -> Option<(u64, u64, u64)> {
    let wide = to_wide(&path.to_string_lossy());
    unsafe {
        let mut handle = 0u32;
        let size = GetFileVersionInfoSizeW(wide.as_ptr(), &mut handle);
        if size == 0 {
            return None;
        }
        let mut data = vec![0u8; size as usize];
        if GetFileVersionInfoW(wide.as_ptr(), 0, size, data.as_mut_ptr() as *mut c_void) == 0 {
            return None;
        }
        let sub = to_wide("\\");
        let mut ptr: *mut c_void = std::ptr::null_mut();
        let mut len = 0u32;
        if VerQueryValueW(data.as_mut_ptr() as *mut c_void, sub.as_ptr(), &mut ptr, &mut len) == 0
            || ptr.is_null()
            || len < 52
        {
            return None;
        }
        let info = ptr as *const u32;
        if *info != 0xFEEF04BD {
            return None;
        }
        let ms = *info.add(2);
        let ls = *info.add(3);
        Some((
            ((ms >> 16) & 0xFFFF) as u64,
            (ms & 0xFFFF) as u64,
            ((ls >> 16) & 0xFFFF) as u64,
        ))
    }
}

fn is_hex(text: &str) -> bool {
    text.len() == 64 && text.chars().all(|c| c.is_ascii_hexdigit())
}

fn to_hex(bytes: &[u8]) -> String {
    let mut out = String::with_capacity(bytes.len() * 2);
    for byte in bytes {
        use std::fmt::Write;
        let _ = write!(out, "{byte:02x}");
    }
    out
}

pub(crate) fn sha256_file(path: &Path) -> std::io::Result<String> {
    let mut file = fs::File::open(path)?;
    let mut hasher = Sha256::new();
    let mut buffer = vec![0u8; 1024 * 1024];
    loop {
        let read = file.read(&mut buffer)?;
        if read == 0 {
            break;
        }
        hasher.update(&buffer[..read]);
    }
    Ok(to_hex(&hasher.finalize()))
}

pub(crate) fn hash_equals(path: &Path, expected: &str) -> bool {
    sha256_file(path)
        .map(|actual| actual.eq_ignore_ascii_case(expected))
        .unwrap_or(false)
}

pub(crate) fn is_pe_x64(path: &Path) -> bool {
    let Ok(mut file) = fs::File::open(path) else {
        return false;
    };
    let mut dos = [0u8; 0x40];
    if file.read_exact(&mut dos).is_err() || &dos[0..2] != b"MZ" {
        return false;
    }
    let pe_offset = u32::from_le_bytes([dos[0x3c], dos[0x3d], dos[0x3e], dos[0x3f]]) as u64;
    let len = file.metadata().map(|m| m.len()).unwrap_or(0);
    if pe_offset < 0x40 || pe_offset + 6 > len {
        return false;
    }
    use std::io::{Seek, SeekFrom};
    if file.seek(SeekFrom::Start(pe_offset)).is_err() {
        return false;
    }
    let mut header = [0u8; 6];
    if file.read_exact(&mut header).is_err() {
        return false;
    }
    &header[0..4] == b"PE\0\0" && u16::from_le_bytes([header[4], header[5]]) == 0x8664
}

fn is_polar_executable_name(path: &str) -> bool {
    Path::new(path)
        .file_name()
        .and_then(|name| name.to_str())
        .map(|name| name.eq_ignore_ascii_case(STANDALONE_ASSET))
        .unwrap_or(false)
}

fn full_path(raw: &str) -> String {
    let path = PathBuf::from(raw);
    let absolute = if path.is_absolute() {
        path
    } else {
        std::env::current_dir()
            .map(|dir| dir.join(&path))
            .unwrap_or(path)
    };
    normalize_path(&absolute.to_string_lossy())
}

fn process_image_path(pid: u32) -> Option<String> {
    unsafe {
        let handle = OpenProcess(0x1000, 0, pid);
        if handle.is_null() {
            return None;
        }
        let mut buffer = vec![0u16; 32768];
        let mut len = buffer.len() as u32;
        let ok = QueryFullProcessImageNameW(handle, 0, buffer.as_mut_ptr(), &mut len);
        CloseHandle(handle);
        if ok == 0 || len == 0 {
            return None;
        }
        Some(String::from_utf16_lossy(&buffer[..len as usize]))
    }
}

fn wait_for_process_exit(pid: u32, timeout_ms: u32) -> bool {
    unsafe {
        let handle = OpenProcess(0x0010_0000, 0, pid);
        if handle.is_null() {
            return true;
        }
        let result = WaitForSingleObject(handle, timeout_ms);
        CloseHandle(handle);
        result == 0
    }
}

fn available_space(path: &Path) -> Option<u64> {
    let wide = to_wide(&path.to_string_lossy());
    let mut free = 0u64;
    let mut total = 0u64;
    let mut total_free = 0u64;
    let ok = unsafe { GetDiskFreeSpaceExW(wide.as_ptr(), &mut free, &mut total, &mut total_free) };
    if ok != 0 {
        Some(free)
    } else {
        None
    }
}

pub(crate) fn digest_equal(published: &str, expected: &str) -> bool {
    let value = if published.len() >= 7 && published[..7].eq_ignore_ascii_case("sha256:") {
        &published[7..]
    } else {
        published
    };
    value.len() == 64 && value.eq_ignore_ascii_case(expected)
}

fn api_base() -> String {
    // Hidden test seam: loopback overrides only, for exercising the helper
    // against a local GitHub API fixture. Production uses GitHub.
    if let Ok(value) = std::env::var("POLAR_UPDATE_API_BASE") {
        let trimmed = value.trim().trim_end_matches('/');
        if trimmed.starts_with("http://127.0.0.1:") || trimmed.starts_with("http://localhost:") {
            return trimmed.to_string();
        }
    }
    API_BASE.to_string()
}

pub(crate) fn fetch_json(url: &str, user_agent: &str) -> Result<(u16, String), String> {
    let output = Command::new("curl.exe")
        .args([
            "-sS",
            "-L",
            "--max-time",
            "25",
            "-w",
            "\n%{http_code}",
            "-H",
            &format!("User-Agent: {user_agent}"),
            "-H",
            "Accept: application/vnd.github+json",
            "-H",
            "X-GitHub-Api-Version: 2022-11-28",
            url,
        ])
        .creation_flags(CREATE_NO_WINDOW)
        .output()
        .map_err(|e| format!("curl: {e}"))?;
    let text = String::from_utf8_lossy(&output.stdout).to_string();
    let (body, code_text) = match text.rfind('\n') {
        Some(pos) => (&text[..pos], text[pos + 1..].trim()),
        None => ("", text.trim()),
    };
    let code: u16 = code_text
        .parse()
        .map_err(|_| format!("curl status: {}", String::from_utf8_lossy(&output.stderr)))?;
    Ok((code, body.to_string()))
}

/// Returns Ok(None) when no published asset exists for the tags, Err when
/// GitHub could not be checked (rate limit, network, bad response).
fn published_asset(version: &str, user_agent: &str) -> Result<Option<(i64, String)>, String> {
    published_asset_named(version, STANDALONE_ASSET, user_agent)
}

/// Looks up a named asset of the published (non-draft, non-prerelease) release
/// for `version`, checking the `v{version}` tag first and `wpf-v{version}` second.
pub(crate) fn published_asset_named(
    version: &str,
    asset_name: &str,
    user_agent: &str,
) -> Result<Option<(i64, String)>, String> {
    let base = api_base();
    for tag in [format!("v{version}"), format!("wpf-v{version}")] {
        let url = format!("{base}/releases/tags/{tag}");
        let (code, body) = fetch_json(&url, user_agent)?;
        if code == 404 {
            continue;
        }
        if code == 403 || code == 429 {
            return Err("rate_or_access".into());
        }
        if !(200..300).contains(&code) {
            return Err(format!("http_{code}"));
        }
        let value: Value = serde_json::from_str(&body).map_err(|_| "invalid_json".to_string())?;
        let draft = value.get("draft").and_then(|v| v.as_bool()).unwrap_or(false);
        let prerelease = value
            .get("prerelease")
            .and_then(|v| v.as_bool())
            .unwrap_or(false);
        if draft || prerelease {
            continue;
        }
        let Some(assets) = value.get("assets").and_then(|v| v.as_array()) else {
            continue;
        };
        for asset in assets {
            let name = asset.get("name").and_then(|v| v.as_str()).unwrap_or("");
            if !name.eq_ignore_ascii_case(asset_name) {
                continue;
            }
            let size = asset.get("size").and_then(|v| v.as_i64()).unwrap_or(0);
            let digest = asset
                .get("digest")
                .and_then(|v| v.as_str())
                .unwrap_or("")
                .to_string();
            return Ok(Some((size, digest)));
        }
    }
    Ok(None)
}

fn uninstall_views() -> [(winreg::HKEY, u32); 4] {
    [
        (HKEY_LOCAL_MACHINE, KEY_WOW64_64KEY),
        (HKEY_LOCAL_MACHINE, KEY_WOW64_32KEY),
        (HKEY_CURRENT_USER, KEY_WOW64_64KEY),
        (HKEY_CURRENT_USER, KEY_WOW64_32KEY),
    ]
}

fn comparable_location(raw: &str) -> Option<String> {
    let expanded = crate::util::expand_env(raw.trim().trim_matches('"'));
    if expanded.trim().is_empty() {
        return None;
    }
    let normalized = normalize_path(&expanded);
    if normalized.is_empty() {
        None
    } else {
        Some(normalized)
    }
}

fn set_installed_version(install_location: &str, version: &str) {
    let wanted = normalize_path(install_location);
    if wanted.is_empty() {
        return;
    }
    for (hive, view) in uninstall_views() {
        let base = RegKey::predef(hive);
        let Ok(uninstall) = base.open_subkey_with_flags(UNINSTALL_ROOT, KEY_READ | view) else {
            continue;
        };
        let Ok(names) = uninstall.enum_keys().collect::<Result<Vec<String>, _>>() else {
            continue;
        };
        for name in names {
            let Ok(key) =
                uninstall.open_subkey_with_flags(&name, KEY_READ | KEY_WRITE | view)
            else {
                continue;
            };
            let Ok(location) = key.get_value::<String, _>("InstallLocation") else {
                continue;
            };
            let Some(candidate) = comparable_location(&location) else {
                continue;
            };
            if !candidate.eq_ignore_ascii_case(&wanted) {
                continue;
            }
            let current = key.get_value::<String, _>("DisplayVersion").ok();
            if current
                .as_deref()
                .map(|v| v != version)
                .unwrap_or(true)
            {
                let _ = key.set_value("DisplayVersion", &version);
            }
        }
    }
}

fn restore_backup(target: &str, backup: &str) -> bool {
    if !Path::new(backup).exists() {
        return false;
    }
    for attempt in 0..REPLACE_ATTEMPTS {
        if fs::copy(backup, target).is_ok() {
            return true;
        }
        if attempt + 1 < REPLACE_ATTEMPTS {
            std::thread::sleep(Duration::from_millis(500));
        }
    }
    false
}

fn try_delete(path: &str) {
    let _ = fs::remove_file(path);
}

fn try_start(target: &str, directory: &str) {
    let _ = Command::new(target).current_dir(directory).spawn();
}

fn rollback(target: &str, backup: &str, marker: &str) {
    if restore_backup(target, backup) {
        try_delete(backup);
    }
    try_delete(marker);
}

fn run_apply_update(args: &[String]) -> i32 {
    let options = parse_options(args);
    let status_path = options.get("--status").cloned();
    let status = |text: &str| write_status(status_path.as_ref(), text);

    log_line(&format!(
        "Update helper started; args={}",
        args.join(" ")
    ));

    let target_raw = option(&options, "--target").to_string();
    let source_raw = option(&options, "--source").to_string();
    let pid_raw = option(&options, "--pid").to_string();
    let version = option(&options, "--version").to_string();
    let expected_hash = option(&options, "--expected-sha256").to_string();

    if target_raw.is_empty()
        || source_raw.is_empty()
        || pid_raw.is_empty()
        || version.is_empty()
        || expected_hash.is_empty()
    {
        status("error:invalid_arguments");
        return 1;
    }

    let target = full_path(&target_raw);
    let source = full_path(&source_raw);
    if !is_polar_executable_name(&target) || !is_polar_executable_name(&source) {
        status("error:invalid_name");
        return 1;
    }
    if target.eq_ignore_ascii_case(&source) {
        status("error:same_path");
        return 1;
    }
    if !Path::new(&target).exists() || !Path::new(&source).exists() {
        status("error:missing_file");
        return 1;
    }
    let Ok(parent_pid) = pid_raw.trim().parse::<i32>() else {
        status("error:invalid_pid");
        return 1;
    };
    if parent_pid <= 0 {
        status("error:invalid_pid");
        return 1;
    }
    let Some(expected_version) = parse_version(&version) else {
        status("error:invalid_version");
        return 1;
    };
    if !is_hex(&expected_hash) {
        status("error:invalid_checksum");
        return 1;
    }
    let installed = option(&options, "--installed") == "1";
    let no_restart = options.contains_key("--no-restart");

    // The target must be the image of the process that asked for the update.
    let mut parent_path: Option<String> = None;
    for attempt in 0..10 {
        if let Some(path) = process_image_path(parent_pid as u32) {
            parent_path = Some(normalize_path(&path));
            break;
        }
        if attempt < 9 {
            std::thread::sleep(Duration::from_millis(200));
        }
    }
    let Some(parent_path) = parent_path else {
        status("error:target_mismatch");
        return 1;
    };
    if !parent_path.eq_ignore_ascii_case(&target) {
        status("error:target_mismatch");
        return 1;
    }

    let Ok(source_info) = fs::metadata(&source) else {
        status("error:missing_file");
        return 1;
    };
    let source_len = source_info.len();

    // Verify the staged executable locally (PE x64, version, SHA-256).
    if !is_pe_x64(Path::new(&source)) {
        status("error:invalid_pe");
        return 1;
    }
    match file_version(Path::new(&source)) {
        Some(actual) if actual == expected_version => {}
        _ => {
            status("error:version_mismatch");
            return 1;
        }
    }
    if !hash_equals(Path::new(&source), &expected_hash) {
        status("error:checksum_mismatch");
        return 1;
    }

    // Re-check the published GitHub asset independently of the command line.
    let user_agent = format!("PolarUninstallerWPF/{version}");
    let published = match published_asset(&version, &user_agent) {
        Ok(value) => value,
        Err(error) => {
            log_line(&format!("Published asset check failed: {error}"));
            status("error:published_check_failed");
            return 1;
        }
    };
    let Some((published_size, published_digest)) = published else {
        status("error:not_published");
        return 1;
    };
    if published_size != source_len as i64 || !digest_equal(&published_digest, &expected_hash) {
        status("error:published_mismatch");
        return 1;
    }

    if let Some(target_version) = file_version(Path::new(&target)) {
        if target_version > expected_version {
            status("error:downgrade");
            return 1;
        }
    }

    let target_directory = Path::new(&target)
        .parent()
        .map(|p| p.to_path_buf())
        .unwrap_or_else(|| PathBuf::from("."));
    let Ok(target_len) = fs::metadata(&target).map(|m| m.len()) else {
        status("error:missing_file");
        return 1;
    };
    if let Some(free) = available_space(&target_directory) {
        let required = source_len.saturating_add(target_len).saturating_add(16 * 1024 * 1024);
        if free > 0 && free < required {
            status("error:insufficient_space");
            return 1;
        }
    }

    status("ready");
    log_line(&format!(
        "Update helper ready for {target} ({version}); waiting for PID {parent_pid}."
    ));
    if !wait_for_process_exit(parent_pid as u32, WAIT_PARENT_MS) {
        log_line("Parent process did not exit; the update was not applied.");
        return 1;
    }
    std::thread::sleep(Duration::from_millis(750));

    let backup = format!("{target}.bak");
    let staged = format!("{target}.new");
    let marker = format!("{target}.update.json");
    let mut replaced = false;
    let mut backup_created = false;

    if fs::copy(&target, &backup).is_err() {
        log_line("Could not create the backup; the update was not applied.");
        status("error:replacement_failed");
        return 1;
    }
    backup_created = true;
    try_delete(&staged);
    if fs::copy(&source, &staged).is_err() {
        try_delete(&staged);
        if backup_created {
            try_delete(&backup);
        }
        status("error:replacement_failed");
        return 1;
    }
    if !hash_equals(Path::new(&staged), &expected_hash) {
        try_delete(&staged);
        if backup_created {
            try_delete(&backup);
        }
        status("error:staged_checksum");
        return 1;
    }

    for attempt in 0..REPLACE_ATTEMPTS {
        match fs::rename(&staged, &target) {
            Ok(_) => {
                replaced = true;
                break;
            }
            Err(error) => {
                if attempt + 1 >= REPLACE_ATTEMPTS {
                    log_line(&format!("Replacement failed: {error}"));
                    break;
                }
                std::thread::sleep(Duration::from_millis(500));
            }
        }
    }
    if !replaced {
        try_delete(&staged);
        if backup_created {
            try_delete(&backup);
        }
        status("error:replacement_failed");
        return 1;
    }

    if !hash_equals(Path::new(&target), &expected_hash) {
        rollback(&target, &backup, &marker);
        try_delete(&staged);
        status("error:replacement_checksum");
        return 1;
    }

    if installed {
        set_installed_version(&target_directory.to_string_lossy(), &version);
    }
    let marker_json = serde_json::json!({
        "Version": version,
        "Backup": backup,
    });
    let _ = fs::write(&marker, marker_json.to_string());

    if no_restart {
        log_line("Update applied without restart (test mode).");
        return 0;
    }

    let launch = Command::new(&target)
        .current_dir(&target_directory)
        .spawn();
    match launch {
        Ok(mut child) => {
            std::thread::sleep(Duration::from_millis(3000));
            match child.try_wait() {
                Ok(Some(status)) => {
                    log_line(&format!(
                        "The updated executable exited early ({status}); rolling back."
                    ));
                    rollback(&target, &backup, &marker);
                    try_start(&target, &target_directory.to_string_lossy());
                    return 1;
                }
                _ => {
                    log_line("Update applied and restarted successfully.");
                    return 0;
                }
            }
        }
        Err(error) => {
            log_line(&format!(
                "Could not start the updated executable: {error}; rolling back."
            ));
            rollback(&target, &backup, &marker);
            let _ = target_directory;
            try_start(&target, &target_directory.to_string_lossy());
            return 1;
        }
    }
}

/// Entry point used by `main` before the Tauri app is created.
pub fn maybe_run_update_helper() -> Option<i32> {
    let args: Vec<String> = std::env::args().skip(1).collect();
    if !has_apply_update_arg(&args) {
        return None;
    }
    Some(run_apply_update(&args))
}

/// Runs on normal startup: removes the previous executable backup left by a
/// successful WPF-style update and keeps the uninstall entry version in sync.
pub fn startup_maintenance() {
    let Ok(exe) = std::env::current_exe() else {
        return;
    };
    let exe_text = exe.to_string_lossy().to_string();
    let marker = format!("{exe_text}.update.json");
    if let Ok(raw) = fs::read_to_string(&marker) {
        if let Ok(value) = serde_json::from_str::<Value>(&raw) {
            let version = value
                .get("Version")
                .or_else(|| value.get("version"))
                .and_then(|v| v.as_str())
                .unwrap_or("");
            let backup = value
                .get("Backup")
                .or_else(|| value.get("backup"))
                .and_then(|v| v.as_str())
                .unwrap_or("");
            let expected_backup = format!("{exe_text}.bak");
            let current = env!("CARGO_PKG_VERSION");
            if version.trim_start_matches(['v', 'V']) == current
                && backup.eq_ignore_ascii_case(&expected_backup)
            {
                try_delete(&expected_backup);
                try_delete(&marker);
                log_line("Removed the previous executable after a successful startup.");
            }
        }
    }
    if let Some(directory) = exe.parent() {
        set_installed_version(&directory.to_string_lossy(), env!("CARGO_PKG_VERSION"));
    }
}
