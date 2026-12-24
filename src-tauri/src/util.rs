use std::ffi::{c_void, OsStr};
use std::fs;
use std::io::Write;
use std::os::windows::ffi::OsStrExt;
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::Command;

pub const CREATE_NO_WINDOW: u32 = 0x0800_0000;

#[repr(C)]
struct KnownFolderGuid {
    data1: u32,
    data2: u16,
    data3: u16,
    data4: [u8; 8],
}

const FOLDERID_DESKTOP: KnownFolderGuid = KnownFolderGuid {
    data1: 0xB4BF_CC3A,
    data2: 0xDB2C,
    data3: 0x424C,
    data4: [0xB0, 0x29, 0x7F, 0xE9, 0x9A, 0x87, 0xC6, 0x41],
};
const FOLDERID_PUBLIC_DESKTOP: KnownFolderGuid = KnownFolderGuid {
    data1: 0xC4AA_340D,
    data2: 0xF20F,
    data3: 0x4863,
    data4: [0xAF, 0xEF, 0xF8, 0x7E, 0xF2, 0xE6, 0xBA, 0x25],
};
const FOLDERID_START_MENU: KnownFolderGuid = KnownFolderGuid {
    data1: 0x625B_53C3,
    data2: 0xAB48,
    data3: 0x4EC1,
    data4: [0xBA, 0x1F, 0xA1, 0xEF, 0x41, 0x46, 0xFC, 0x19],
};
const FOLDERID_COMMON_START_MENU: KnownFolderGuid = KnownFolderGuid {
    data1: 0xA411_5719,
    data2: 0xD62E,
    data3: 0x491D,
    data4: [0xAA, 0x7C, 0xE7, 0x4B, 0x8B, 0xE3, 0xB0, 0x67],
};
const FOLDERID_PROGRAMS: KnownFolderGuid = KnownFolderGuid {
    data1: 0xA77F_5D77,
    data2: 0x2E2B,
    data3: 0x44C3,
    data4: [0xA6, 0xA2, 0xAB, 0xA6, 0x01, 0x05, 0x4A, 0x51],
};
const FOLDERID_COMMON_PROGRAMS: KnownFolderGuid = KnownFolderGuid {
    data1: 0x0139_D44E,
    data2: 0x6AFE,
    data3: 0x49F2,
    data4: [0x86, 0x90, 0x3D, 0xAF, 0xCA, 0xE6, 0xFF, 0xB8],
};
const FOLDERID_DOWNLOADS: KnownFolderGuid = KnownFolderGuid {
    data1: 0x374D_E290,
    data2: 0x123F,
    data3: 0x4565,
    data4: [0x91, 0x64, 0x39, 0xC4, 0x92, 0x5E, 0x46, 0x7B],
};

#[link(name = "shell32")]
unsafe extern "system" {
    fn SHGetKnownFolderPath(
        rfid: *const KnownFolderGuid,
        dw_flags: u32,
        h_token: *mut c_void,
        ppsz_path: *mut *mut u16,
    ) -> i32;
}

#[link(name = "ole32")]
unsafe extern "system" {
    fn CoTaskMemFree(pv: *mut c_void);
}

/// Resolves a Windows Known Folder, honoring OneDrive/redirection (unlike
/// blindly appending `Desktop` to `%USERPROFILE%`).
fn known_folder_path(guid: &KnownFolderGuid) -> Option<PathBuf> {
    let mut ptr: *mut u16 = std::ptr::null_mut();
    let hr = unsafe { SHGetKnownFolderPath(guid, 0, std::ptr::null_mut(), &mut ptr) };
    if hr < 0 || ptr.is_null() {
        return None;
    }
    let mut len = 0usize;
    unsafe {
        while *ptr.add(len) != 0 {
            len += 1;
        }
    }
    let text = unsafe { String::from_utf16_lossy(std::slice::from_raw_parts(ptr, len)) };
    unsafe {
        CoTaskMemFree(ptr as *mut c_void);
    }
    if text.trim().is_empty() {
        None
    } else {
        Some(PathBuf::from(text))
    }
}

fn dedupe_existing_dirs(paths: Vec<PathBuf>) -> Vec<PathBuf> {
    let mut seen: Vec<String> = Vec::new();
    let mut out: Vec<PathBuf> = Vec::new();
    for path in paths {
        if !path.is_dir() {
            continue;
        }
        let key = path
            .to_string_lossy()
            .trim_end_matches(['\\', '/'])
            .to_ascii_lowercase();
        if key.is_empty() || seen.contains(&key) {
            continue;
        }
        seen.push(key);
        out.push(path);
    }
    out
}

/// All real Desktop folders: Known Folder (honors OneDrive redirects), public
/// desktop and the classic environment fallbacks.
pub fn desktop_dirs() -> Vec<PathBuf> {
    let mut paths: Vec<PathBuf> = Vec::new();
    if let Some(p) = known_folder_path(&FOLDERID_DESKTOP) {
        paths.push(p);
    }
    if let Some(p) = known_folder_path(&FOLDERID_PUBLIC_DESKTOP) {
        paths.push(p);
    }
    for var in ["USERPROFILE", "PUBLIC", "OneDrive", "OneDriveConsumer", "OneDriveCommercial"] {
        if let Some(base) = std::env::var_os(var) {
            paths.push(PathBuf::from(base).join("Desktop"));
        }
    }
    dedupe_existing_dirs(paths)
}

/// All real Start Menu roots (Programs folders plus the Start Menu roots).
pub fn start_menu_program_dirs() -> Vec<PathBuf> {
    let mut paths: Vec<PathBuf> = Vec::new();
    for guid in [
        &FOLDERID_PROGRAMS,
        &FOLDERID_COMMON_PROGRAMS,
        &FOLDERID_START_MENU,
        &FOLDERID_COMMON_START_MENU,
    ] {
        if let Some(p) = known_folder_path(guid) {
            paths.push(p);
        }
    }
    if let Some(base) = std::env::var_os("APPDATA") {
        paths.push(PathBuf::from(base).join(r"Microsoft\Windows\Start Menu\Programs"));
    }
    if let Some(base) = std::env::var_os("PROGRAMDATA") {
        paths.push(PathBuf::from(base).join(r"Microsoft\Windows\Start Menu\Programs"));
    }
    dedupe_existing_dirs(paths)
}

/// Real Downloads folders: Known Folder (honors redirects) plus classic
/// profile/OneDrive fallbacks. Used to recover a removed app's logo from its
/// still-downloaded installer when no leftovers remain.
pub fn download_dirs() -> Vec<PathBuf> {
    let mut paths: Vec<PathBuf> = Vec::new();
    if let Some(p) = known_folder_path(&FOLDERID_DOWNLOADS) {
        paths.push(p);
    }
    for var in ["USERPROFILE", "OneDrive", "OneDriveConsumer", "OneDriveCommercial"] {
        if let Some(base) = std::env::var_os(var) {
            paths.push(PathBuf::from(base).join("Downloads"));
        }
    }
    dedupe_existing_dirs(paths)
}

pub fn app_data_dir() -> PathBuf {
    let base = std::env::var_os("LOCALAPPDATA")
        .map(PathBuf::from)
        .unwrap_or_else(|| std::env::temp_dir());
    base.join("PolarUninstaller")
}

pub fn diagnostic_dir() -> PathBuf {
    app_data_dir().join("Diagnostics")
}

pub fn ensure_dir(path: &Path) -> std::io::Result<()> {
    fs::create_dir_all(path)
}

pub fn fnv1a(s: &str) -> u64 {
    let mut h: u64 = 0xcbf29ce484222325;
    for b in s.as_bytes() {
        h ^= *b as u64;
        h = h.wrapping_mul(0x100000001b3);
    }
    h
}

pub fn now_iso() -> String {
    chrono::Local::now().format("%Y-%m-%dT%H:%M:%S%.3f%:z").to_string()
}

pub fn date_key() -> String {
    chrono::Local::now().format("%Y-%m-%d").to_string()
}

pub fn to_wide(s: &str) -> Vec<u16> {
    OsStr::new(s).encode_wide().chain(std::iter::once(0)).collect()
}

pub fn from_wide(buf: &[u16]) -> String {
    let end = buf.iter().position(|c| *c == 0).unwrap_or(buf.len());
    String::from_utf16_lossy(&buf[..end])
}

pub fn atomic_write(path: &Path, content: &str) -> std::io::Result<()> {
    if let Some(parent) = path.parent() {
        fs::create_dir_all(parent)?;
    }
    let tmp = path.with_extension(format!(
        "{}.tmp",
        std::process::id()
    ));
    {
        let mut file = fs::File::create(&tmp)?;
        file.write_all(content.as_bytes())?;
        file.sync_all().ok();
    }
    if let Err(err) = fs::rename(&tmp, path) {
        let _ = fs::copy(&tmp, path);
        let _ = fs::remove_file(&tmp);
        if !path.exists() {
            return Err(err);
        }
    }
    Ok(())
}

pub fn read_json<T: serde::de::DeserializeOwned>(path: &Path) -> Option<T> {
    let raw = fs::read_to_string(path).ok()?;
    if raw.len() > 32 * 1024 * 1024 {
        return None;
    }
    serde_json::from_str(&raw).ok()
}

pub fn write_json<T: serde::Serialize>(path: &Path, value: &T) -> Result<(), String> {
    let raw = serde_json::to_string(value).map_err(|e| e.to_string())?;
    atomic_write(path, &raw).map_err(|e| e.to_string())
}

pub fn normalize_path(path: &str) -> String {
    let trimmed = path.trim().trim_matches('"');
    let expanded = expand_env(trimmed);
    let mut p = PathBuf::from(&expanded);
    if let Ok(canon) = fs::canonicalize(&p) {
        p = strip_verbatim(&canon);
    } else if !p.is_absolute() {
        // Keep as-is; caller will validate.
    }
    let s = p.to_string_lossy().to_string();
    if s.len() > 3 {
        s.trim_end_matches(['\\', '/']).to_string()
    } else {
        s
    }
}

pub fn strip_verbatim(path: &Path) -> PathBuf {
    let s = path.to_string_lossy();
    if let Some(rest) = s.strip_prefix(r"\\?\UNC\") {
        PathBuf::from(format!(r"\\{}", rest))
    } else if let Some(rest) = s.strip_prefix(r"\\?\") {
        PathBuf::from(rest)
    } else {
        path.to_path_buf()
    }
}

pub fn expand_env(input: &str) -> String {
    let mut out = String::new();
    let chars: Vec<char> = input.chars().collect();
    let mut i = 0;
    while i < chars.len() {
        if chars[i] == '%' {
            if let Some(end) = chars[i + 1..].iter().position(|c| *c == '%') {
                let name: String = chars[i + 1..i + 1 + end].iter().collect();
                if !name.is_empty() && !name.contains('\\') && !name.contains('/') {
                    if let Ok(value) = std::env::var(&name) {
                        out.push_str(&value);
                        i = i + end + 2;
                        continue;
                    }
                }
            }
        }
        out.push(chars[i]);
        i += 1;
    }
    out
}

pub fn run_command(program: &str, args: &[&str], timeout_ms: u64) -> Result<(i32, String, String), String> {
    let mut cmd = Command::new(program);
    cmd.args(args);
    cmd.creation_flags(CREATE_NO_WINDOW);
    cmd.stdin(std::process::Stdio::null());
    match cmd.output() {
        Ok(output) => Ok((
            output.status.code().unwrap_or(-1),
            String::from_utf8_lossy(&output.stdout).to_string(),
            String::from_utf8_lossy(&output.stderr).to_string(),
        )),
        Err(e) => {
            let _ = timeout_ms;
            Err(e.to_string())
        }
    }
}

pub fn run_powershell(script: &str, timeout_ms: u64) -> Result<(i32, String, String), String> {
    let mut cmd = Command::new("powershell.exe");
    cmd.args([
        "-NoProfile",
        "-NonInteractive",
        "-ExecutionPolicy",
        "Bypass",
        "-Command",
        script,
    ]);
    cmd.creation_flags(CREATE_NO_WINDOW);
    cmd.stdin(std::process::Stdio::null());
    let child = cmd
        .stdout(std::process::Stdio::piped())
        .stderr(std::process::Stdio::piped())
        .spawn()
        .map_err(|e| e.to_string())?;
    let start = std::time::Instant::now();
    let mut child = child;
    loop {
        match child.try_wait() {
            Ok(Some(_)) => break,
            Ok(None) => {
                if start.elapsed().as_millis() as u64 > timeout_ms {
                    let _ = child.kill();
                    return Err("PowerShell command timed out.".into());
                }
                std::thread::sleep(std::time::Duration::from_millis(40));
            }
            Err(e) => return Err(e.to_string()),
        }
    }
    let output = child.wait_with_output().map_err(|e| e.to_string())?;
    Ok((
        output.status.code().unwrap_or(-1),
        String::from_utf8_lossy(&output.stdout).to_string(),
        String::from_utf8_lossy(&output.stderr).to_string(),
    ))
}

pub fn dir_size(path: &Path) -> (u64, u64, u64) {
    let mut bytes = 0u64;
    let mut files = 0u64;
    let mut dirs = 0u64;
    if let Ok(meta) = fs::symlink_metadata(path) {
        if meta.file_type().is_file() {
            return (meta.len(), 1, 0);
        }
    }
    let walker = walkdir::WalkDir::new(path)
        .follow_links(false)
        .into_iter()
        .filter_entry(|e| !e.file_type().is_symlink());
    for entry in walker.flatten() {
        let ft = entry.file_type();
        if ft.is_file() {
            if let Ok(meta) = entry.metadata() {
                bytes = bytes.saturating_add(meta.len());
                files += 1;
            }
        } else if ft.is_dir() && entry.depth() > 0 {
            dirs += 1;
        }
    }
    (bytes, files, dirs)
}

pub fn is_protected_root(path: &str) -> bool {
    let p = path.trim_end_matches(['\\', '/']).to_ascii_lowercase();
    if p.len() <= 2 && p.ends_with(':') {
        return true;
    }
    let env_names = [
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
    ];
    for name in env_names {
        if let Ok(v) = std::env::var(name) {
            let v = v.trim_end_matches(['\\', '/']).to_ascii_lowercase();
            if !v.is_empty() && p == v {
                return true;
            }
        }
    }
    let system_drive = std::env::var("SystemDrive").unwrap_or_else(|_| "C:".into());
    let specials = [
        format!("{}\\Windows", system_drive),
        format!("{}\\Program Files", system_drive),
        format!("{}\\Program Files (x86)", system_drive),
        format!("{}\\ProgramData", system_drive),
        format!("{}\\Users", system_drive),
    ];
    for s in specials {
        if p == s.to_ascii_lowercase() {
            return true;
        }
    }
    // Never allow deleting the drive containing Windows through a browser operation.
    false
}

pub fn is_protected_or_ancestor(path: &str) -> bool {
    if is_protected_root(path) {
        return true;
    }
    let p = path.trim_end_matches(['\\', '/']).to_ascii_lowercase();
    let protected = [
        std::env::var("SystemRoot").unwrap_or_else(|_| r"C:\Windows".into()),
        std::env::var("ProgramFiles").unwrap_or_else(|_| r"C:\Program Files".into()),
        std::env::var("ProgramFiles(x86)").unwrap_or_else(|_| r"C:\Program Files (x86)".into()),
        std::env::var("ProgramData").unwrap_or_else(|_| r"C:\ProgramData".into()),
    ];
    for item in protected {
        let item = item.trim_end_matches(['\\', '/']).to_ascii_lowercase();
        if item.starts_with(&format!("{}\\", p)) {
            return true;
        }
        if let Some(home) = std::env::var_os("USERPROFILE") {
            let home = PathBuf::from(home).to_string_lossy().trim_end_matches(['\\', '/']).to_ascii_lowercase();
            if home.starts_with(&format!("{}\\", p)) {
                return true;
            }
        }
    }
    false
}

pub fn has_reparse_component(path: &Path) -> bool {
    use std::os::windows::fs::MetadataExt;
    const FILE_ATTRIBUTE_REPARSE_POINT: u32 = 0x0400;
    let mut current = PathBuf::new();
    for comp in path.components() {
        current.push(comp);
        let s = current.to_string_lossy();
        if s.len() <= 3 {
            continue;
        }
        if let Ok(meta) = fs::symlink_metadata(&current) {
            if meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0 {
                return true;
            }
        }
    }
    false
}

/// Removes a file or directory tree, clearing read-only attributes first.
pub fn force_remove_path(path: &Path) -> std::io::Result<()> {
    let meta = fs::symlink_metadata(path)?;
    if meta.file_type().is_dir() && !meta.file_type().is_symlink() {
        let mut entries: Vec<PathBuf> = walkdir::WalkDir::new(path)
            .follow_links(false)
            .contents_first(true)
            .into_iter()
            .filter_map(|e| e.ok())
            .map(|e| e.into_path())
            .collect();
        entries.sort_by_key(|p| std::cmp::Reverse(p.components().count()));
        for entry in entries {
            if entry == path {
                continue;
            }
            if let Ok(m) = fs::symlink_metadata(&entry) {
                if m.file_type().is_dir() && !m.file_type().is_symlink() {
                    let _ = fs::remove_dir(&entry);
                } else {
                    let mut perms = m.permissions();
                    if perms.readonly() {
                        perms.set_readonly(false);
                        let _ = fs::set_permissions(&entry, perms);
                    }
                    let _ = fs::remove_file(&entry);
                }
            }
        }
        let mut perms = fs::symlink_metadata(path)?.permissions();
        if perms.readonly() {
            perms.set_readonly(false);
            let _ = fs::set_permissions(path, perms);
        }
        fs::remove_dir(path)
    } else {
        let mut perms = meta.permissions();
        if perms.readonly() {
            perms.set_readonly(false);
            fs::set_permissions(path, perms)?;
        }
        fs::remove_file(path)
    }
}
