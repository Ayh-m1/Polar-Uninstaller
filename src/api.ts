import { invoke } from '@tauri-apps/api/core';
import type {
  ActionResult,
  ActivityMetrics,
  AppInfo,
  AppSettings,
  BrowserEntry,
  CleanerCleanResult,
  CleanerScanResult,
  CleanupOutcome,
  DashboardStats,
  DriveInfo,
  DuplicateScanResult,
  FolderSizeResult,
  HomeSummary,
  LeftoverItem,
  LeftoverScan,
  ManualItem,
  ProcessInfo,
  Program,
  ProgramIconResult,
  QuarantineEntry,
  ReleaseNote,
  SettingsEnvelope,
  SpecialFolders,
  StorageScanResult,
  UninstallOptions,
  UninstallOutcome,
  UpdateResult,
  HistoryEntry,
} from './types';

export function errText(error: unknown): string {
  if (typeof error === 'string') return error;
  if (error instanceof Error) return error.message;
  if (error && typeof error === 'object' && 'message' in error) {
    const message = (error as { message?: unknown }).message;
    if (typeof message === 'string') return message;
  }
  try {
    return JSON.stringify(error);
  } catch {
    return String(error);
  }
}

const call = <T>(cmd: string, args?: Record<string, unknown>) =>
  invoke<T>(cmd, args).catch((e) => Promise.reject(new Error(errText(e))));

export const api = {
  scanInventory: (force = false) => call<Program[]>('scan_inventory', { force }),
  getProgramIcon: (program: Program) =>
    call<ProgramIconResult>('get_program_icon', {
      request: {
        iconPath: program.iconPath || '',
        location: program.location || '',
        name: program.name,
        iconCandidates: program.iconCandidates ?? [],
        uninstall: program.uninstall || '',
        source: program.source || '',
        identifier: program.identifier || '',
        registryKey: program.registryKey || '',
        registrySubkey: program.registrySubkey || '',
        packageFullName: program.packageFullName || '',
        isGame: !!program.isGame,
        publisher: program.publisher || '',
      },
    }),
  getShellIcon: (path: string) => call<ProgramIconResult>('get_shell_icon', { path }),
  historyIcon: (operationId: string) =>
    call<ProgramIconResult>('history_icon', { operationId }),
  measureProgramSizes: (items: { id: string; location: string }[]) =>
    call<{ id: string; bytes: number | null }[]>('measure_program_sizes', { items }),
  homeSummary: () => call<HomeSummary>('home_summary'),

  loadSettings: () => call<SettingsEnvelope>('load_settings'),
  saveSettings: (settings: AppSettings) => call<AppSettings>('save_settings', { settings }),
  recordActivity: (open: boolean) => call<ActivityMetrics>('record_activity', { open }),
  isUpgradeUser: () => call<boolean>('is_upgrade_user'),

  getDrives: () => call<DriveInfo[]>('get_drives'),
  dashboardStats: () => call<DashboardStats>('get_dashboard_stats'),
  scanStorage: (root: string, minFileBytes: number, limit: number) =>
    call<StorageScanResult>('scan_storage', { root, minFileBytes, limit }),
  cancelStorageScan: () => call<void>('cancel_storage_scan'),
  getCachedStorage: () => call<StorageScanResult | null>('get_cached_storage'),
  clearDashboardCache: () => call<boolean>('clear_dashboard_cache'),
  getManualItems: () => call<ManualItem[]>('get_manual_items'),
  addManualItems: (paths: string[]) => call<ManualItem[]>('add_manual_items', { paths }),
  refreshManualItem: (path: string) => call<ManualItem[]>('refresh_manual_item', { path }),
  removeManualItem: (path: string) => call<ManualItem[]>('remove_manual_item', { path }),
  removeHistoryEntry: (operationId: string) =>
    call<HistoryEntry[]>('remove_history_entry', { operationId }),
  refreshHistorySizes: () => call<HistoryEntry[]>('refresh_history_sizes'),

  scanCleaner: (categories?: string[]) =>
    call<CleanerScanResult>('scan_cleaner', { categories: categories ?? null }),
  cleanCleaner: (categories: string[], shortcutPaths: string[]) =>
    call<CleanerCleanResult>('clean_cleaner', { categories, shortcutPaths }),
  cancelCleaner: () => call<void>('cancel_cleaner'),

  runUninstall: (program: Program, options?: UninstallOptions) =>
    call<UninstallOutcome>('run_uninstall', { program, options: options ?? null }),
  recheckRemoval: (program: Program, operationId?: string) =>
    call<UninstallOutcome>('recheck_removal', { program, operationId: operationId ?? null }),
  scanLeftovers: (program: Program) => call<LeftoverScan>('scan_leftovers', { program }),
  removeLeftovers: (items: LeftoverItem[], owner: string, quarantine: boolean, operationId: string) =>
    call<CleanupOutcome>('remove_leftovers', { items, owner, quarantine, operationId }),
  blockingProcesses: (program: Program) => call<ProcessInfo[]>('blocking_processes', { program }),
  closeBlockingProcesses: (program: Program) =>
    call<ActionResult[]>('close_blocking_processes', { program }),

  quarantinePaths: (paths: string[], owner: string, label: string) =>
    call<ActionResult[]>('quarantine_paths', { paths, owner, label }),
  listQuarantine: () => call<QuarantineEntry[]>('list_quarantine'),
  restoreQuarantine: (ids: string[]) => call<ActionResult[]>('restore_quarantine', { ids }),
  deleteQuarantine: (ids: string[]) => call<ActionResult[]>('delete_quarantine', { ids }),
  openQuarantineFolder: () => call<void>('open_quarantine_folder'),

  listDirectory: (path: string, showHidden: boolean) =>
    call<BrowserEntry[]>('list_directory', { path, showHidden }),
  folderSize: (path: string) => call<FolderSizeResult>('folder_size', { path }),
  deletePaths: (paths: string[], permanent: boolean) =>
    call<ActionResult[]>('delete_paths', { paths, permanent }),
  openPath: (path: string) => call<void>('open_path', { path }),
  revealPath: (path: string) => call<void>('reveal_path', { path }),
  getSpecialFolders: () => call<SpecialFolders>('get_special_folders'),

  scanDuplicates: (root: string, minSize: number) =>
    call<DuplicateScanResult>('scan_duplicates', { root, minSize }),
  cancelDuplicateScan: () => call<void>('cancel_duplicate_scan'),
  cleanDuplicates: (files: string[], permanent: boolean) =>
    call<CleanupOutcome>('clean_duplicates', { files, permanent }),

  getReleaseNotes: () => call<ReleaseNote[]>('get_release_notes'),
  getAppInfo: () => call<AppInfo>('get_app_info'),
  checkUpdate: () => call<UpdateResult>('check_update'),
  installUpdate: (version: string) => call<void>('install_update', { version }),
  quitApp: () => call<void>('quit_app'),
  openUrl: (url: string) => call<void>('open_url', { url }),
  submitFeedback: (category: string, message: string) =>
    call<void>('submit_feedback', { category, message }),
};
