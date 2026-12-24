use std::collections::HashSet;
use std::sync::atomic::AtomicBool;
use std::sync::Mutex;
use std::time::Instant;

use crate::models::{AppSettings, Program};

pub struct CachedInventory {
    pub at: Instant,
    pub programs: Vec<Program>,
}

pub struct AppState {
    pub settings: Mutex<AppSettings>,
    pub inventory: Mutex<Option<CachedInventory>>,
    pub cancel_storage: AtomicBool,
    pub cancel_duplicates: AtomicBool,
    pub cancel_cleaner: AtomicBool,
    pub dup_allowed: Mutex<HashSet<String>>,
    pub dup_root: Mutex<Option<String>>,
    pub operation_counter: Mutex<u64>,
}

impl Default for AppState {
    fn default() -> Self {
        Self {
            settings: Mutex::new(AppSettings::default()),
            inventory: Mutex::new(None),
            cancel_storage: AtomicBool::new(false),
            cancel_duplicates: AtomicBool::new(false),
            cancel_cleaner: AtomicBool::new(false),
            dup_allowed: Mutex::new(HashSet::new()),
            dup_root: Mutex::new(None),
            operation_counter: Mutex::new(0),
        }
    }
}

impl AppState {
    pub fn next_operation_id(&self) -> String {
        let mut counter = self.operation_counter.lock().unwrap();
        *counter += 1;
        format!(
            "{}-{:x}",
            chrono::Local::now().format("%Y%m%d%H%M%S"),
            crate::util::fnv1a(&format!("{}-{}", std::process::id(), *counter))
        )
    }
}
