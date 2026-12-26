use serde::{Deserialize, Serialize};

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct Program {
    pub id: String,
    pub name: String,
    pub publisher: String,
    pub version: String,
    pub location: String,
    pub icon_path: String,
    pub size_bytes: Option<u64>,
    pub size_kb: Option<u64>,
    pub uninstall: String,
    pub quiet_uninstall: String,
    pub source: String,
    pub identifier: String,
    pub install_date: String,
    pub url: String,
    /// Full registry path of the uninstall key, e.g. HKLM\SOFTWARE\...\Uninstall\{GUID}
    pub registry_key: String,
    pub is_game: bool,
    pub is_store: bool,
    pub is_launcher_game: bool,
    pub package_full_name: String,
    pub package_family: String,
    pub app_id: String,
    /// ARP key name or package identity name (used by the icon resolver).
    #[serde(default)]
    pub registry_subkey: String,
    /// Additional icon sources discovered during the inventory scan.
    #[serde(default)]
    pub icon_candidates: Vec<String>,
    /// Other exact Store registrations grouped into this row.
    #[serde(default)]
    pub extra_packages: Vec<String>,
}

impl Program {
    pub fn empty(name: &str) -> Self {
        Self {
            id: String::new(),
            name: name.to_string(),
            publisher: String::new(),
            version: String::new(),
            location: String::new(),
            icon_path: String::new(),
            size_bytes: None,
            size_kb: None,
            uninstall: String::new(),
            quiet_uninstall: String::new(),
            source: "Windows".into(),
            identifier: String::new(),
            install_date: String::new(),
            url: String::new(),
            registry_key: String::new(),
            is_game: false,
            is_store: false,
            is_launcher_game: false,
            package_full_name: String::new(),
            package_family: String::new(),
            app_id: String::new(),
            registry_subkey: String::new(),
            icon_candidates: Vec::new(),
            extra_packages: Vec::new(),
        }
    }
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct AppSettings {
    pub theme: String,
    pub arabic: bool,
    pub sidebar_collapsed: bool,
    pub cleaner_categories: Option<Vec<String>>,
    pub deep_uninstaller_sort: Option<String>,
    pub file_browser_sort: Option<String>,
    pub file_browser_sort_direction: Option<String>,
    pub duplicate_sort: Option<String>,
    pub duplicate_sort_ascending: bool,
    pub selection_tip_dismissed: bool,
    pub show_hidden_items: bool,
    pub last_seen_version: Option<String>,
    pub log_collapsed: bool,
    pub effects: bool,
    pub program_cards: bool,
    pub window_width: Option<f64>,
    pub window_height: Option<f64>,
    pub window_left: Option<f64>,
    pub window_top: Option<f64>,
    pub window_maximized: bool,
}

impl Default for AppSettings {
    fn default() -> Self {
        Self {
            theme: "Obsidian Gold".into(),
            arabic: false,
            sidebar_collapsed: false,
            cleaner_categories: None,
            deep_uninstaller_sort: None,
            file_browser_sort: None,
            file_browser_sort_direction: None,
            duplicate_sort: None,
            duplicate_sort_ascending: false,
            selection_tip_dismissed: false,
            show_hidden_items: false,
            last_seen_version: None,
            log_collapsed: true,
            effects: true,
            program_cards: true,
            window_width: None,
            window_height: None,
            window_left: None,
            window_top: None,
            window_maximized: false,
        }
    }
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct SettingsEnvelope {
    pub settings: AppSettings,
    pub load_error: Option<String>,
    pub had_stored: bool,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct DriveInfo {
    pub name: String,
    pub letter: String,
    pub root: String,
    pub label: String,
    pub total: u64,
    pub free: u64,
    pub used: u64,
    pub kind: String,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct HomeSummary {
    pub drives: Vec<DriveInfo>,
    pub system_drive: String,
    pub programs: usize,
    pub space_freed: u64,
    pub recent_uninstalls: u64,
    pub ram_total: u64,
    pub ram_available: u64,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct LeftoverItem {
    pub id: String,
    pub kind: String,
    pub path: String,
    pub label: String,
    pub size_bytes: u64,
    pub detail: String,
    /// Personal data (saves, settings, profiles) that deep cleanup keeps for review.
    #[serde(default)]
    pub preserved: bool,
    /// High-confidence application leftover that may be cleaned automatically.
    #[serde(default)]
    pub auto_clean: bool,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct LeftoverScan {
    pub items: Vec<LeftoverItem>,
    pub total_bytes: u64,
    pub scanned_at: String,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct UninstallOutcome {
    pub operation_id: String,
    pub program_id: String,
    pub name: String,
    pub status: String,
    pub verified: bool,
    pub message: String,
    pub exit_code: Option<i32>,
    pub size_bytes: u64,
    pub history_recorded: bool,
    pub leftovers: LeftoverScan,
    pub attempts: u32,
    /// Processes that were closed automatically before removal started.
    #[serde(default)]
    pub closed_processes: Vec<String>,
    /// True when the application files were removed by Polar's verified direct pass.
    #[serde(default)]
    pub direct_removal: bool,
    /// Automatic cleanup of eligible registry, shortcut and application-data leftovers (backed up).
    #[serde(default)]
    pub cleanup: Option<CleanupOutcome>,
    /// Number of personal data files preserved for review inside the installation folder.
    #[serde(default)]
    pub preserved_count: usize,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase", default)]
pub struct UninstallOptions {
    pub auto_close_processes: bool,
    pub direct_sweep: bool,
    pub auto_clean: bool,
    pub quarantine: bool,
}

impl Default for UninstallOptions {
    fn default() -> Self {
        Self {
            auto_close_processes: true,
            direct_sweep: true,
            auto_clean: true,
            quarantine: true,
        }
    }
}

impl UninstallOptions {
    /// Legacy official-uninstaller-only flow (used by the base regression tests).
    pub fn official_only() -> Self {
        Self {
            auto_close_processes: false,
            direct_sweep: false,
            auto_clean: false,
            quarantine: true,
        }
    }
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct ActionResult {
    pub path: String,
    pub success: bool,
    pub error: Option<String>,
    pub freed_bytes: u64,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct CleanupOutcome {
    pub items: Vec<ActionResult>,
    pub freed_bytes: u64,
    pub quarantined: usize,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct HistoryEntry {
    pub operation_id: String,
    pub name: String,
    pub publisher: String,
    pub source: String,
    pub identifier: String,
    pub location: String,
    pub size_bytes: Option<u64>,
    pub removed_at: String,
    pub message: String,
    pub leftovers_bytes: u64,
    /// PNG/data-URL logo captured before removal; the installed files (and
    /// therefore the original icon) are gone once the uninstall completes.
    #[serde(default)]
    pub icon_data_url: Option<String>,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct DashboardStats {
    pub programs: usize,
    pub space_freed: u64,
    pub history: Vec<HistoryEntry>,
    pub metrics: ActivityMetrics,
    pub drives: Vec<DriveInfo>,
    pub system_drive: String,
}

#[derive(Serialize, Deserialize, Clone, Debug, Default)]
#[serde(rename_all = "camelCase")]
pub struct ActivityMetrics {
    pub opens: u64,
    pub clicks: u64,
    pub days: Vec<ActivityDay>,
}

#[derive(Serialize, Deserialize, Clone, Debug, Default)]
#[serde(rename_all = "camelCase")]
pub struct ActivityDay {
    pub date: String,
    pub opens: u64,
    pub clicks: u64,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct CleanerCategoryResult {
    pub key: String,
    pub files: u64,
    pub directories: u64,
    pub bytes: u64,
    pub skipped: u64,
    pub detail: String,
    pub error: Option<String>,
    pub candidates: Vec<ShortcutCandidate>,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct ShortcutCandidate {
    pub path: String,
    pub target: String,
    pub name: String,
    pub bytes: u64,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct CleanerScanResult {
    pub categories: Vec<CleanerCategoryResult>,
    pub scanned_at: String,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct CleanerCleanResult {
    pub categories: Vec<CleanerCategoryResult>,
    pub freed_bytes: u64,
    pub files: u64,
    pub directories: u64,
    pub skipped: u64,
    pub failed_categories: u32,
    pub cancelled: bool,
    pub messages: Vec<String>,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct StorageItem {
    pub path: String,
    pub name: String,
    pub bytes: u64,
    pub files: u64,
    pub is_dir: bool,
    pub is_protected: bool,
    pub manual: bool,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct StorageScanResult {
    pub root: String,
    pub folders: Vec<StorageItem>,
    pub files: Vec<StorageItem>,
    pub scanned_files: u64,
    pub scanned_dirs: u64,
    pub total_bytes: u64,
    pub cancelled: bool,
    pub duration_ms: u64,
    pub min_file_bytes: u64,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct ManualItem {
    pub path: String,
    pub name: String,
    pub bytes: u64,
    pub is_dir: bool,
    pub missing: bool,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct DuplicateFile {
    pub path: String,
    pub name: String,
    pub dir: String,
    pub size: u64,
    pub modified: Option<i64>,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct DuplicateGroup {
    pub id: String,
    pub hash: String,
    pub size: u64,
    pub wasted_bytes: u64,
    pub files: Vec<DuplicateFile>,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct DuplicateScanResult {
    pub root: String,
    pub groups: Vec<DuplicateGroup>,
    pub scanned_files: u64,
    pub hashed_files: u64,
    pub total_groups: u64,
    pub wasted_bytes: u64,
    pub cancelled: bool,
    pub duration_ms: u64,
    pub errors: u64,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct BrowserEntry {
    pub name: String,
    pub path: String,
    pub is_dir: bool,
    pub size: Option<u64>,
    pub modified: Option<i64>,
    pub created: Option<i64>,
    pub hidden: bool,
    pub extension: String,
    pub is_drive: bool,
    pub is_reparse: bool,
    pub drive_total: Option<u64>,
    pub drive_free: Option<u64>,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct FolderSizeResult {
    pub bytes: u64,
    pub files: u64,
    pub directories: u64,
    pub ok: bool,
    pub cancelled: bool,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct QuarantineEntry {
    pub id: String,
    pub original_path: String,
    pub stored_path: String,
    pub size_bytes: u64,
    pub kind: String,
    pub label: String,
    pub owner: String,
    pub quarantined_at: String,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct UpdateAsset {
    pub name: String,
    pub url: String,
    pub size: u64,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct UpdateResult {
    pub status: String,
    pub current_version: String,
    pub latest_version: Option<String>,
    pub release_name: Option<String>,
    pub release_url: Option<String>,
    pub notes: Option<String>,
    pub published_at: Option<String>,
    pub assets: Vec<UpdateAsset>,
    pub message: Option<String>,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(rename_all = "camelCase")]
pub struct AppInfo {
    pub name: String,
    pub version: String,
    pub publisher: String,
    pub is_tauri: bool,
}
