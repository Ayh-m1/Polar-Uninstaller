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
use std::process::{Command, Stdio};
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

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
const READY_TIMEOUT_SECS: u64 = 60;
const REPLACE_ATTEMPTS: u32 = 20;
const UNINSTALL_ROOT: &str = r"Software\Microsoft\Windows\CurrentVersion\Uninstall";
const STALE_UPDATE_AGE: Duration = Duration::from_secs(24 * 60 * 60);
const STAGING_PREFIX: &str = "PolarTauriUpdate-";

static INSTALL_IN_PROGRESS: AtomicBool = AtomicBool::new(false);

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

struct PublishedAsset {
    size: i64,
    digest: String,
    url: String,
}

/// A verified, published standalone update discovered through the GitHub API.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct PublishedUpdate {
    pub(crate) version: String,
    pub(crate) url: String,
    pub(crate) size: u64,
    pub(crate) sha256: String,
}

/// Returns Ok(None) when no published asset exists for the tags, Err when
/// GitHub could not be checked (rate limit, network, bad response).
fn published_asset(version: &str, user_agent: &str) -> Result<Option<(i64, String)>, String> {
    published_asset_named(version, STANDALONE_ASSET, user_agent)
}

fn published_release_asset(
    version: &str,
    asset_name: &str,
    user_agent: &str,
    base: &str,
) -> Result<Option<PublishedAsset>, String> {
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
            let url = asset
                .get("browser_download_url")
                .and_then(|v| v.as_str())
                .unwrap_or("")
                .to_string();
            return Ok(Some(PublishedAsset { size, digest, url }));
        }
    }
    Ok(None)
}

/// Looks up a named asset of the published (non-draft, non-prerelease) release
/// for `version`, checking the `v{version}` tag first and `wpf-v{version}` second.
pub(crate) fn published_asset_named(
    version: &str,
    asset_name: &str,
    user_agent: &str,
) -> Result<Option<(i64, String)>, String> {
    let base = api_base();
    Ok(published_release_asset(version, asset_name, user_agent, &base)?
        .map(|asset| (asset.size, asset.digest)))
}

pub(crate) fn version_is_newer(candidate: &str, current: &str) -> bool {
    match (parse_version(candidate), parse_version(current)) {
        (Some(candidate), Some(current)) => candidate > current,
        _ => false,
    }
}

fn strip_sha256_digest(digest: &str) -> Option<&str> {
    let hex = if digest.len() >= 7 && digest[..7].eq_ignore_ascii_case("sha256:") {
        &digest[7..]
    } else {
        ""
    };
    if hex.len() == 64 && hex.bytes().all(|byte| byte.is_ascii_hexdigit()) {
        Some(hex)
    } else {
        None
    }
}

fn allowed_download_base() -> Option<String> {
    // Hidden test seam: loopback overrides only, for exercising self-update
    // downloads against a local fixture. Production accepts only GitHub.
    let value = std::env::var("POLAR_UPDATE_DOWNLOAD_BASE").ok()?;
    let trimmed = value.trim().trim_end_matches('/');
    if trimmed.starts_with("http://127.0.0.1:") || trimmed.starts_with("http://localhost:") {
        Some(trimmed.to_string())
    } else {
        None
    }
}

pub(crate) fn valid_download_url(url: &str, base_override: Option<&str>) -> bool {
    if let Some(base) = base_override {
        let base = base.trim_end_matches('/');
        if !(base.starts_with("http://127.0.0.1:") || base.starts_with("http://localhost:")) {
            return false;
        }
        return url
            .strip_prefix(base)
            .is_some_and(|rest| rest.starts_with('/'));
    }
    let Some(scheme_end) = url.find("://") else {
        return false;
    };
    if !url[..scheme_end].eq_ignore_ascii_case("https") {
        return false;
    }
    let rest = &url[scheme_end + 3..];
    let Some((authority, path)) = rest.split_once('/') else {
        return false;
    };
    if !authority.eq_ignore_ascii_case("github.com") {
        return false;
    }
    const PREFIX: &str = "/Ayh-m1/Polar-Uninstaller/releases/download/";
    let path = format!("/{path}");
    path.get(..PREFIX.len())
        .is_some_and(|prefix| prefix.eq_ignore_ascii_case(PREFIX))
}

fn fetch_published_update_with(
    version: &str,
    user_agent: &str,
    base: &str,
    download_override: Option<&str>,
) -> Result<PublishedUpdate, String> {
    let version = version.trim().trim_start_matches(['v', 'V']);
    if parse_version(version).is_none() {
        return Err("invalid_version".into());
    }
    let Some(asset) = published_release_asset(version, STANDALONE_ASSET, user_agent, base)?
    else {
        return Err("not_published".into());
    };
    if asset.size <= 0 {
        return Err("invalid_size".into());
    }
    let Some(sha256) = strip_sha256_digest(&asset.digest) else {
        return Err("missing_checksum".into());
    };
    if !valid_download_url(&asset.url, download_override) {
        return Err("invalid_url".into());
    }
    Ok(PublishedUpdate {
        version: version.to_string(),
        url: asset.url,
        size: asset.size as u64,
        sha256: sha256.to_ascii_lowercase(),
    })
}

fn fetch_published_update(version: &str, user_agent: &str) -> Result<PublishedUpdate, String> {
    let base = api_base();
    let override_base = allowed_download_base();
    fetch_published_update_with(version, user_agent, &base, override_base.as_deref())
}

fn unique_suffix() -> String {
    let nanos = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|duration| duration.as_nanos())
        .unwrap_or(0);
    format!("{}-{nanos}", std::process::id())
}

fn create_staging_directory() -> Result<PathBuf, String> {
    let root = std::env::temp_dir();
    for attempt in 0..20 {
        let dir = root.join(format!("{STAGING_PREFIX}{}", unique_suffix()));
        match fs::create_dir(&dir) {
            Ok(()) => return Ok(dir),
            Err(error) if error.kind() == std::io::ErrorKind::AlreadyExists => continue,
            Err(error) if attempt == 19 => return Err(format!("temp_dir_failed: {error}")),
            Err(_) => continue,
        }
    }
    Err("temp_dir_failed".into())
}

fn download_update_file(
    update: &PublishedUpdate,
    destination: &Path,
    mut progress: impl FnMut(u64, Option<u64>),
) -> Result<(), String> {
    let user_agent = format!("PolarUninstallerTauri/{}", env!("CARGO_PKG_VERSION"));
    let mut child = Command::new("curl.exe")
        .args([
            "-fsSL",
            "--retry",
            "3",
            "--retry-delay",
            "2",
            "--connect-timeout",
            "20",
            "--max-time",
            "900",
            "-A",
            &user_agent,
        ])
        .arg("-o")
        .arg(destination)
        .arg(&update.url)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::piped())
        .creation_flags(CREATE_NO_WINDOW)
        .spawn()
        .map_err(|error| format!("download_start_failed: {error}"))?;

    let total = Some(update.size);
    let mut last_reported = u64::MAX;
    loop {
        match child.try_wait() {
            Ok(Some(status)) => {
                let mut stderr = String::new();
                if let Some(mut pipe) = child.stderr.take() {
                    let _ = pipe.read_to_string(&mut stderr);
                }
                if !status.success() {
                    let detail = stderr.trim();
                    return Err(if detail.is_empty() {
                        format!("download_failed: exit {}", status.code().unwrap_or(-1))
                    } else {
                        format!("download_failed: {detail}")
                    });
                }
                break;
            }
            Ok(None) => {
                if let Ok(metadata) = fs::metadata(destination) {
                    let len = metadata.len();
                    if len != last_reported {
                        last_reported = len;
                        progress(len.min(update.size), total);
                    }
                }
                std::thread::sleep(Duration::from_millis(120));
            }
            Err(error) => {
                let _ = child.kill();
                let _ = child.wait();
                return Err(format!("download_failed: {error}"));
            }
        }
    }

    let downloaded = fs::metadata(destination)
        .map(|metadata| metadata.len())
        .unwrap_or(0);
    if downloaded != update.size {
        return Err("size_mismatch".into());
    }
    progress(downloaded, total);
    Ok(())
}

fn verify_update_file(path: &Path, update: &PublishedUpdate) -> Result<(), String> {
    let metadata = fs::metadata(path).map_err(|_| "missing_update_file".to_string())?;
    if !metadata.is_file() || metadata.len() != update.size {
        return Err("size_mismatch".into());
    }
    if !hash_equals(path, &update.sha256) {
        return Err("checksum_mismatch".into());
    }
    if !is_pe_x64(path) {
        return Err("invalid_executable".into());
    }
    let expected = parse_version(&update.version).ok_or_else(|| "invalid_version".to_string())?;
    if file_version(path) != Some(expected) {
        return Err("version_mismatch".into());
    }
    Ok(())
}

/// Starts the staged executable as the replacement helper. The helper verifies
/// the staged file and the published GitHub asset, writes "ready", and only
/// then returns control so the UI can exit and let it replace the old EXE.
fn launch_update_helper(source: &Path, version: &str, expected_sha256: &str) -> Result<(), String> {
    let target = std::env::current_exe().map_err(|error| format!("target_path_failed: {error}"))?;
    let target_text = target.to_string_lossy().to_string();
    let source_text = source.to_string_lossy().to_string();
    if !is_polar_executable_name(&target_text) {
        return Err("invalid_target".into());
    }
    if !is_polar_executable_name(&source_text) {
        return Err("invalid_source".into());
    }
    if !source.is_file() {
        return Err("missing_source".into());
    }
    let source_dir = source.parent().ok_or_else(|| "invalid_source".to_string())?;
    let target_dir = target.parent().ok_or_else(|| "invalid_target".to_string())?;
    let source_len = fs::metadata(source)
        .map_err(|_| "missing_source".to_string())?
        .len();
    let target_len = fs::metadata(&target)
        .map_err(|_| "missing_target".to_string())?
        .len();
    if let Some(free) = available_space(target_dir) {
        let required = source_len
            .saturating_add(target_len)
            .saturating_add(16 * 1024 * 1024);
        if free > 0 && free < required {
            return Err("insufficient_space".into());
        }
    }

    let status_path = source_dir.join(format!("apply-status-{}.txt", unique_suffix()));
    let mut command = Command::new(source);
    command
        .arg(APPLY_UPDATE_ARG)
        .arg("--target")
        .arg(&target)
        .arg("--source")
        .arg(source)
        .arg("--pid")
        .arg(std::process::id().to_string())
        .arg("--version")
        .arg(version)
        .arg("--expected-sha256")
        .arg(expected_sha256)
        .arg("--installed")
        .arg("1")
        .arg("--status")
        .arg(&status_path)
        .current_dir(source_dir)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .creation_flags(CREATE_NO_WINDOW);
    let mut child = command.spawn().map_err(|error| {
        if error.raw_os_error() == Some(740) {
            "elevation_required".to_string()
        } else {
            format!("helper_start_failed: {error}")
        }
    })?;

    let deadline = Instant::now() + Duration::from_secs(READY_TIMEOUT_SECS);
    let mut failure: Option<String> = None;
    loop {
        if let Ok(text) = fs::read_to_string(&status_path) {
            let text = text.trim();
            if text == "ready" {
                log_line("Update helper is ready.");
                return Ok(());
            }
            if let Some(code) = text.strip_prefix("error:") {
                failure = Some(if code.is_empty() {
                    "helper_rejected".to_string()
                } else {
                    code.to_string()
                });
                break;
            }
        }
        if Instant::now() >= deadline {
            failure = Some("helper_timeout".into());
            break;
        }
        match child.try_wait() {
            Ok(Some(status)) => {
                failure = Some(format!("helper_exit_{}", status.code().unwrap_or(-1)));
                break;
            }
            Ok(None) => {}
            Err(error) => {
                failure = Some(format!("helper_wait_failed: {error}"));
                break;
            }
        }
        std::thread::sleep(Duration::from_millis(150));
    }

    let _ = child.kill();
    let _ = child.wait();
    Err(failure.unwrap_or_else(|| "helper_timeout".into()))
}

fn cleanup_stale_update_dirs_in(root: &Path, min_age: Duration) {
    let Ok(entries) = fs::read_dir(root) else {
        return;
    };
    let now = SystemTime::now();
    for entry in entries.flatten() {
        let name = entry.file_name();
        let name = name.to_string_lossy();
        if !name.starts_with(STAGING_PREFIX) && !name.starts_with("PolarWpfUpdate-") {
            continue;
        }
        let Ok(metadata) = entry.metadata() else {
            continue;
        };
        if !metadata.is_dir() {
            continue;
        }
        let Ok(modified) = metadata.modified() else {
            continue;
        };
        let Ok(age) = now.duration_since(modified) else {
            continue;
        };
        if age >= min_age {
            let _ = fs::remove_dir_all(entry.path());
        }
    }
}

pub fn cleanup_stale_update_dirs() {
    cleanup_stale_update_dirs_in(&std::env::temp_dir(), STALE_UPDATE_AGE);
}

/// Downloads, verifies and stages the official published standalone update,
/// then starts the helper that replaces the running EXE after the app exits.
pub fn install_update<F>(version: &str, mut progress: F) -> Result<(), String>
where
    F: FnMut(&str, u64, Option<u64>, Option<u32>),
{
    if INSTALL_IN_PROGRESS.swap(true, Ordering::SeqCst) {
        return Err("update_in_progress".into());
    }
    let outcome = install_update_inner(version, &mut progress);
    if outcome.is_err() {
        INSTALL_IN_PROGRESS.store(false, Ordering::SeqCst);
    }
    outcome
}

fn install_update_inner<F>(version: &str, progress: &mut F) -> Result<(), String>
where
    F: FnMut(&str, u64, Option<u64>, Option<u32>),
{
    let version = version.trim().trim_start_matches(['v', 'V']);
    let current = env!("CARGO_PKG_VERSION");
    if !version_is_newer(version, current) {
        return Err("already_up_to_date".into());
    }
    progress("preparing", 0, None, None);
    let user_agent = format!("PolarUninstallerTauri/{current}");
    let update = fetch_published_update(version, &user_agent)?;
    let staging = create_staging_directory()?;
    let staged = staging.join(STANDALONE_ASSET);
    let outcome = (|| -> Result<(), String> {
        if let Some(free) = available_space(&std::env::temp_dir()) {
            let required = update.size.saturating_add(16 * 1024 * 1024);
            if free > 0 && free < required {
                return Err("insufficient_space".into());
            }
        }
        progress("downloading", 0, Some(update.size), Some(0));
        download_update_file(&update, &staged, |downloaded, total| {
            let percent = total.filter(|total| *total > 0).map(|total| {
                ((downloaded.min(total) as u128 * 100) / total as u128) as u32
            });
            progress("downloading", downloaded, total, percent);
        })?;
        progress("verifying", update.size, Some(update.size), Some(100));
        verify_update_file(&staged, &update)?;
        progress("launching", update.size, Some(update.size), Some(100));
        launch_update_helper(&staged, &update.version, &update.sha256)
    })();
    if outcome.is_err() {
        let _ = fs::remove_dir_all(&staging);
    }
    outcome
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
    cleanup_stale_update_dirs();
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

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;
    use std::net::{TcpListener, TcpStream};
    use std::sync::Arc;
    use std::thread::JoinHandle;

    struct FixtureServer {
        base: String,
        stop: Arc<AtomicBool>,
        handle: Option<JoinHandle<()>>,
    }

    impl Drop for FixtureServer {
        fn drop(&mut self) {
            self.stop.store(true, Ordering::SeqCst);
            if let Some(handle) = self.handle.take() {
                let _ = handle.join();
            }
        }
    }

    fn spawn_fixture_server(routes: Vec<(String, u16, Vec<u8>)>) -> FixtureServer {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let port = listener.local_addr().unwrap().port();
        listener.set_nonblocking(true).unwrap();
        let stop = Arc::new(AtomicBool::new(false));
        let stop_thread = stop.clone();
        let routes = Arc::new(routes);
        let handle = std::thread::spawn(move || {
            while !stop_thread.load(Ordering::SeqCst) {
                match listener.accept() {
                    Ok((mut stream, _)) => answer_fixture(&mut stream, &routes),
                    Err(error) if error.kind() == std::io::ErrorKind::WouldBlock => {
                        std::thread::sleep(Duration::from_millis(5));
                    }
                    Err(_) => break,
                }
            }
        });
        FixtureServer {
            base: format!("http://127.0.0.1:{port}"),
            stop,
            handle: Some(handle),
        }
    }

    fn answer_fixture(stream: &mut TcpStream, routes: &[(String, u16, Vec<u8>)]) {
        let _ = stream.set_read_timeout(Some(Duration::from_secs(3)));
        let mut request = Vec::new();
        let mut buffer = [0u8; 4096];
        loop {
            match stream.read(&mut buffer) {
                Ok(0) => break,
                Ok(read) => {
                    request.extend_from_slice(&buffer[..read]);
                    if request.windows(4).any(|window| window == b"\r\n\r\n") {
                        break;
                    }
                }
                Err(_) => break,
            }
        }
        let text = String::from_utf8_lossy(&request);
        let path = text
            .lines()
            .next()
            .and_then(|line| line.split_whitespace().nth(1))
            .unwrap_or("");
        let route = routes.iter().find(|(route_path, _, _)| route_path == path);
        let (code, body) = route
            .map(|(_, code, body)| (*code, body.as_slice()))
            .unwrap_or((404, b"not found".as_slice()));
        let reason = match code {
            200 => "OK",
            404 => "Not Found",
            _ => "Error",
        };
        let header = format!(
            "HTTP/1.1 {code} {reason}\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
            body.len()
        );
        let _ = stream.write_all(header.as_bytes());
        let _ = stream.write_all(body);
        let _ = stream.flush();
    }

    fn sha256_hex(bytes: &[u8]) -> String {
        let mut hasher = Sha256::new();
        hasher.update(bytes);
        to_hex(&hasher.finalize())
    }

    fn release_json(version: &str, size: i64, digest: &str, url: &str) -> Vec<u8> {
        serde_json::json!({
            "tag_name": format!("v{version}"),
            "draft": false,
            "prerelease": false,
            "assets": [{
                "name": STANDALONE_ASSET,
                "size": size,
                "digest": digest,
                "browser_download_url": url,
            }],
        })
        .to_string()
        .into_bytes()
    }

    #[test]
    fn download_url_validation_accepts_only_official_release_links() {
        let official = "https://github.com/Ayh-m1/Polar-Uninstaller/releases/download/v1.2.5/PolarUninstaller.exe";
        assert!(valid_download_url(official, None));
        assert!(valid_download_url(
            "HTTPS://GITHUB.COM/Ayh-m1/Polar-Uninstaller/releases/download/v1.2.5/PolarUninstaller.exe",
            None
        ));
        for bad in [
            "http://github.com/Ayh-m1/Polar-Uninstaller/releases/download/v1.2.5/PolarUninstaller.exe",
            "https://evil.example/Ayh-m1/Polar-Uninstaller/releases/download/v1.2.5/PolarUninstaller.exe",
            "https://github.com/other/repo/releases/download/v1.2.5/PolarUninstaller.exe",
            "https://github.com/Ayh-m1/Polar-Uninstaller/releases/downloadX/v1.2.5/PolarUninstaller.exe",
            "https://github.com@evil.example/Ayh-m1/Polar-Uninstaller/releases/download/v1.2.5/PolarUninstaller.exe",
        ] {
            assert!(!valid_download_url(bad, None), "{bad}");
        }
        let base = "http://127.0.0.1:41234";
        assert!(valid_download_url(
            "http://127.0.0.1:41234/PolarUninstaller.exe",
            Some(base)
        ));
        assert!(!valid_download_url(
            "http://127.0.0.1:41234.evil.example/PolarUninstaller.exe",
            Some(base)
        ));
        assert!(!valid_download_url(
            "http://127.0.0.1:41235/PolarUninstaller.exe",
            Some(base)
        ));
        assert!(!valid_download_url(
            "https://github.com/Ayh-m1/Polar-Uninstaller/releases/download/v1.2.5/PolarUninstaller.exe",
            Some(base)
        ));
    }

    #[test]
    fn published_update_is_fetched_with_digest_and_official_url() {
        let digest = "ab".repeat(32);
        let server = spawn_fixture_server(vec![(
            "/releases/tags/v1.2.5".into(),
            200,
            release_json(
                "1.2.5",
                4096,
                &format!("sha256:{digest}"),
                "https://github.com/Ayh-m1/Polar-Uninstaller/releases/download/v1.2.5/PolarUninstaller.exe",
            ),
        )]);
        let update = fetch_published_update_with("v1.2.5", "PolarTest", &server.base, None).unwrap();
        assert_eq!(update.version, "1.2.5");
        assert_eq!(update.size, 4096);
        assert_eq!(update.sha256, digest);
        assert_eq!(
            update.url,
            "https://github.com/Ayh-m1/Polar-Uninstaller/releases/download/v1.2.5/PolarUninstaller.exe"
        );
    }

    #[test]
    fn published_update_rejects_missing_checksum_foreign_url_and_missing_release() {
        let server = spawn_fixture_server(vec![(
            "/releases/tags/v1.2.5".into(),
            200,
            release_json(
                "1.2.5",
                4096,
                "",
                "https://github.com/Ayh-m1/Polar-Uninstaller/releases/download/v1.2.5/PolarUninstaller.exe",
            ),
        )]);
        assert_eq!(
            fetch_published_update_with("1.2.5", "PolarTest", &server.base, None).unwrap_err(),
            "missing_checksum"
        );

        let server = spawn_fixture_server(vec![(
            "/releases/tags/v1.2.5".into(),
            200,
            release_json(
                "1.2.5",
                4096,
                &format!("sha256:{}", "cd".repeat(32)),
                "https://evil.example/PolarUninstaller.exe",
            ),
        )]);
        assert_eq!(
            fetch_published_update_with("1.2.5", "PolarTest", &server.base, None).unwrap_err(),
            "invalid_url"
        );

        let empty = spawn_fixture_server(Vec::new());
        assert_eq!(
            fetch_published_update_with("1.2.5", "PolarTest", &empty.base, None).unwrap_err(),
            "not_published"
        );
    }

    #[test]
    fn download_and_verify_update_file_from_fixture() {
        let payload = b"fake update payload bytes".to_vec();
        let digest = sha256_hex(&payload);
        let server = spawn_fixture_server(vec![(
            "/PolarUninstaller.exe".into(),
            200,
            payload.clone(),
        )]);
        let update = PublishedUpdate {
            version: "1.2.5".into(),
            url: format!("{}/PolarUninstaller.exe", server.base),
            size: payload.len() as u64,
            sha256: digest.clone(),
        };
        let directory =
            std::env::temp_dir().join(format!("PolarUpdateTest-{}", unique_suffix()));
        fs::create_dir_all(&directory).unwrap();
        let destination = directory.join("PolarUninstaller.exe");
        let mut events: Vec<(u64, Option<u64>)> = Vec::new();
        download_update_file(&update, &destination, |downloaded, total| {
            events.push((downloaded, total));
        })
        .unwrap();
        assert_eq!(fs::read(&destination).unwrap(), payload);
        assert_eq!(
            events.last().copied(),
            Some((payload.len() as u64, Some(payload.len() as u64)))
        );
        assert_eq!(
            verify_update_file(&destination, &update).unwrap_err(),
            "invalid_executable"
        );
        let wrong_size = PublishedUpdate {
            size: payload.len() as u64 + 1,
            ..update.clone()
        };
        let mismatch = directory.join("mismatch.exe");
        assert_eq!(
            download_update_file(&wrong_size, &mismatch, |_, _| {}).unwrap_err(),
            "size_mismatch"
        );
        let _ = fs::remove_dir_all(&directory);
    }

    #[test]
    fn version_comparison_orders_releases() {
        assert!(version_is_newer("1.2.5", "1.2.4"));
        assert!(version_is_newer("v1.10.0", "1.9.9"));
        assert!(!version_is_newer("1.2.4", "1.2.5"));
        assert!(!version_is_newer("1.2.5", "1.2.5"));
        assert!(!version_is_newer("bad", "1.2.4"));
    }

    #[test]
    fn install_update_rejects_versions_that_are_not_newer() {
        let current = env!("CARGO_PKG_VERSION");
        assert_eq!(
            install_update(current, |_, _, _, _| {}).unwrap_err(),
            "already_up_to_date"
        );
        assert_eq!(
            install_update("0.0.1", |_, _, _, _| {}).unwrap_err(),
            "already_up_to_date"
        );
    }

    #[test]
    fn stale_update_dirs_are_cleaned_without_touching_other_folders() {
        let root = std::env::temp_dir().join(format!("PolarUpdateCleanup-{}", unique_suffix()));
        fs::create_dir_all(root.join("PolarTauriUpdate-stale")).unwrap();
        fs::create_dir_all(root.join("PolarWpfUpdate-stale")).unwrap();
        fs::create_dir_all(root.join("KeepMe")).unwrap();
        cleanup_stale_update_dirs_in(&root, Duration::ZERO);
        assert!(!root.join("PolarTauriUpdate-stale").exists());
        assert!(!root.join("PolarWpfUpdate-stale").exists());
        assert!(root.join("KeepMe").exists());
        let _ = fs::remove_dir_all(&root);
    }
}
