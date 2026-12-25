use std::fs;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::Instant;

use serde_json::Value;

use crate::models::{
    CleanerCategoryResult, CleanerCleanResult, CleanerScanResult, ShortcutCandidate,
};
use crate::state::AppState;
use crate::store::add_space_freed;
use crate::util::{app_data_dir, force_remove_path, now_iso, run_powershell};
use crate::winapi;

pub const CATEGORY_KEYS: [&str; 6] = [
    "UserTemp",
    "SystemTemp",
    "Prefetch",
    "RecycleBin",
    "BrokenShortcuts",
    "RamCache",
];

fn empty_result(key: &str) -> CleanerCategoryResult {
    CleanerCategoryResult {
        key: key.to_string(),
        files: 0,
        directories: 0,
        bytes: 0,
        skipped: 0,
        detail: String::new(),
        error: None,
        candidates: Vec::new(),
    }
}

fn category_root(key: &str) -> Option<PathBuf> {
    match key {
        "UserTemp" => Some(std::env::temp_dir()),
        "SystemTemp" => std::env::var_os("SystemRoot").map(|r| PathBuf::from(r).join("Temp")),
        "Prefetch" => std::env::var_os("SystemRoot").map(|r| PathBuf::from(r).join("Prefetch")),
        _ => None,
    }
}

fn ensure_inaccessible_root(root: &Path) -> Result<(), String> {
    match fs::read_dir(root) {
        Ok(_) => Ok(()),
        Err(e) => Err(format!("Unavailable or access denied: {}", e)),
    }
}

fn traverse_files(root: &Path, delete: bool, cancel: &AtomicBool) -> Result<CleanerCategoryResult, String> {
    ensure_inaccessible_root(root)?;
    let mut files = 0u64;
    let mut directories = 0u64;
    let mut bytes = 0u64;
    let mut skipped = 0u64;
    let mut processed = 0u64;

    if delete {
        let walker = walkdir::WalkDir::new(root)
            .follow_links(false)
            .contents_first(true)
            .min_depth(1)
            .into_iter()
            .filter_entry(|e| !e.file_type().is_symlink());
        for entry in walker {
            if cancel.load(Ordering::Relaxed) {
                break;
            }
            processed += 1;
            if processed % 256 == 0 {
                std::thread::yield_now();
            }
            let entry = match entry {
                Ok(e) => e,
                Err(_) => {
                    skipped += 1;
                    continue;
                }
            };
            let ft = entry.file_type();
            if ft.is_dir() {
                if fs::remove_dir(entry.path()).is_ok() {
                    directories += 1;
                }
            } else if ft.is_file() {
                let len = entry.metadata().map(|m| m.len()).unwrap_or(0);
                if force_remove_path(entry.path()).is_ok() {
                    files += 1;
                    bytes += len;
                } else {
                    skipped += 1;
                }
            }
        }
    } else {
        let walker = walkdir::WalkDir::new(root)
            .follow_links(false)
            .min_depth(1)
            .into_iter()
            .filter_entry(|e| !e.file_type().is_symlink());
        for entry in walker {
            if cancel.load(Ordering::Relaxed) {
                break;
            }
            processed += 1;
            match entry {
                Ok(e) => {
                    let ft = e.file_type();
                    if ft.is_dir() {
                        directories += 1;
                    } else if ft.is_file() {
                        files += 1;
                        bytes += e.metadata().map(|m| m.len()).unwrap_or(0);
                    }
                }
                Err(_) => skipped += 1,
            }
        }
    }
    Ok(CleanerCategoryResult {
        key: String::new(),
        files,
        directories,
        bytes,
        skipped,
        detail: String::new(),
        error: None,
        candidates: Vec::new(),
    })
}

fn shortcut_roots() -> Vec<PathBuf> {
    let mut roots = Vec::new();
    if let Some(v) = std::env::var_os("APPDATA") {
        roots.push(PathBuf::from(&v).join(r"Microsoft\Windows\Start Menu\Programs"));
    }
    if let Some(v) = std::env::var_os("PROGRAMDATA") {
        roots.push(PathBuf::from(&v).join(r"Microsoft\Windows\Start Menu\Programs"));
        roots.push(PathBuf::from(&v).join("Desktop"));
    }
    if let Some(v) = std::env::var_os("USERPROFILE") {
        roots.push(PathBuf::from(&v).join("Desktop"));
    }
    roots
}

fn scan_broken_shortcuts() -> Result<CleanerCategoryResult, String> {
    let script = r#"
$ErrorActionPreference='SilentlyContinue'
$sh = New-Object -ComObject WScript.Shell
$roots = @(
  (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'),
  (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs'),
  [Environment]::GetFolderPath('Desktop'),
  (Join-Path $env:PUBLIC 'Desktop')
)
$out = @()
foreach($r in $roots){
  if($r -and (Test-Path -LiteralPath $r)){
    Get-ChildItem -LiteralPath $r -Recurse -Filter *.lnk -ErrorAction SilentlyContinue | ForEach-Object {
      try {
        $s = $sh.CreateShortcut($_.FullName)
        $t = $s.TargetPath
        if($t -and ($t -match '^[A-Za-z]:\\') -and -not (Test-Path -LiteralPath $t)){
          $out += [pscustomobject]@{ path=$_.FullName; target=$t; name=$_.BaseName; bytes=[int64]$_.Length }
        }
      } catch {}
    }
  }
}
if($out.Count -eq 0){ '' } else { $out | ConvertTo-Json -Compress -Depth 3 }
"#;
    let (code, stdout, _stderr) = run_powershell(script, 45000)?;
    if code != 0 {
        return Err("Shortcut inspection failed.".into());
    }
    let trimmed = stdout.trim();
    let mut result = empty_result("BrokenShortcuts");
    if trimmed.is_empty() {
        return Ok(result);
    }
    let value: Value = serde_json::from_str(trimmed).map_err(|e| format!("Shortcut results could not be read: {}", e))?;
    let items: Vec<Value> = match value {
        Value::Array(a) => a,
        Value::Object(_) => vec![value],
        _ => Vec::new(),
    };
    for item in items {
        let path = item.get("path").and_then(|v| v.as_str()).unwrap_or("").to_string();
        if path.is_empty() {
            continue;
        }
        let target = item.get("target").and_then(|v| v.as_str()).unwrap_or("").to_string();
        let name = item.get("name").and_then(|v| v.as_str()).unwrap_or("").to_string();
        let bytes = item.get("bytes").and_then(|v| v.as_u64()).unwrap_or(0);
        result.candidates.push(ShortcutCandidate {
            path,
            target,
            name,
            bytes,
        });
    }
    result.files = result.candidates.len() as u64;
    result.bytes = result.candidates.iter().map(|c| c.bytes).sum();
    result.detail = format!("{} broken shortcuts", result.files);
    Ok(result)
}

fn scan_ram_cache() -> CleanerCategoryResult {
    let (total, available, cache) = winapi::memory_info();
    let mut result = empty_result("RamCache");
    let estimate = winapi::standby_bytes().unwrap_or_else(|| {
        let physical_limit = total.saturating_sub(available);
        cache.min(physical_limit.max(cache))
    });
    result.bytes = estimate;
    result.detail = format!(
        "Cached/standby memory estimate: {} · Available RAM: {}",
        estimate, available
    );
    result
}

/// Empties the Recycle Bin without reporting a false error when it is already
/// empty or when Windows reports a failure after the bin has been emptied.
/// The query and empty operations are parameters so this logic can be tested
/// without touching the user's real Recycle Bin.
fn clean_recycle_bin_with<Q, E>(mut query: Q, mut empty: E) -> CleanerCategoryResult
where
    Q: FnMut() -> (u64, u64),
    E: FnMut() -> Result<(), String>,
{
    let mut result = empty_result("RecycleBin");
    let (bytes_before, items_before) = query();
    if items_before == 0 {
        result.detail = "Recycle Bin is already empty".into();
        return result;
    }
    let outcome = empty();
    let (bytes_after, items_after) = query();
    let freed = bytes_before.saturating_sub(bytes_after);
    let removed = items_before.saturating_sub(items_after);
    if let Err(error) = outcome {
        // SHEmptyRecycleBinW can return E_UNEXPECTED (0x8000FFFF) even though
        // the bin is (or ended up) empty; only report a failure when the bin
        // verifiably still holds every item.
        if removed == 0 && freed == 0 {
            result.error = Some(error);
            return result;
        }
    }
    result.bytes = freed;
    result.files = removed;
    result.detail = format!(
        "Emptied the Recycle Bin ({} items removed, {} remaining)",
        removed, items_after
    );
    result
}

fn clean_recycle_bin() -> CleanerCategoryResult {
    clean_recycle_bin_with(winapi::query_recycle_bin, winapi::empty_recycle_bin)
}

fn scan_one(key: &str, cancel: &AtomicBool) -> CleanerCategoryResult {
    let mut result = match key {
        "RecycleBin" => {
            let (bytes, items) = winapi::query_recycle_bin();
            let mut r = empty_result(key);
            r.bytes = bytes;
            r.files = items;
            r.detail = format!("{} items in the Recycle Bin", items);
            r
        }
        "BrokenShortcuts" => match scan_broken_shortcuts() {
            Ok(r) => r,
            Err(e) => {
                let mut r = empty_result(key);
                r.error = Some(e);
                r
            }
        },
        "RamCache" => scan_ram_cache(),
        _ => match category_root(key) {
            Some(root) => match traverse_files(&root, false, cancel) {
                Ok(mut r) => {
                    r.key = key.to_string();
                    r
                }
                Err(e) => {
                    let mut r = empty_result(key);
                    r.error = Some(e);
                    r
                }
            },
            None => {
                let mut r = empty_result(key);
                r.error = Some("Unknown category.".into());
                r
            }
        },
    };
    result.key = key.to_string();
    result
}

pub fn scan_cleaner_inner(state: &AppState, categories: Option<Vec<String>>) -> CleanerScanResult {
    state.cancel_cleaner.store(false, Ordering::Relaxed);
    let keys: Vec<String> = match categories {
        Some(list) if !list.is_empty() => list,
        _ => CATEGORY_KEYS.iter().map(|k| k.to_string()).collect(),
    };
    let mut results = Vec::new();
    for key in keys {
        let result = scan_one(&key, &state.cancel_cleaner);
        results.push(result);
    }
    CleanerScanResult {
        categories: results,
        scanned_at: now_iso(),
    }
}

fn is_allowed_shortcut(path: &str) -> bool {
    let lower = path.to_ascii_lowercase();
    if !lower.ends_with(".lnk") || lower.contains("..") {
        return false;
    }
    let roots = shortcut_roots();
    let target = Path::new(path);
    for root in roots {
        let root_lower = root.to_string_lossy().to_ascii_lowercase();
        if lower.starts_with(&format!("{}\\", root_lower.trim_end_matches('\\'))) {
            if let (Ok(canon_target), Ok(canon_root)) = (fs::canonicalize(target), fs::canonicalize(&root)) {
                let t = canon_target.to_string_lossy().to_ascii_lowercase();
                let r = canon_root.to_string_lossy().to_ascii_lowercase();
                return t.starts_with(&format!("{}\\", r.trim_end_matches('\\')));
            }
        }
    }
    false
}

pub fn clean_cleaner_inner(
    state: &AppState,
    categories: Vec<String>,
    shortcut_paths: Vec<String>,
) -> CleanerCleanResult {
    state.cancel_cleaner.store(false, Ordering::Relaxed);
    let start = Instant::now();
    let mut results: Vec<CleanerCategoryResult> = Vec::new();
    let mut freed_bytes = 0u64;
    let mut total_files = 0u64;
    let mut total_dirs = 0u64;
    let mut total_skipped = 0u64;
    let mut failed = 0u32;
    let mut cancelled = false;
    let mut messages: Vec<String> = Vec::new();

    for key in categories {
        if state.cancel_cleaner.load(Ordering::Relaxed) {
            cancelled = true;
            break;
        }
        let mut result = empty_result(&key);
        match key.as_str() {
            "RecycleBin" => {
                let cleaned = clean_recycle_bin();
                if cleaned.error.is_none() && cleaned.files > 0 {
                    messages.push(format!("Recycle Bin emptied: {} bytes", cleaned.bytes));
                }
                result = cleaned;
            }
            "RamCache" => match winapi::purge_standby() {
                Ok(released) => {
                    result.bytes = released;
                    result.detail = format!("Standby memory released: {} bytes", released);
                    if released > 0 {
                        messages.push(format!("Standby memory released: {} bytes", released));
                    }
                }
                Err(e) => {
                    result.error = Some(e);
                }
            },
            "BrokenShortcuts" => {
                let mut removed = 0u64;
                let mut bytes = 0u64;
                let mut skipped = 0u64;
                for path in &shortcut_paths {
                    if !is_allowed_shortcut(path) {
                        skipped += 1;
                        continue;
                    }
                    let p = Path::new(path);
                    let len = fs::metadata(p).map(|m| m.len()).unwrap_or(0);
                    if force_remove_path(p).is_ok() {
                        removed += 1;
                        bytes += len;
                    } else {
                        skipped += 1;
                    }
                }
                result.files = removed;
                result.bytes = bytes;
                result.skipped = skipped;
                result.detail = format!("Removed {} broken shortcuts", removed);
                messages.push(format!("Broken shortcuts removed: {}", removed));
            }
            _ => match category_root(&key) {
                Some(root) => match traverse_files(&root, true, &state.cancel_cleaner) {
                    Ok(mut r) => {
                        r.key = key.clone();
                        result = r;
                        if result.files > 0 || result.bytes > 0 {
                            messages.push(format!("{}: {} files, {} bytes", key, result.files, result.bytes));
                        }
                    }
                    Err(e) => {
                        result.error = Some(e);
                    }
                },
                None => result.error = Some("Unknown category.".into()),
            },
        }
        if result.error.is_some() {
            failed += 1;
        }
        freed_bytes += result.bytes;
        total_files += result.files;
        total_dirs += result.directories;
        total_skipped += result.skipped;
        results.push(result);
    }
    if state.cancel_cleaner.load(Ordering::Relaxed) {
        cancelled = true;
    }
    if freed_bytes > 0 {
        add_space_freed(
            &format!(
                "clean:{}:{:x}",
                chrono::Local::now().timestamp_nanos_opt().unwrap_or(0),
                start.elapsed().as_millis()
            ),
            freed_bytes,
        );
    }
    CleanerCleanResult {
        categories: results,
        freed_bytes,
        files: total_files,
        directories: total_dirs,
        skipped: total_skipped,
        failed_categories: failed,
        cancelled,
        messages,
    }
}

/// Removes Polar's own temporary working files safely on start (not used for user data).
pub fn ensure_app_dirs() {
    let _ = fs::create_dir_all(app_data_dir());
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn already_empty_recycle_bin_is_not_an_error_and_does_not_call_empty() {
        let mut called = false;
        let result = clean_recycle_bin_with(
            || (0, 0),
            || {
                called = true;
                Err("Windows could not empty the Recycle Bin (0x8000FFFF).".into())
            },
        );
        assert!(!called);
        assert!(result.error.is_none());
        assert_eq!(result.files, 0);
        assert_eq!(result.bytes, 0);
    }

    #[test]
    fn unexpected_empty_result_after_bin_was_emptied_is_success() {
        let queries = [(1000u64, 3u64), (0, 0)];
        let mut index = 0;
        let result = clean_recycle_bin_with(
            || {
                let value = queries[index.min(queries.len() - 1)];
                index += 1;
                value
            },
            || Err("Windows could not empty the Recycle Bin (0x8000FFFF).".into()),
        );
        assert!(result.error.is_none());
        assert_eq!(result.files, 3);
        assert_eq!(result.bytes, 1000);
        assert!(result.detail.contains("3 items removed"));
    }

    #[test]
    fn recycle_bin_failure_with_items_still_present_is_reported() {
        let result = clean_recycle_bin_with(
            || (1000, 3),
            || Err("Windows could not empty the Recycle Bin (0x8000FFFF).".into()),
        );
        assert_eq!(
            result.error.as_deref(),
            Some("Windows could not empty the Recycle Bin (0x8000FFFF).")
        );
        assert_eq!(result.files, 0);
        assert_eq!(result.bytes, 0);
    }

    #[test]
    fn partial_recycle_bin_removal_counts_freed_bytes_without_error() {
        let queries = [(1000u64, 3u64), (400, 1)];
        let mut index = 0;
        let result = clean_recycle_bin_with(
            || {
                let value = queries[index.min(queries.len() - 1)];
                index += 1;
                value
            },
            || Err("partial failure".into()),
        );
        assert!(result.error.is_none());
        assert_eq!(result.files, 2);
        assert_eq!(result.bytes, 600);
        assert!(result.detail.contains("1 remaining"));
    }
}
