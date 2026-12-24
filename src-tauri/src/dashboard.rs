use std::fs;
use std::path::{Path, PathBuf};
use std::sync::atomic::Ordering;
use std::time::Instant;

use crate::models::{
    DashboardStats, DriveInfo, HomeSummary, ManualItem, StorageItem, StorageScanResult,
};
use crate::state::AppState;
use crate::store;
use crate::util::{
    app_data_dir, dir_size, is_protected_or_ancestor, normalize_path, read_json, write_json,
};
use crate::winapi;

fn format_gb(bytes: u64) -> String {
    format!("{:.1} GB", bytes as f64 / 1_073_741_824.0)
}

pub fn drives_inner() -> Vec<DriveInfo> {
    let mut out = Vec::new();
    for (letter, root, label, total, free, kind) in winapi::list_drives_raw() {
        let used = total.saturating_sub(free);
        out.push(DriveInfo {
            name: format!("{} ({}:)", if label.trim().is_empty() { if kind == 2 { "Removable Disk" } else { "Local Disk" } } else { &label }, letter),
            letter: letter.to_string(),
            root,
            label,
            total,
            free,
            used,
            kind: if kind == 2 { "removable".into() } else { "fixed".into() },
        });
    }
    out
}

pub fn system_drive() -> String {
    std::env::var("SystemDrive").unwrap_or_else(|_| "C:".into())
}

pub fn dashboard_stats_inner(state: &AppState) -> DashboardStats {
    let programs = crate::inventory::scan_inventory_inner(state, false).len();
    let history = store::refresh_history_sizes();
    let metrics = store::load_metrics();
    DashboardStats {
        programs,
        space_freed: store::space_freed_total(),
        history,
        metrics,
        drives: drives_inner(),
        system_drive: system_drive(),
    }
}

pub fn home_summary_inner(state: &AppState) -> HomeSummary {
    let programs = crate::inventory::scan_inventory_inner(state, false).len();
    let history = store::load_history();
    let (ram_total, ram_available, _) = winapi::memory_info();
    let drives = drives_inner();
    let sys = system_drive();
    HomeSummary {
        drives,
        system_drive: sys,
        programs,
        space_freed: store::space_freed_total(),
        recent_uninstalls: history.len() as u64,
        ram_total,
        ram_available,
    }
}

fn cache_path() -> PathBuf {
    app_data_dir().join("dashboard-cache.json")
}

pub fn get_cached_storage_inner() -> Option<StorageScanResult> {
    read_json::<StorageScanResult>(&cache_path())
}

pub fn clear_dashboard_cache_inner() -> bool {
    let path = cache_path();
    if path.exists() {
        let _ = fs::remove_file(&path);
        true
    } else {
        false
    }
}

fn collect_dir_stats(
    dir: &Path,
    min_file_bytes: u64,
    cancel: &std::sync::atomic::AtomicBool,
    big_files: &mut Vec<(u64, PathBuf)>,
) -> (u64, u64, bool) {
    let mut bytes = 0u64;
    let mut files = 0u64;
    let mut processed = 0u32;
    let walker = walkdir::WalkDir::new(dir)
        .follow_links(false)
        .into_iter()
        .filter_entry(|e| !e.file_type().is_symlink());
    for entry in walker {
        processed += 1;
        if processed % 256 == 0 && cancel.load(Ordering::Relaxed) {
            return (bytes, files, true);
        }
        let Ok(entry) = entry else { continue };
        if entry.file_type().is_file() {
            let len = entry.metadata().map(|m| m.len()).unwrap_or(0);
            bytes = bytes.saturating_add(len);
            files += 1;
            if len >= min_file_bytes {
                big_files.push((len, entry.path().to_path_buf()));
            }
        }
    }
    (bytes, files, false)
}

pub fn scan_storage_inner(
    state: &AppState,
    root: &str,
    min_file_bytes: u64,
    limit: usize,
) -> Result<StorageScanResult, String> {
    let started = Instant::now();
    let normalized = normalize_path(root);
    let root_path = PathBuf::from(&normalized);
    if normalized.is_empty() || !root_path.is_dir() {
        return Err("Choose an existing folder or drive to scan.".into());
    }
    state.cancel_storage.store(false, Ordering::Relaxed);
    let mut folders: Vec<StorageItem> = Vec::new();
    let mut big_files: Vec<(u64, PathBuf)> = Vec::new();
    let mut scanned_files = 0u64;
    let mut scanned_dirs = 0u64;
    let mut total_bytes = 0u64;
    let mut cancelled = false;

    let rd = fs::read_dir(&root_path).map_err(|e| format!("The folder could not be read: {}", e))?;
    for entry in rd.flatten() {
        if state.cancel_storage.load(Ordering::Relaxed) {
            cancelled = true;
            break;
        }
        let path = entry.path();
        let name = entry.file_name().to_string_lossy().to_string();
        let Ok(meta) = fs::symlink_metadata(&path) else {
            continue;
        };
        let is_reparse = {
            use std::os::windows::fs::MetadataExt;
            meta.file_attributes() & 0x400 != 0
        };
        if is_reparse {
            continue;
        }
        if meta.is_dir() {
            scanned_dirs += 1;
            let (bytes, files, was_cancelled) = collect_dir_stats(&path, min_file_bytes, &state.cancel_storage, &mut big_files);
            total_bytes = total_bytes.saturating_add(bytes);
            scanned_files += files;
            let p_str = path.to_string_lossy().to_string();
            folders.push(StorageItem {
                is_protected: is_protected_or_ancestor(&p_str),
                path: p_str,
                name,
                bytes,
                files,
                is_dir: true,
                manual: false,
            });
            if was_cancelled {
                cancelled = true;
                break;
            }
        } else if meta.is_file() {
            let len = meta.len();
            scanned_files += 1;
            total_bytes = total_bytes.saturating_add(len);
            if len >= min_file_bytes {
                big_files.push((len, path));
            }
        }
    }
    folders.sort_by(|a, b| b.bytes.cmp(&a.bytes));
    let take = limit.clamp(10, 200);
    let folder_count = folders.len();
    if folders.len() > take {
        folders.truncate(take);
    }
    // Always keep the largest folders list meaningful.
    let _ = folder_count;
    big_files.sort_by(|a, b| b.0.cmp(&a.0));
    let files: Vec<StorageItem> = big_files
        .into_iter()
        .take(take)
        .map(|(len, path)| StorageItem {
            name: path.file_name().map(|n| n.to_string_lossy().to_string()).unwrap_or_default(),
            path: path.to_string_lossy().to_string(),
            bytes: len,
            files: 1,
            is_dir: false,
            is_protected: false,
            manual: false,
        })
        .collect();
    let result = StorageScanResult {
        root: normalized,
        folders,
        files,
        scanned_files,
        scanned_dirs,
        total_bytes,
        cancelled,
        duration_ms: started.elapsed().as_millis() as u64,
        min_file_bytes,
    };
    if !result.cancelled {
        let _ = write_json(&cache_path(), &result);
    }
    let _ = format_gb(result.total_bytes);
    Ok(result)
}

// ---------- manual dashboard items ----------

fn manual_path() -> PathBuf {
    app_data_dir().join("dashboard-items.json")
}

fn measure_manual(path: &Path) -> (u64, bool, bool) {
    if !path.exists() {
        return (0, false, true);
    }
    let meta = match fs::metadata(path) {
        Ok(m) => m,
        Err(_) => return (0, false, true),
    };
    if meta.is_dir() {
        (dir_size(path).0, true, false)
    } else {
        (meta.len(), false, false)
    }
}

fn refresh_manual_flags(items: &mut [ManualItem]) {
    for item in items.iter_mut() {
        let path = Path::new(&item.path);
        item.missing = !path.exists();
    }
}

pub fn get_manual_items_inner() -> Vec<ManualItem> {
    let mut items: Vec<ManualItem> = read_json(&manual_path()).unwrap_or_default();
    refresh_manual_flags(&mut items);
    items
}

fn save_manual(items: &[ManualItem]) {
    let _ = write_json(&manual_path(), &items.to_vec());
}

pub fn add_manual_items_inner(paths: Vec<String>) -> Vec<ManualItem> {
    let mut items = get_manual_items_inner();
    for raw in paths {
        let normalized = normalize_path(&raw);
        if normalized.is_empty() {
            continue;
        }
        let p = Path::new(&normalized);
        let (bytes, is_dir, missing) = measure_manual(p);
        if missing {
            continue;
        }
        let name = p
            .file_name()
            .map(|n| n.to_string_lossy().to_string())
            .unwrap_or_else(|| normalized.clone());
        let entry = ManualItem {
            path: normalized.clone(),
            name,
            bytes,
            is_dir,
            missing: false,
        };
        if let Some(existing) = items.iter_mut().find(|i| i.path.eq_ignore_ascii_case(&normalized)) {
            *existing = entry;
        } else {
            items.push(entry);
        }
    }
    save_manual(&items);
    items
}

pub fn refresh_manual_item_inner(path: &str) -> Vec<ManualItem> {
    let mut items = get_manual_items_inner();
    for item in items.iter_mut() {
        if item.path.eq_ignore_ascii_case(path) {
            let p = Path::new(&item.path);
            let (bytes, _, missing) = measure_manual(p);
            item.bytes = bytes;
            item.missing = missing;
        }
    }
    save_manual(&items);
    items
}

pub fn remove_manual_item_inner(path: &str) -> Vec<ManualItem> {
    let mut items = get_manual_items_inner();
    items.retain(|i| !i.path.eq_ignore_ascii_case(path));
    save_manual(&items);
    items
}
