use std::collections::HashMap;
use std::fs;
use std::io::Read;
use std::path::{Path, PathBuf};
use std::sync::atomic::Ordering;
use std::time::{Instant, UNIX_EPOCH};

use sha2::{Digest, Sha256};
use tauri::{AppHandle, Emitter};

use crate::models::{
    ActionResult, CleanupOutcome, DuplicateFile, DuplicateGroup, DuplicateScanResult,
};
use crate::state::AppState;
use crate::store::add_space_freed;
use crate::util::{fnv1a, force_remove_path, normalize_path};
use crate::winapi;

fn sha256_file(path: &Path, cancel: &std::sync::atomic::AtomicBool) -> Result<String, std::io::Error> {
    let mut file = fs::File::open(path)?;
    let mut hasher = Sha256::new();
    let mut buffer = vec![0u8; 1024 * 1024];
    loop {
        if cancel.load(Ordering::Relaxed) {
            return Ok(String::new());
        }
        let n = file.read(&mut buffer)?;
        if n == 0 {
            break;
        }
        hasher.update(&buffer[..n]);
    }
    let digest = hasher.finalize();
    let mut out = String::with_capacity(64);
    for byte in digest {
        out.push_str(&format!("{:02x}", byte));
    }
    Ok(out)
}

pub fn scan_duplicates_inner(
    app: &AppHandle,
    state: &AppState,
    root: &str,
    min_size: u64,
) -> Result<DuplicateScanResult, String> {
    let started = Instant::now();
    let normalized = normalize_path(root);
    let root_path = PathBuf::from(&normalized);
    if normalized.is_empty() || !root_path.is_dir() {
        return Err("Choose an existing folder to scan for duplicate files.".into());
    }
    state.cancel_duplicates.store(false, Ordering::Relaxed);
    let cancel = &state.cancel_duplicates;
    let mut by_size: HashMap<u64, Vec<PathBuf>> = HashMap::new();
    let mut scanned_files = 0u64;
    let mut errors = 0u64;
    let mut cancelled = false;

    let walker = walkdir::WalkDir::new(&root_path)
        .follow_links(false)
        .into_iter()
        .filter_entry(|e| !e.file_type().is_symlink());
    for entry in walker {
        if cancel.load(Ordering::Relaxed) {
            cancelled = true;
            break;
        }
        match entry {
            Ok(e) => {
                if !e.file_type().is_file() {
                    continue;
                }
                scanned_files += 1;
                let len = e.metadata().map(|m| m.len()).unwrap_or(0);
                if len == 0 || len < min_size {
                    continue;
                }
                by_size.entry(len).or_default().push(e.path().to_path_buf());
            }
            Err(_) => errors += 1,
        }
    }

    let mut groups: Vec<DuplicateGroup> = Vec::new();
    let mut hashed_files = 0u64;
    if !cancelled {
        let mut candidates: Vec<(u64, Vec<PathBuf>)> = by_size
            .into_iter()
            .filter(|(_, files)| files.len() >= 2)
            .collect();
        candidates.sort_by(|a, b| b.0.cmp(&a.0));
        let mut since_emit = 0u32;
        for (size, files) in candidates {
            if cancel.load(Ordering::Relaxed) {
                cancelled = true;
                break;
            }
            let mut by_hash: HashMap<String, Vec<PathBuf>> = HashMap::new();
            for path in files {
                if cancel.load(Ordering::Relaxed) {
                    cancelled = true;
                    break;
                }
                match sha256_file(&path, cancel) {
                    Ok(hash) if !hash.is_empty() => {
                        hashed_files += 1;
                        by_hash.entry(hash).or_default().push(path);
                    }
                    Ok(_) => {}
                    Err(_) => errors += 1,
                }
                since_emit += 1;
                if since_emit >= 8 {
                    since_emit = 0;
                    let _ = app.emit(
                        "dup-progress",
                        serde_json::json!({
                            "scanned": scanned_files,
                            "hashed": hashed_files,
                            "groups": groups.len(),
                            "current": size
                        }),
                    );
                }
            }
            for (hash, paths) in by_hash {
                if paths.len() < 2 {
                    continue;
                }
                let mut dup_files = Vec::new();
                for path in &paths {
                    let meta = fs::metadata(path).ok();
                    dup_files.push(DuplicateFile {
                        path: path.to_string_lossy().to_string(),
                        name: path.file_name().map(|n| n.to_string_lossy().to_string()).unwrap_or_default(),
                        dir: path.parent().map(|p| p.to_string_lossy().to_string()).unwrap_or_default(),
                        size,
                        modified: meta
                            .and_then(|m| m.modified().ok())
                            .and_then(|t| t.duration_since(UNIX_EPOCH).ok())
                            .map(|d| d.as_millis() as i64),
                    });
                }
                dup_files.sort_by(|a, b| a.path.to_lowercase().cmp(&b.path.to_lowercase()));
                let wasted_bytes = size.saturating_mul(paths.len() as u64 - 1);
                groups.push(DuplicateGroup {
                    id: format!("{:016x}", fnv1a(&format!("{}|{}|{}", normalized.to_lowercase(), hash, size))),
                    hash,
                    size,
                    wasted_bytes,
                    files: dup_files,
                });
            }
        }
    }

    groups.sort_by(|a, b| b.wasted_bytes.cmp(&a.wasted_bytes));
    let total_groups = groups.len() as u64;
    let wasted_bytes = groups.iter().map(|g| g.wasted_bytes).sum();
    {
        let mut allowed = state.dup_allowed.lock().unwrap();
        allowed.clear();
        for group in &groups {
            for file in &group.files {
                allowed.insert(file.path.to_ascii_lowercase());
            }
        }
        *state.dup_root.lock().unwrap() = Some(normalized.to_lowercase());
    }
    Ok(DuplicateScanResult {
        root: normalized,
        groups,
        scanned_files,
        hashed_files,
        total_groups,
        wasted_bytes,
        cancelled,
        duration_ms: started.elapsed().as_millis() as u64,
        errors,
    })
}

pub fn clean_duplicates_inner(
    state: &AppState,
    files: Vec<String>,
    permanent: bool,
) -> CleanupOutcome {
    let mut allowed = state.dup_allowed.lock().unwrap();
    let root = state.dup_root.lock().unwrap().clone().unwrap_or_default();
    let mut results: Vec<ActionResult> = Vec::new();
    let mut valid: Vec<(String, u64)> = Vec::new();
    for raw in &files {
        let lower = raw.to_ascii_lowercase();
        let in_root = root.is_empty() || lower.starts_with(&format!("{}\\", root.trim_end_matches('\\')));
        if !allowed.contains(&lower) || !in_root {
            results.push(ActionResult {
                path: raw.clone(),
                success: false,
                error: Some("Only files from the latest verified duplicate scan can be cleaned.".into()),
                freed_bytes: 0,
            });
            continue;
        }
        match fs::metadata(raw) {
            Ok(meta) if meta.is_file() => valid.push((raw.clone(), meta.len())),
            _ => {
                allowed.remove(&lower);
                results.push(ActionResult {
                    path: raw.clone(),
                    success: false,
                    error: Some("The file no longer exists.".into()),
                    freed_bytes: 0,
                });
            }
        }
    }
    let mut removed_bytes = 0u64;
    if permanent {
        for (raw, size) in valid {
            match force_remove_path(Path::new(&raw)) {
                Ok(()) => {
                    allowed.remove(&raw.to_ascii_lowercase());
                    removed_bytes += size;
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
    } else if !valid.is_empty() {
        let paths: Vec<String> = valid.iter().map(|(p, _)| p.clone()).collect();
        match winapi::recycle_paths(&paths) {
            Ok(()) => {
                for (raw, size) in valid {
                    if Path::new(&raw).exists() {
                        results.push(ActionResult {
                            path: raw,
                            success: false,
                            error: Some("Windows did not move this file to the Recycle Bin.".into()),
                            freed_bytes: 0,
                        });
                    } else {
                        allowed.remove(&raw.to_ascii_lowercase());
                        removed_bytes += size;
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
                for (raw, _) in valid {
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
    if permanent && removed_bytes > 0 {
        add_space_freed(
            &format!(
                "duplicates:{}:{:x}",
                chrono::Local::now().timestamp_nanos_opt().unwrap_or(0),
                fnv1a(&files.join("|"))
            ),
            removed_bytes,
        );
    }
    CleanupOutcome {
        items: results,
        freed_bytes: removed_bytes,
        quarantined: 0,
    }
}
