use std::fs;
use std::path::{Path, PathBuf};
use std::sync::{Mutex, OnceLock};

use crate::models::{ActionResult, QuarantineEntry};
use crate::util::{app_data_dir, dir_size, fnv1a, now_iso, read_json, write_json};

fn manifest_lock() -> &'static Mutex<()> {
    static LOCK: OnceLock<Mutex<()>> = OnceLock::new();
    LOCK.get_or_init(|| Mutex::new(()))
}

pub fn quarantine_root() -> PathBuf {
    app_data_dir().join("Quarantine")
}

fn manifest_path() -> PathBuf {
    quarantine_root().join("quarantine.json")
}

pub fn load_entries() -> Vec<QuarantineEntry> {
    read_json::<Vec<QuarantineEntry>>(&manifest_path()).unwrap_or_default()
}

fn save_entries(entries: &[QuarantineEntry]) {
    let _ = write_json(&manifest_path(), &entries.to_vec());
}

fn copy_dir_all(src: &Path, dst: &Path) -> std::io::Result<()> {
    fs::create_dir_all(dst)?;
    for entry in fs::read_dir(src)? {
        let entry = entry?;
        let file_type = entry.file_type()?;
        if file_type.is_symlink() {
            continue;
        }
        let dest = dst.join(entry.file_name());
        if file_type.is_dir() {
            copy_dir_all(&entry.path(), &dest)?;
        } else {
            fs::copy(entry.path(), &dest)?;
        }
    }
    Ok(())
}

fn remove_any(path: &Path) -> std::io::Result<()> {
    let meta = fs::symlink_metadata(path)?;
    if meta.file_type().is_dir() && !meta.file_type().is_symlink() {
        fs::remove_dir_all(path)
    } else {
        let mut perms = meta.permissions();
        if perms.readonly() {
            perms.set_readonly(false);
            let _ = fs::set_permissions(path, perms);
        }
        fs::remove_file(path)
    }
}

/// Moves items into Polar Quarantine. Returns one outcome per path.
pub fn quarantine_paths(paths: &[String], owner: &str, label: &str) -> Vec<ActionResult> {
    let _guard = manifest_lock().lock().unwrap();
    let mut entries = load_entries();
    let root = quarantine_root();
    let _ = fs::create_dir_all(root.join("items"));
    let mut results = Vec::new();
    for raw in paths {
        let p = PathBuf::from(raw);
        if !p.exists() {
            results.push(ActionResult {
                path: raw.clone(),
                success: false,
                error: Some("The item no longer exists.".into()),
                freed_bytes: 0,
            });
            continue;
        }
        let meta = match fs::symlink_metadata(&p) {
            Ok(m) => m,
            Err(e) => {
                results.push(ActionResult {
                    path: raw.clone(),
                    success: false,
                    error: Some(e.to_string()),
                    freed_bytes: 0,
                });
                continue;
            }
        };
        let is_dir = meta.is_dir();
        if meta.file_type().is_symlink() {
            results.push(ActionResult {
                path: raw.clone(),
                success: false,
                error: Some("Symbolic links and junctions are never quarantined.".into()),
                freed_bytes: 0,
            });
            continue;
        }
        let size = if is_dir { dir_size(&p).0 } else { meta.len() };
        let name = p
            .file_name()
            .map(|n| n.to_string_lossy().to_string())
            .unwrap_or_else(|| "item".into());
        let id = format!(
            "{}-{:x}",
            chrono::Local::now().timestamp_millis(),
            fnv1a(raw) & 0xffff_ffff
        );
        let bucket = root.join("items").join(&id);
        if let Err(e) = fs::create_dir_all(&bucket) {
            results.push(ActionResult {
                path: raw.clone(),
                success: false,
                error: Some(e.to_string()),
                freed_bytes: 0,
            });
            continue;
        }
        let stored = bucket.join(&name);
        let moved = match fs::rename(&p, &stored) {
            Ok(_) => Ok(()),
            Err(_) => {
                let copy_result = if is_dir {
                    copy_dir_all(&p, &stored)
                } else {
                    fs::create_dir_all(&bucket)
                        .and_then(|_| fs::copy(&p, &stored).map(|_| ()))
                };
                copy_result.and_then(|_| remove_any(&p))
            }
        };
        match moved {
            Ok(()) => {
                entries.push(QuarantineEntry {
                    id: id.clone(),
                    original_path: raw.clone(),
                    stored_path: stored.to_string_lossy().to_string(),
                    size_bytes: size,
                    kind: if is_dir { "folder".into() } else { "file".into() },
                    label: label.to_string(),
                    owner: owner.to_string(),
                    quarantined_at: now_iso(),
                });
                results.push(ActionResult {
                    path: raw.clone(),
                    success: true,
                    error: None,
                    freed_bytes: size,
                });
            }
            Err(e) => {
                let _ = fs::remove_dir_all(&bucket);
                results.push(ActionResult {
                    path: raw.clone(),
                    success: false,
                    error: Some(e.to_string()),
                    freed_bytes: 0,
                });
            }
        }
    }
    save_entries(&entries);
    results
}

pub fn restore_entries(ids: &[String]) -> Vec<ActionResult> {
    let _guard = manifest_lock().lock().unwrap();
    let mut entries = load_entries();
    let mut results = Vec::new();
    let mut remaining = Vec::new();
    for entry in entries.drain(..) {
        if !ids.iter().any(|id| id == &entry.id) {
            remaining.push(entry);
            continue;
        }
        let stored = PathBuf::from(&entry.stored_path);
        let original = PathBuf::from(&entry.original_path);
        if !stored.exists() {
            results.push(ActionResult {
                path: entry.original_path.clone(),
                success: false,
                error: Some("The quarantined copy is missing.".into()),
                freed_bytes: 0,
            });
            continue;
        }
        if original.exists() {
            results.push(ActionResult {
                path: entry.original_path.clone(),
                success: false,
                error: Some("An item already exists at the original location.".into()),
                freed_bytes: 0,
            });
            remaining.push(entry);
            continue;
        }
        if let Some(parent) = original.parent() {
            if let Err(e) = fs::create_dir_all(parent) {
                results.push(ActionResult {
                    path: entry.original_path.clone(),
                    success: false,
                    error: Some(e.to_string()),
                    freed_bytes: 0,
                });
                remaining.push(entry);
                continue;
            }
        }
        let restored = match fs::rename(&stored, &original) {
            Ok(_) => Ok(()),
            Err(_) => {
                let copy_result = if stored.is_dir() {
                    copy_dir_all(&stored, &original)
                } else {
                    fs::copy(&stored, &original).map(|_| ())
                };
                copy_result.and_then(|_| remove_any(&stored))
            }
        };
        match restored {
            Ok(()) => {
                if let Some(bucket) = stored.parent() {
                    let _ = fs::remove_dir(bucket);
                }
                results.push(ActionResult {
                    path: entry.original_path.clone(),
                    success: true,
                    error: None,
                    freed_bytes: entry.size_bytes,
                });
            }
            Err(e) => {
                results.push(ActionResult {
                    path: entry.original_path.clone(),
                    success: false,
                    error: Some(e.to_string()),
                    freed_bytes: 0,
                });
                remaining.push(entry);
            }
        }
    }
    save_entries(&remaining);
    results
}

pub fn delete_entries(ids: &[String]) -> Vec<ActionResult> {
    let _guard = manifest_lock().lock().unwrap();
    let mut entries = load_entries();
    let mut results = Vec::new();
    let mut remaining = Vec::new();
    for entry in entries.drain(..) {
        if !ids.iter().any(|id| id == &entry.id) {
            remaining.push(entry);
            continue;
        }
        let stored = PathBuf::from(&entry.stored_path);
        let mut freed = 0u64;
        let outcome = if stored.exists() {
            freed = if stored.is_dir() { dir_size(&stored).0 } else { fs::metadata(&stored).map(|m| m.len()).unwrap_or(0) };
            remove_any(&stored)
        } else {
            Ok(())
        };
        match outcome {
            Ok(()) => {
                if let Some(bucket) = stored.parent() {
                    let _ = fs::remove_dir(bucket);
                }
                results.push(ActionResult {
                    path: entry.original_path.clone(),
                    success: true,
                    error: None,
                    freed_bytes: freed,
                });
            }
            Err(e) => {
                results.push(ActionResult {
                    path: entry.original_path.clone(),
                    success: false,
                    error: Some(e.to_string()),
                    freed_bytes: 0,
                });
                remaining.push(entry);
            }
        }
    }
    save_entries(&remaining);
    let root = quarantine_root().join("items");
    let _ = fs::read_dir(&root).map(|rd| {
        for e in rd.flatten() {
            if e.path().is_dir() && fs::read_dir(e.path()).map(|mut d| d.next().is_none()).unwrap_or(false) {
                let _ = fs::remove_dir(e.path());
            }
        }
    });
    results
}
