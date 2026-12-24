//! One-time migration for copies that were updated in place from the WPF
//! edition. The old Update Center only replaces `PolarUninstaller.exe`; this
//! module completes the switch to the Setup-based installation on first launch:
//! it downloads the published Setup (verified against the GitHub asset digest),
//! runs it silently, and exits so Setup can replace the running executable.
//! If that is not possible, it still removes the obsolete WPF leftovers locally.

use std::fs;
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::Command;

use winreg::enums::{
    HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_READ, KEY_WOW64_32KEY, KEY_WOW64_64KEY, KEY_WRITE,
};
use winreg::RegKey;

use crate::update_helper;
use crate::util::{normalize_path, CREATE_NO_WINDOW};

const UNINSTALL_ROOT: &str = r"Software\Microsoft\Windows\CurrentVersion\Uninstall";
const NEW_KEY: &str = "Polar Uninstaller";
const LEGACY_KEY: &str = "PolarUninstallerWpfRust";
const LEGACY_FILES: [&str; 5] = [
    "Polar Uninstaller.exe",
    "PolarLogo-v144-crisp.ico",
    "PolarLogo-v144-large.ico",
    "PolarLogo-v144.ico",
    "PolarLogo-v142.ico",
];

fn views() -> [(winreg::HKEY, u32); 4] {
    [
        (HKEY_LOCAL_MACHINE, KEY_WOW64_64KEY),
        (HKEY_LOCAL_MACHINE, KEY_WOW64_32KEY),
        (HKEY_CURRENT_USER, KEY_WOW64_64KEY),
        (HKEY_CURRENT_USER, KEY_WOW64_32KEY),
    ]
}

fn comparable_location(raw: &str) -> Option<String> {
    let expanded = crate::util::expand_env(raw.trim().trim_matches('"'));
    if expanded.trim().is_empty() {
        return None;
    }
    let normalized = normalize_path(&expanded);
    if normalized.is_empty() {
        None
    } else {
        Some(normalized)
    }
}

/// Returns the registry view of the first uninstall entry named `key_name`
/// whose InstallLocation points at `wanted_dir`.
fn location_matches(key_name: &str, wanted_dir: &str) -> Option<(winreg::HKEY, u32)> {
    let path = format!("{UNINSTALL_ROOT}\\{key_name}");
    for (hive, view) in views() {
        let base = RegKey::predef(hive);
        let Ok(key) = base.open_subkey_with_flags(&path, KEY_READ | view) else {
            continue;
        };
        let Ok(raw) = key.get_value::<String, _>("InstallLocation") else {
            continue;
        };
        if comparable_location(&raw)
            .map(|loc| loc.eq_ignore_ascii_case(wanted_dir))
            .unwrap_or(false)
        {
            return Some((hive, view));
        }
    }
    None
}

fn delete_legacy_keys() {
    for (hive, view) in views() {
        let base = RegKey::predef(hive);
        let Ok(uninstall) = base.open_subkey_with_flags(UNINSTALL_ROOT, KEY_WRITE | view) else {
            continue;
        };
        let _ = uninstall.delete_subkey(LEGACY_KEY);
    }
}

/// Re-points the legacy uninstall entry's icon at the new executable when the
/// legacy entry is still the active uninstaller (local-only fallback).
fn update_legacy_display_icon(wanted_dir: &str, exe_path: &str) {
    let path = format!("{UNINSTALL_ROOT}\\{LEGACY_KEY}");
    let icon = format!("\"{exe_path}\"");
    for (hive, view) in views() {
        let base = RegKey::predef(hive);
        let Ok(key) = base.open_subkey_with_flags(&path, KEY_READ | KEY_WRITE | view) else {
            continue;
        };
        let Ok(raw) = key.get_value::<String, _>("InstallLocation") else {
            continue;
        };
        let matches = comparable_location(&raw)
            .map(|loc| loc.eq_ignore_ascii_case(wanted_dir))
            .unwrap_or(false);
        if matches {
            let _ = key.set_value("DisplayIcon", &icon);
        }
    }
}

fn cleanup_legacy_shortcuts() {
    if let Some(appdata) = std::env::var_os("APPDATA") {
        let base = PathBuf::from(appdata);
        let programs = base.join(r"Microsoft\Windows\Start Menu\Programs");
        let folder = programs.join("Polar Uninstaller");
        let _ = fs::remove_file(folder.join("Polar Uninstaller.lnk"));
        let _ = fs::remove_dir(&folder);
        let wpf_folder = programs.join("Polar Uninstaller (WPF)");
        let _ = fs::remove_file(wpf_folder.join("Polar Uninstaller.lnk"));
        let _ = fs::remove_dir(&wpf_folder);
        let _ = fs::remove_file(programs.join("Polar Uninstaller.lnk"));
        let _ = fs::remove_dir_all(base.join("PolarUninstaller"));
    }
    if let Some(program_data) = std::env::var_os("PROGRAMDATA") {
        let programs = PathBuf::from(program_data).join(r"Microsoft\Windows\Start Menu\Programs");
        // The current Setup stores its shortcut inside the `Polar Uninstaller`
        // folder; a top-level file is the broken shortcut left by an old build.
        let _ = fs::remove_file(programs.join("Polar Uninstaller.lnk"));
        let wpf_folder = programs.join("Polar Uninstaller (WPF)");
        let _ = fs::remove_file(wpf_folder.join("Polar Uninstaller.lnk"));
        let _ = fs::remove_dir(&wpf_folder);
    }
    for desktop in crate::util::desktop_dirs() {
        let _ = fs::remove_file(desktop.join("Polar Uninstaller (WPF).lnk"));
    }
}

fn user_legacy_shortcut_exists() -> bool {
    std::env::var_os("APPDATA")
        .map(|base| {
            PathBuf::from(base)
                .join(r"Microsoft\Windows\Start Menu\Programs\Polar Uninstaller\Polar Uninstaller.lnk")
                .exists()
        })
        .unwrap_or(false)
}

fn cleanup_local(exe_dir: &Path, exe_path: &str, exe_dir_norm: &str, remove_legacy_key: bool) {
    for name in LEGACY_FILES {
        let path = exe_dir.join(name);
        if path.exists() {
            let _ = fs::remove_file(&path);
        }
    }
    cleanup_legacy_shortcuts();
    update_legacy_display_icon(exe_dir_norm, exe_path);
    if remove_legacy_key {
        delete_legacy_keys();
    }
    update_helper::log_line("Legacy cleanup completed locally.");
}

fn try_migrate_via_setup() -> Result<(), String> {
    let version = env!("CARGO_PKG_VERSION");
    let user_agent = format!("PolarUninstallerTauri/{version}");
    let asset_name = format!("PolarUninstaller-Setup-v{version}.exe");
    let published =
        update_helper::published_asset_named(version, &asset_name, &user_agent)?.ok_or_else(
            || format!("{asset_name} is not published for v{version}"),
        )?;
    let (size, digest) = published;
    let Some(expected_hash) = digest.strip_prefix("sha256:") else {
        return Err("published Setup has no SHA-256 digest".into());
    };
    let expected_hash = expected_hash.to_ascii_lowercase();
    if size <= 0
        || expected_hash.len() != 64
        || !expected_hash.chars().all(|c| c.is_ascii_hexdigit())
    {
        return Err("published Setup digest is invalid".into());
    }

    let temp_root = std::env::temp_dir().join(format!("PolarSetupMigration-{}", std::process::id()));
    let _ = fs::remove_dir_all(&temp_root);
    fs::create_dir_all(&temp_root).map_err(|e| format!("temp dir: {e}"))?;
    let setup_path = temp_root.join(&asset_name);
    let url = format!(
        "https://github.com/Ayh-m1/Polar-Uninstaller/releases/download/v{version}/{asset_name}"
    );
    let output = Command::new("curl.exe")
        .args([
            "-fsSL",
            "--retry",
            "2",
            "--max-time",
            "180",
            "-A",
            &user_agent,
        ])
        .arg("-o")
        .arg(&setup_path)
        .arg(&url)
        .creation_flags(CREATE_NO_WINDOW)
        .output()
        .map_err(|e| format!("curl: {e}"))?;
    if !output.status.success() {
        return Err(format!(
            "download failed: {}",
            String::from_utf8_lossy(&output.stderr).trim()
        ));
    }
    let downloaded_size = fs::metadata(&setup_path)
        .map_err(|e| format!("metadata: {e}"))?
        .len();
    if downloaded_size != size as u64 {
        return Err("downloaded Setup size mismatch".into());
    }
    if !update_helper::hash_equals(&setup_path, &expected_hash) {
        return Err("downloaded Setup checksum mismatch".into());
    }
    if !update_helper::is_pe_x64(&setup_path) {
        return Err("downloaded Setup is not a PE x64 executable".into());
    }
    if update_helper::file_version(&setup_path) != update_helper::parse_version(version) {
        return Err("downloaded Setup version mismatch".into());
    }

    let pid = std::process::id().to_string();
    let child = Command::new(&setup_path)
        .args(["/S", "/R", "--wait-pid", &pid])
        .creation_flags(CREATE_NO_WINDOW)
        .spawn()
        .map_err(|e| format!("launch Setup: {e}"))?;
    update_helper::log_line(&format!(
        "Legacy install migrated via Setup (pid {}), source {}",
        child.id(),
        setup_path.display()
    ));
    Ok(())
}

/// Returns `true` when this process launched Setup to migrate the installation
/// and must exit now so Setup can replace it.
pub fn maybe_migrate_legacy_install() -> bool {
    let Ok(exe) = std::env::current_exe() else {
        return false;
    };
    let is_main_exe = exe
        .file_name()
        .and_then(|name| name.to_str())
        .map(|name| name.eq_ignore_ascii_case("PolarUninstaller.exe"))
        .unwrap_or(false);
    if !is_main_exe {
        return false;
    }
    let Some(dir) = exe.parent() else {
        return false;
    };
    let exe_dir = normalize_path(&dir.to_string_lossy());
    let exe_path = normalize_path(&exe.to_string_lossy());
    let new_key = location_matches(NEW_KEY, &exe_dir).is_some();
    let legacy_key = location_matches(LEGACY_KEY, &exe_dir).is_some();
    if !new_key && !legacy_key {
        // Portable/standalone copy; leave any separate installation untouched.
        return false;
    }

    let has_legacy_files = LEGACY_FILES.iter().any(|name| dir.join(name).exists());
    let has_legacy_shortcut = user_legacy_shortcut_exists();
    if new_key && !legacy_key && !has_legacy_files && !has_legacy_shortcut {
        return false;
    }

    if legacy_key && !new_key {
        match try_migrate_via_setup() {
            Ok(()) => return true,
            Err(error) => {
                update_helper::log_line(&format!(
                    "Legacy migration via Setup was not possible: {error}; cleaning up locally."
                ));
            }
        }
    }

    cleanup_local(dir, &exe_path, &exe_dir, new_key);
    false
}

/// Removes the temporary download directories left by Setup migrations after
/// the new app has been restarted.
pub fn cleanup_migration_temp() {
    let Ok(entries) = fs::read_dir(std::env::temp_dir()) else {
        return;
    };
    for entry in entries.flatten() {
        let name = entry.file_name();
        let name = name.to_string_lossy();
        if name.starts_with("PolarSetupMigration-") {
            let _ = fs::remove_dir_all(entry.path());
        }
    }
}
