use std::fs;
use std::os::windows::fs::MetadataExt;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::time::UNIX_EPOCH;

use crate::models::{ActionResult, BrowserEntry, FolderSizeResult};
use crate::store::add_space_freed;
use crate::util::{
    app_data_dir, dir_size, force_remove_path, has_reparse_component,
    is_protected_or_ancestor, normalize_path,
};
use crate::winapi;

const FILE_ATTRIBUTE_HIDDEN: u32 = 0x2;
const FILE_ATTRIBUTE_SYSTEM: u32 = 0x4;
const FILE_ATTRIBUTE_DIRECTORY: u32 = 0x10;
const FILE_ATTRIBUTE_REPARSE_POINT: u32 = 0x400;

fn modified_millis(meta: &fs::Metadata) -> Option<i64> {
    meta.modified()
        .ok()
        .and_then(|t| t.duration_since(UNIX_EPOCH).ok())
        .map(|d| d.as_millis() as i64)
}

fn created_millis(meta: &fs::Metadata) -> Option<i64> {
    meta.created()
        .ok()
        .and_then(|t| t.duration_since(UNIX_EPOCH).ok())
        .map(|d| d.as_millis() as i64)
}

pub fn list_roots_inner() -> Vec<BrowserEntry> {
    let mut out = Vec::new();
    for (letter, root, label, total, free, kind) in winapi::list_drives_raw() {
        let display_label = if label.trim().is_empty() {
            if kind == 2 {
                "Removable Disk".to_string()
            } else {
                "Local Disk".to_string()
            }
        } else {
            label
        };
        out.push(BrowserEntry {
            name: format!("{} ({}:)", display_label, letter),
            path: root,
            is_dir: true,
            size: None,
            modified: None,
            created: None,
            hidden: false,
            extension: String::new(),
            is_drive: true,
            is_reparse: false,
            drive_total: Some(total),
            drive_free: Some(free),
        });
    }
    out
}

pub fn list_directory_inner(path: &str, show_hidden: bool) -> Result<Vec<BrowserEntry>, String> {
    let trimmed = path.trim();
    if trimmed.is_empty() || trimmed.eq_ignore_ascii_case("this pc") || trimmed.eq_ignore_ascii_case("::roots") {
        return Ok(list_roots_inner());
    }
    let expanded = crate::util::expand_env(trimmed);
    let dir = PathBuf::from(&expanded);
    if !dir.is_absolute() {
        return Err("Enter a full folder path, for example C:\\Users.".into());
    }
    let meta = fs::metadata(&dir).map_err(|e| format!("Cannot open folder: {}", e))?;
    if !meta.is_dir() {
        return Err("This path is not a folder.".into());
    }
    let rd = fs::read_dir(&dir).map_err(|e| format!("Cannot open folder: {}", e))?;
    let mut out = Vec::new();
    for entry in rd.flatten() {
        let p = entry.path();
        let Ok(smeta) = fs::symlink_metadata(&p) else {
            continue;
        };
        let attrs = smeta.file_attributes();
        let hidden = attrs & (FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM) != 0;
        if hidden && !show_hidden {
            continue;
        }
        let is_reparse = attrs & FILE_ATTRIBUTE_REPARSE_POINT != 0;
        // Reparse-point directories (junctions/symlinks) must stay folders;
        // symlink_metadata reports them as links rather than directories.
        let is_dir = attrs & FILE_ATTRIBUTE_DIRECTORY != 0;
        let name = entry.file_name().to_string_lossy().to_string();
        let extension = if is_dir {
            String::new()
        } else {
            p.extension().map(|e| e.to_string_lossy().to_lowercase()).unwrap_or_default()
        };
        let (size, modified) = if is_dir {
            (None, modified_millis(&smeta))
        } else {
            (Some(smeta.len()), modified_millis(&smeta))
        };
        let created = created_millis(&smeta);
        out.push(BrowserEntry {
            name,
            path: p.to_string_lossy().to_string(),
            is_dir,
            size,
            modified,
            created,
            hidden,
            extension,
            is_drive: false,
            is_reparse,
            drive_total: None,
            drive_free: None,
        });
    }
    Ok(out)
}

pub fn folder_size_inner(path: &str) -> FolderSizeResult {
    let p = Path::new(path);
    if !p.exists() {
        return FolderSizeResult {
            bytes: 0,
            files: 0,
            directories: 0,
            ok: false,
            cancelled: false,
        };
    }
    let (bytes, files, directories) = dir_size(p);
    FolderSizeResult {
        bytes,
        files,
        directories,
        ok: true,
        cancelled: false,
    }
}

fn validate_deletable(raw: &str) -> Result<PathBuf, String> {
    let trimmed = raw.trim().trim_matches('"');
    if trimmed.is_empty() {
        return Err("Empty path.".into());
    }
    let p = PathBuf::from(trimmed);
    if !p.is_absolute() {
        return Err("Only absolute paths can be deleted.".into());
    }
    if has_reparse_component(&p) || fs::symlink_metadata(&p).map(|m| m.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0).unwrap_or(false) {
        return Err("Deleting through a symbolic link, junction or reparse point is not allowed.".into());
    }
    let normalized = normalize_path(trimmed);
    let normalized_path = PathBuf::from(&normalized);
    let s = normalized_path.to_string_lossy();
    if s.len() <= 3 || is_protected_or_ancestor(&s) {
        return Err("This is a protected system location and is never deleted.".into());
    }
    let app_dir = app_data_dir().to_string_lossy().to_ascii_lowercase();
    let lower = s.to_ascii_lowercase();
    if lower == app_dir || app_dir.starts_with(&format!("{}\\", lower)) {
        return Err("Polar Uninstaller's own data location is protected.".into());
    }
    if !normalized_path.exists() {
        return Err("The item no longer exists.".into());
    }
    Ok(normalized_path)
}

/// Deletes files or folders: to the Recycle Bin, or permanently when `permanent` is true.
pub fn delete_paths_inner(paths: Vec<String>, permanent: bool) -> Vec<ActionResult> {
    let mut results: Vec<ActionResult> = Vec::new();
    let mut valid: Vec<(String, PathBuf, u64)> = Vec::new();
    for raw in &paths {
        match validate_deletable(raw) {
            Ok(p) => {
                let size = if p.is_dir() {
                    dir_size(&p).0
                } else {
                    fs::metadata(&p).map(|m| m.len()).unwrap_or(0)
                };
                valid.push((raw.clone(), p, size));
            }
            Err(e) => results.push(ActionResult {
                path: raw.clone(),
                success: false,
                error: Some(e),
                freed_bytes: 0,
            }),
        }
    }
    if valid.is_empty() {
        return results;
    }
    if permanent {
        let mut total_freed = 0u64;
        for (raw, p, size) in valid {
            match force_remove_path(&p) {
                Ok(()) => {
                    total_freed += size;
                    results.push(ActionResult {
                        path: raw,
                        success: true,
                        error: None,
                        freed_bytes: size,
                    });
                }
                Err(e) => results.push(ActionResult {
                    path: raw,
                    success: false,
                    error: Some(e.to_string()),
                    freed_bytes: 0,
                }),
            }
        }
        if total_freed > 0 {
            add_space_freed(
                &format!(
                    "delete:{}:{:x}",
                    chrono::Local::now().timestamp_nanos_opt().unwrap_or(0),
                    crate::util::fnv1a(&paths.join("|"))
                ),
                total_freed,
            );
        }
    } else {
        let raw_paths: Vec<String> = valid.iter().map(|(_, p, _)| p.to_string_lossy().to_string()).collect();
        match winapi::recycle_paths(&raw_paths) {
            Ok(()) => {
                for (raw, p, size) in valid {
                    if p.exists() {
                        results.push(ActionResult {
                            path: raw,
                            success: false,
                            error: Some("Windows did not move this item to the Recycle Bin.".into()),
                            freed_bytes: 0,
                        });
                    } else {
                        results.push(ActionResult {
                            path: raw,
                            success: true,
                            error: None,
                            freed_bytes: size,
                        });
                    }
                }
            }
            Err(e) => {
                for (raw, _, _) in valid {
                    results.push(ActionResult {
                        path: raw,
                        success: false,
                        error: Some(e.clone()),
                        freed_bytes: 0,
                    });
                }
            }
        }
    }
    results
}

pub fn open_path_inner(path: &str) -> Result<(), String> {
    let p = Path::new(path);
    if !p.exists() {
        return Err("The item no longer exists.".into());
    }
    winapi::shell_open(&p.to_string_lossy(), None)
}

pub fn reveal_path_inner(path: &str) -> Result<(), String> {
    let p = PathBuf::from(path);
    if !p.exists() {
        return Err("The item no longer exists.".into());
    }
    let arg = format!("/select,{}", p.to_string_lossy());
    Command::new("explorer.exe")
        .arg(arg)
        .spawn()
        .map(|_| ())
        .map_err(|e| e.to_string())
}

#[derive(serde::Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SpecialFolders {
    pub home: String,
    pub desktop: String,
    pub documents: String,
    pub downloads: String,
}

fn existing_or_parent(candidate: PathBuf, fallback: PathBuf) -> String {
    if candidate.exists() {
        candidate.to_string_lossy().to_string()
    } else {
        fallback.to_string_lossy().to_string()
    }
}

pub fn special_folders_inner() -> SpecialFolders {
    let home = std::env::var_os("USERPROFILE")
        .map(PathBuf::from)
        .unwrap_or_else(|| PathBuf::from(r"C:\Users"));
    let desktop_path = crate::util::desktop_dirs()
        .into_iter()
        .next()
        .unwrap_or_else(|| home.join("Desktop"));
    let desktop = existing_or_parent(desktop_path, home.join("Desktop"));
    let documents = existing_or_parent(home.join("Documents"), home.join("Documents"));
    let downloads = existing_or_parent(home.join("Downloads"), home.join("Downloads"));
    SpecialFolders {
        home: home.to_string_lossy().to_string(),
        desktop,
        documents,
        downloads,
    }
}
