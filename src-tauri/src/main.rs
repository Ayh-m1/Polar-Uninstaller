// Prevents additional console window on Windows in release, DO NOT REMOVE!!
#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

fn main() {
    polar_uninstaller_tauri_lib::enforce_release_protection();
    if let Some(code) = polar_uninstaller_tauri_lib::maybe_run_update_helper() {
        std::process::exit(code);
    }
    if polar_uninstaller_tauri_lib::maybe_migrate_legacy_install() {
        return;
    }
    polar_uninstaller_tauri_lib::run()
}
