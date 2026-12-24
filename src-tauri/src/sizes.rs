//! Lazy program-size measurement, equivalent to WPF `ApplicationSizeService`.
//! Registry entries without an `EstimatedSize` and Store packages are measured
//! by summing the files under their install folder (skipping reparse points).

use std::collections::{HashMap, VecDeque};
use std::path::Path;
use std::sync::{Mutex, OnceLock};

use serde::{Deserialize, Serialize};

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SizeRequest {
    pub id: String,
    pub location: String,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SizeResult {
    pub id: String,
    pub bytes: Option<u64>,
}

fn cache() -> &'static Mutex<HashMap<String, Option<u64>>> {
    static CACHE: OnceLock<Mutex<HashMap<String, Option<u64>>>> = OnceLock::new();
    CACHE.get_or_init(|| Mutex::new(HashMap::new()))
}

fn normalize_key(location: &str) -> String {
    let mut path = location.trim().trim_matches('"').replace('/', "\\");
    while path.len() > 3 && path.ends_with('\\') {
        path.pop();
    }
    path.to_lowercase()
}

fn is_shared_root(location: &str) -> bool {
    let lower = location.trim_end_matches(['\\', '/']).to_lowercase();
    if lower.len() <= 3 {
        return true;
    }
    let shared = ["ProgramFiles", "ProgramFiles(x86)", "SystemRoot", "ProgramData", "APPDATA", "LOCALAPPDATA"];
    shared.iter().any(|name| {
        std::env::var(name)
            .map(|v| v.trim_end_matches(['\\', '/']).to_lowercase() == lower)
            .unwrap_or(false)
    })
}

fn measure(location: &str) -> Option<u64> {
    let trimmed = location.trim().trim_matches('"');
    if trimmed.is_empty() || !Path::new(trimmed).is_dir() || is_shared_root(trimmed) {
        return None;
    }
    let mut total: u64 = 0;
    let mut any_file = false;
    let mut incomplete = false;
    for entry in walkdir::WalkDir::new(trimmed)
        .follow_links(false)
        .into_iter()
    {
        match entry {
            Ok(item) => {
                let file_type = item.file_type();
                if file_type.is_symlink() {
                    continue;
                }
                if file_type.is_file() {
                    match item.metadata() {
                        Ok(meta) => {
                            total = total.saturating_add(meta.len());
                            any_file = true;
                        }
                        Err(_) => incomplete = true,
                    }
                }
            }
            Err(_) => incomplete = true,
        }
    }
    if incomplete || !any_file {
        None
    } else {
        Some(total)
    }
}

pub fn measure_program_sizes(requests: Vec<SizeRequest>) -> Vec<SizeResult> {
    // Resolve cached values and collect the unique locations that still need work.
    let mut pending: Vec<String> = Vec::new();
    let mut results: HashMap<String, Option<u64>> = HashMap::new();
    for request in &requests {
        let key = normalize_key(&request.location);
        if key.is_empty() {
            results.insert(request.id.clone(), None);
            continue;
        }
        if let Ok(map) = cache().lock() {
            if let Some(found) = map.get(&key) {
                results.insert(request.id.clone(), *found);
                continue;
            }
        }
        if let Some(value) = results.get(&key) {
            let _ = value;
            continue;
        }
        if !pending.iter().any(|p| p == &key) && !results.contains_key(&key) {
            pending.push(key);
        }
    }

    let work: VecDeque<String> = pending.into_iter().collect();
    let work = Mutex::new(work);
    let measured: Mutex<HashMap<String, Option<u64>>> = Mutex::new(HashMap::new());
    let workers = 4usize.min(std::thread::available_parallelism().map(|n| n.get()).unwrap_or(4));
    std::thread::scope(|scope| {
        for _ in 0..workers.max(1) {
            scope.spawn(|| loop {
                let key = match work.lock() {
                    Ok(mut guard) => guard.pop_front(),
                    Err(_) => None,
                };
                let Some(key) = key else { break };
                let value = measure(&key);
                if let Ok(mut guard) = measured.lock() {
                    guard.insert(key, value);
                }
            });
        }
    });

    let mut cache_guard = cache().lock().ok();
    if let Ok(map) = measured.into_inner() {
        for (key, value) in map {
            if value.is_some() {
                if let Some(cache) = cache_guard.as_mut() {
                    cache.insert(key.clone(), value);
                }
            }
            results.insert(key, value);
        }
    }
    requests
        .into_iter()
        .map(|request| {
            let key = normalize_key(&request.location);
            let bytes = results.get(&request.id).copied().flatten().or_else(|| {
                if key.is_empty() {
                    None
                } else {
                    results.get(&key).copied().flatten()
                }
            });
            SizeResult {
                id: request.id,
                bytes,
            }
        })
        .collect()
}
