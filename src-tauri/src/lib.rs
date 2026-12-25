mod cleaner;
mod dashboard;
mod duplicates;
mod files;
mod icons;
mod inventory;
mod launchers;
mod legacy_migration;
mod misc;
mod models;
mod quarantine;
mod security;
mod sizes;
mod state;
mod store;
mod uninstall;
mod update_helper;
mod util;
mod winapi;

use std::sync::atomic::Ordering;

use serde_json::Value;
use tauri::{AppHandle, Emitter, Manager, State};

use models::*;
use state::AppState;
use uninstall::ProcessInfo;

async fn blocking<T, F>(app: AppHandle, f: F) -> Result<T, String>
where
    T: Send + 'static,
    F: FnOnce(&AppState, &AppHandle) -> Result<T, String> + Send + 'static,
{
    tauri::async_runtime::spawn_blocking(move || {
        let state = app.state::<AppState>();
        f(&state, &app)
    })
    .await
    .map_err(|e| e.to_string())?
}

// ---------- inventory ----------

#[tauri::command]
async fn scan_inventory(app: AppHandle, force: Option<bool>) -> Result<Vec<Program>, String> {
    blocking(app, move |state, _| {
        Ok(inventory::scan_inventory_inner(state, force.unwrap_or(false)))
    })
    .await
}

#[tauri::command]
async fn home_summary(app: AppHandle) -> Result<HomeSummary, String> {
    blocking(app, move |state, _| Ok(dashboard::home_summary_inner(state))).await
}

#[tauri::command]
async fn get_program_icon(
    app: AppHandle,
    request: icons::IconRequest,
) -> Result<icons::ProgramIcon, String> {
    blocking(app, move |_, _| Ok(icons::program_icon(&request))).await
}

#[tauri::command]
async fn get_shell_icon(app: AppHandle, path: String) -> Result<icons::ProgramIcon, String> {
    blocking(app, move |_, _| Ok(icons::shell_icon(&path))).await
}

#[tauri::command]
async fn history_icon(app: AppHandle, operation_id: String) -> Result<icons::ProgramIcon, String> {
    blocking(app, move |_, _| Ok(icons::history_icon(&operation_id))).await
}

#[tauri::command]
async fn measure_program_sizes(
    app: AppHandle,
    items: Vec<sizes::SizeRequest>,
) -> Result<Vec<sizes::SizeResult>, String> {
    blocking(app, move |_, _| Ok(sizes::measure_program_sizes(items))).await
}

// ---------- settings & activity ----------

#[tauri::command]
async fn load_settings(app: AppHandle) -> Result<SettingsEnvelope, String> {
    blocking(app, move |state, _| Ok(store::load_settings_inner(state))).await
}

#[tauri::command]
async fn save_settings(app: AppHandle, settings: AppSettings) -> Result<AppSettings, String> {
    blocking(app, move |state, _| store::save_settings_inner(state, settings)).await
}

#[tauri::command]
async fn record_activity(app: AppHandle, open: bool) -> Result<ActivityMetrics, String> {
    blocking(app, move |_, _| Ok(store::record_activity(open))).await
}

#[tauri::command]
async fn is_upgrade_user(app: AppHandle) -> Result<bool, String> {
    blocking(app, move |_, _| Ok(store::legacy_wpf_settings_exist())).await
}

// ---------- dashboard ----------

#[tauri::command]
async fn get_drives(app: AppHandle) -> Result<Vec<DriveInfo>, String> {
    blocking(app, move |_, _| Ok(dashboard::drives_inner())).await
}

#[tauri::command]
async fn get_dashboard_stats(app: AppHandle) -> Result<DashboardStats, String> {
    blocking(app, move |state, _| Ok(dashboard::dashboard_stats_inner(state))).await
}

#[tauri::command]
async fn scan_storage(
    app: AppHandle,
    root: String,
    min_file_bytes: u64,
    limit: usize,
) -> Result<StorageScanResult, String> {
    blocking(app, move |state, _| {
        dashboard::scan_storage_inner(state, &root, min_file_bytes, limit)
    })
    .await
}

#[tauri::command]
fn cancel_storage_scan(state: State<'_, AppState>) {
    state.cancel_storage.store(true, Ordering::Relaxed);
}

#[tauri::command]
async fn get_cached_storage(app: AppHandle) -> Result<Option<StorageScanResult>, String> {
    blocking(app, move |_, _| Ok(dashboard::get_cached_storage_inner())).await
}

#[tauri::command]
async fn clear_dashboard_cache(app: AppHandle) -> Result<bool, String> {
    blocking(app, move |_, _| Ok(dashboard::clear_dashboard_cache_inner())).await
}

#[tauri::command]
async fn get_manual_items(app: AppHandle) -> Result<Vec<ManualItem>, String> {
    blocking(app, move |_, _| Ok(dashboard::get_manual_items_inner())).await
}

#[tauri::command]
async fn add_manual_items(app: AppHandle, paths: Vec<String>) -> Result<Vec<ManualItem>, String> {
    blocking(app, move |_, _| Ok(dashboard::add_manual_items_inner(paths))).await
}

#[tauri::command]
async fn refresh_manual_item(app: AppHandle, path: String) -> Result<Vec<ManualItem>, String> {
    blocking(app, move |_, _| Ok(dashboard::refresh_manual_item_inner(&path))).await
}

#[tauri::command]
async fn remove_manual_item(app: AppHandle, path: String) -> Result<Vec<ManualItem>, String> {
    blocking(app, move |_, _| Ok(dashboard::remove_manual_item_inner(&path))).await
}

#[tauri::command]
async fn remove_history_entry(app: AppHandle, operation_id: String) -> Result<Vec<HistoryEntry>, String> {
    blocking(app, move |_, _| Ok(store::remove_history_entry(&operation_id))).await
}

#[tauri::command]
async fn refresh_history_sizes(app: AppHandle) -> Result<Vec<HistoryEntry>, String> {
    blocking(app, move |_, _| Ok(store::refresh_history_sizes())).await
}

// ---------- quick cleaner ----------

#[tauri::command]
async fn scan_cleaner(app: AppHandle, categories: Option<Vec<String>>) -> Result<CleanerScanResult, String> {
    blocking(app, move |state, _| Ok(cleaner::scan_cleaner_inner(state, categories))).await
}

#[tauri::command]
async fn clean_cleaner(
    app: AppHandle,
    categories: Vec<String>,
    shortcut_paths: Vec<String>,
) -> Result<CleanerCleanResult, String> {
    blocking(app, move |state, _| {
        Ok(cleaner::clean_cleaner_inner(state, categories, shortcut_paths))
    })
    .await
}

#[tauri::command]
fn cancel_cleaner(state: State<'_, AppState>) {
    state.cancel_cleaner.store(true, Ordering::Relaxed);
}

// ---------- deep uninstaller ----------

#[tauri::command]
async fn run_uninstall(
    app: AppHandle,
    program: Program,
    options: Option<UninstallOptions>,
) -> Result<UninstallOutcome, String> {
    let options = options.unwrap_or_default();
    let program_id = program.id.clone();
    let emitter = app.clone();
    blocking(app, move |state, _| {
        let mut progress = |stage: &str, detail: &str| {
            let _ = emitter.emit(
                "uninstall-progress",
                serde_json::json!({
                    "programId": program_id,
                    "stage": stage,
                    "detail": detail,
                }),
            );
        };
        Ok(uninstall::run_uninstall_with_progress(
            state,
            &program,
            &options,
            &mut progress,
        ))
    })
    .await
}

#[tauri::command]
async fn recheck_removal(
    app: AppHandle,
    program: Program,
    operation_id: Option<String>,
) -> Result<UninstallOutcome, String> {
    blocking(app, move |state, _| {
        Ok(uninstall::recheck_removal_inner(state, &program, operation_id))
    })
    .await
}

#[tauri::command]
async fn scan_leftovers(app: AppHandle, program: Program) -> Result<LeftoverScan, String> {
    blocking(app, move |_, _| Ok(uninstall::scan_leftovers_inner(&program))).await
}

#[tauri::command]
async fn remove_leftovers(
    app: AppHandle,
    items: Vec<LeftoverItem>,
    owner: String,
    quarantine: bool,
    operation_id: String,
) -> Result<CleanupOutcome, String> {
    blocking(app, move |_, _| {
        Ok(uninstall::remove_leftovers_inner(&items, &owner, quarantine, &operation_id))
    })
    .await
}

#[tauri::command]
async fn blocking_processes(app: AppHandle, program: Program) -> Result<Vec<ProcessInfo>, String> {
    blocking(app, move |_, _| Ok(uninstall::blocking_processes_inner(&program))).await
}

#[tauri::command]
async fn close_blocking_processes(app: AppHandle, program: Program) -> Result<Vec<ActionResult>, String> {
    blocking(app, move |_, _| Ok(uninstall::close_blocking_processes_inner(&program))).await
}

// ---------- quarantine ----------

#[tauri::command]
async fn quarantine_paths(
    app: AppHandle,
    paths: Vec<String>,
    owner: String,
    label: String,
) -> Result<Vec<ActionResult>, String> {
    blocking(app, move |_, _| Ok(quarantine::quarantine_paths(&paths, &owner, &label))).await
}

#[tauri::command]
async fn list_quarantine(app: AppHandle) -> Result<Vec<QuarantineEntry>, String> {
    blocking(app, move |_, _| Ok(quarantine::load_entries())).await
}

#[tauri::command]
async fn restore_quarantine(app: AppHandle, ids: Vec<String>) -> Result<Vec<ActionResult>, String> {
    blocking(app, move |_, _| Ok(quarantine::restore_entries(&ids))).await
}

#[tauri::command]
async fn delete_quarantine(app: AppHandle, ids: Vec<String>) -> Result<Vec<ActionResult>, String> {
    blocking(app, move |_, _| Ok(quarantine::delete_entries(&ids))).await
}

#[tauri::command]
async fn open_quarantine_folder(app: AppHandle) -> Result<(), String> {
    blocking(app, move |_, _| {
        let root = quarantine::quarantine_root();
        std::fs::create_dir_all(&root).map_err(|e| e.to_string())?;
        winapi::shell_open(&root.to_string_lossy(), None)
    })
    .await
}

// ---------- file browser ----------

#[tauri::command]
async fn list_directory(
    app: AppHandle,
    path: String,
    show_hidden: bool,
) -> Result<Vec<BrowserEntry>, String> {
    blocking(app, move |_, _| files::list_directory_inner(&path, show_hidden)).await
}

#[tauri::command]
async fn folder_size(app: AppHandle, path: String) -> Result<FolderSizeResult, String> {
    blocking(app, move |_, _| Ok(files::folder_size_inner(&path))).await
}

#[tauri::command]
async fn delete_paths(
    app: AppHandle,
    paths: Vec<String>,
    permanent: bool,
) -> Result<Vec<ActionResult>, String> {
    blocking(app, move |_, _| Ok(files::delete_paths_inner(paths, permanent))).await
}

#[tauri::command]
async fn open_path(app: AppHandle, path: String) -> Result<(), String> {
    blocking(app, move |_, _| files::open_path_inner(&path)).await
}

#[tauri::command]
async fn reveal_path(app: AppHandle, path: String) -> Result<(), String> {
    blocking(app, move |_, _| files::reveal_path_inner(&path)).await
}

#[tauri::command]
async fn get_special_folders(app: AppHandle) -> Result<files::SpecialFolders, String> {
    blocking(app, move |_, _| Ok(files::special_folders_inner())).await
}

// ---------- duplicate files ----------

#[tauri::command]
async fn scan_duplicates(
    app: AppHandle,
    root: String,
    min_size: u64,
) -> Result<DuplicateScanResult, String> {
    let handle = app.clone();
    blocking(app, move |state, app| {
        duplicates::scan_duplicates_inner(app, state, &root, min_size)
    })
    .await
    .map_err(|e| {
        let _ = handle.emit("dup-progress", serde_json::json!({ "error": e }));
        e
    })
}

#[tauri::command]
fn cancel_duplicate_scan(state: State<'_, AppState>) {
    state.cancel_duplicates.store(true, Ordering::Relaxed);
}

#[tauri::command]
async fn clean_duplicates(
    app: AppHandle,
    files: Vec<String>,
    permanent: bool,
) -> Result<CleanupOutcome, String> {
    blocking(app, move |state, _| {
        Ok(duplicates::clean_duplicates_inner(state, files, permanent))
    })
    .await
}

// ---------- releases, updates, feedback ----------

#[tauri::command]
async fn get_release_notes(app: AppHandle) -> Result<Value, String> {
    blocking(app, move |_, _| Ok(misc::release_notes())).await
}

#[tauri::command]
async fn get_app_info(app: AppHandle) -> Result<AppInfo, String> {
    blocking(app, move |_, _| Ok(misc::app_info())).await
}

#[tauri::command]
async fn check_update(app: AppHandle) -> Result<UpdateResult, String> {
    blocking(app, move |_, _| Ok(misc::check_update())).await
}

#[tauri::command]
async fn install_update(app: AppHandle, version: String) -> Result<(), String> {
    let emitter = app.clone();
    blocking(app, move |_, _| {
        update_helper::install_update(&version, |stage, downloaded, total, percent| {
            let _ = emitter.emit(
                "update-progress",
                serde_json::json!({
                    "stage": stage,
                    "downloaded": downloaded,
                    "total": total,
                    "percent": percent,
                }),
            );
        })
    })
    .await
}

#[tauri::command]
fn quit_app(app: AppHandle) {
    app.exit(0);
}

#[tauri::command]
async fn open_url(app: AppHandle, url: String) -> Result<(), String> {
    blocking(app, move |_, _| misc::open_url_inner(&url)).await
}

#[tauri::command]
async fn submit_feedback(app: AppHandle, category: String, message: String) -> Result<(), String> {
    blocking(app, move |_, _| misc::submit_feedback_inner(&category, &message)).await
}

pub fn enforce_release_protection() {
    security::enforce_release_protection();
}

/// Runs the WPF-compatible `--apply-update` helper when requested. Returns
/// `None` for a normal app launch.
pub fn maybe_run_update_helper() -> Option<i32> {
    update_helper::maybe_run_update_helper()
}

/// Completes the migration to the Setup-based installation when the app was
/// updated in place from the WPF edition. Returns `true` when Setup was
/// launched and the current process must exit immediately.
pub fn maybe_migrate_legacy_install() -> bool {
    legacy_migration::maybe_migrate_legacy_install()
}

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    tauri::Builder::default()
        .plugin(tauri_plugin_opener::init())
        .plugin(tauri_plugin_dialog::init())
        .manage(AppState::default())
        .setup(|app| {
            update_helper::startup_maintenance();
            legacy_migration::cleanup_migration_temp();
            cleaner::ensure_app_dirs();
            let state = app.state::<AppState>();
            let _ = store::load_settings_inner(&state);
            Ok(())
        })
        .invoke_handler(tauri::generate_handler![
            scan_inventory,
            home_summary,
            get_program_icon,
            get_shell_icon,
            history_icon,
            measure_program_sizes,
            load_settings,
            save_settings,
            record_activity,
            is_upgrade_user,
            get_drives,
            get_dashboard_stats,
            scan_storage,
            cancel_storage_scan,
            get_cached_storage,
            clear_dashboard_cache,
            get_manual_items,
            add_manual_items,
            refresh_manual_item,
            remove_manual_item,
            remove_history_entry,
            refresh_history_sizes,
            scan_cleaner,
            clean_cleaner,
            cancel_cleaner,
            run_uninstall,
            recheck_removal,
            scan_leftovers,
            remove_leftovers,
            blocking_processes,
            close_blocking_processes,
            quarantine_paths,
            list_quarantine,
            restore_quarantine,
            delete_quarantine,
            open_quarantine_folder,
            list_directory,
            folder_size,
            delete_paths,
            open_path,
            reveal_path,
            get_special_folders,
            scan_duplicates,
            cancel_duplicate_scan,
            clean_duplicates,
            get_release_notes,
            get_app_info,
            check_update,
            install_update,
            quit_app,
            open_url,
            submit_feedback
        ])
        .run(tauri::generate_context!())
        .expect("error while running Polar Uninstaller");
}
