export interface Program {
  id: string;
  name: string;
  publisher: string;
  version: string;
  location: string;
  iconPath: string;
  sizeBytes: number | null;
  sizeKb: number | null;
  uninstall: string;
  quietUninstall: string;
  source: string;
  identifier: string;
  installDate: string;
  url: string;
  registryKey: string;
  isGame: boolean;
  isStore: boolean;
  isLauncherGame: boolean;
  packageFullName: string;
  packageFamily: string;
  appId: string;
  registrySubkey?: string;
  iconCandidates?: string[];
  extraPackages?: string[];
}

export interface AppSettings {
  theme: string;
  arabic: boolean;
  sidebarCollapsed: boolean;
  cleanerCategories: string[] | null;
  deepUninstallerSort: string | null;
  fileBrowserSort: string | null;
  fileBrowserSortDirection: string | null;
  duplicateSort: string | null;
  duplicateSortAscending: boolean;
  selectionTipDismissed: boolean;
  showHiddenItems: boolean;
  lastSeenVersion: string | null;
  logCollapsed: boolean;
  effects: boolean;
  programCards: boolean;
  windowWidth: number | null;
  windowHeight: number | null;
  windowLeft: number | null;
  windowTop: number | null;
  windowMaximized: boolean;
}

export interface SettingsEnvelope {
  settings: AppSettings;
  loadError: string | null;
  hadStored: boolean;
}

export interface DriveInfo {
  name: string;
  letter: string;
  root: string;
  label: string;
  total: number;
  free: number;
  used: number;
  kind: string;
}

export interface HomeSummary {
  drives: DriveInfo[];
  systemDrive: string;
  programs: number;
  spaceFreed: number;
  recentUninstalls: number;
  ramTotal: number;
  ramAvailable: number;
}

export interface LeftoverItem {
  id: string;
  kind: 'registry' | 'folder' | 'file' | string;
  path: string;
  label: string;
  sizeBytes: number;
  detail: string;
  /** Personal data (saves/settings) kept for review by deep cleanup. */
  preserved?: boolean;
  /** High-confidence leftover that deep cleanup may remove automatically. */
  autoClean?: boolean;
}

export interface LeftoverScan {
  items: LeftoverItem[];
  totalBytes: number;
  scannedAt: string;
}

export interface UninstallOutcome {
  operationId: string;
  programId: string;
  name: string;
  status: 'verified' | 'unverified' | 'unavailable' | string;
  verified: boolean;
  message: string;
  exitCode: number | null;
  sizeBytes: number;
  historyRecorded: boolean;
  leftovers: LeftoverScan;
  attempts: number;
  closedProcesses?: string[];
  directRemoval?: boolean;
  cleanup?: CleanupOutcome | null;
  preservedCount?: number;
}

export interface UninstallOptions {
  autoCloseProcesses?: boolean;
  directSweep?: boolean;
  autoClean?: boolean;
  quarantine?: boolean;
}

export interface UninstallProgress {
  programId: string;
  stage: string;
  detail?: string;
}

export interface ActionResult {
  path: string;
  success: boolean;
  error: string | null;
  freedBytes: number;
}

export interface CleanupOutcome {
  items: ActionResult[];
  freedBytes: number;
  quarantined: number;
}

export interface HistoryEntry {
  operationId: string;
  name: string;
  publisher: string;
  source: string;
  identifier: string;
  location: string;
  sizeBytes: number | null;
  removedAt: string;
  message: string;
  leftoversBytes: number;
  /** Logo snapshot saved before removal; older entries may not have one. */
  iconDataUrl?: string | null;
}

export interface ActivityDay {
  date: string;
  opens: number;
  clicks: number;
}

export interface ActivityMetrics {
  opens: number;
  clicks: number;
  days: ActivityDay[];
}

export interface DashboardStats {
  programs: number;
  spaceFreed: number;
  history: HistoryEntry[];
  metrics: ActivityMetrics;
  drives: DriveInfo[];
  systemDrive: string;
}

export interface CleanerCategoryResult {
  key: string;
  files: number;
  directories: number;
  bytes: number;
  skipped: number;
  detail: string;
  error: string | null;
  candidates: ShortcutCandidate[];
}

export interface ShortcutCandidate {
  path: string;
  target: string;
  name: string;
  bytes: number;
}

export interface CleanerScanResult {
  categories: CleanerCategoryResult[];
  scannedAt: string;
}

export interface CleanerCleanResult {
  categories: CleanerCategoryResult[];
  freedBytes: number;
  files: number;
  directories: number;
  skipped: number;
  failedCategories: number;
  cancelled: boolean;
  messages: string[];
}

export interface StorageItem {
  path: string;
  name: string;
  bytes: number;
  files: number;
  isDir: boolean;
  isProtected: boolean;
  manual: boolean;
}

export interface StorageScanResult {
  root: string;
  folders: StorageItem[];
  files: StorageItem[];
  scannedFiles: number;
  scannedDirs: number;
  totalBytes: number;
  cancelled: boolean;
  durationMs: number;
  minFileBytes: number;
}

export interface ManualItem {
  path: string;
  name: string;
  bytes: number;
  isDir: boolean;
  missing: boolean;
}

export interface DuplicateFile {
  path: string;
  name: string;
  dir: string;
  size: number;
  modified: number | null;
}

export interface DuplicateGroup {
  id: string;
  hash: string;
  size: number;
  wastedBytes: number;
  files: DuplicateFile[];
}

export interface DuplicateScanResult {
  root: string;
  groups: DuplicateGroup[];
  scannedFiles: number;
  hashedFiles: number;
  totalGroups: number;
  wastedBytes: number;
  cancelled: boolean;
  durationMs: number;
  errors: number;
}

export interface BrowserEntry {
  name: string;
  path: string;
  isDir: boolean;
  size: number | null;
  modified: number | null;
  created: number | null;
  hidden: boolean;
  extension: string;
  isDrive: boolean;
  isReparse: boolean;
  driveTotal: number | null;
  driveFree: number | null;
}

export interface FolderSizeResult {
  bytes: number;
  files: number;
  directories: number;
  ok: boolean;
  cancelled: boolean;
}

export interface QuarantineEntry {
  id: string;
  originalPath: string;
  storedPath: string;
  sizeBytes: number;
  kind: string;
  label: string;
  owner: string;
  quarantinedAt: string;
}

export interface UpdateAsset {
  name: string;
  url: string;
  size: number;
}

export interface UpdateResult {
  status: 'available' | 'up_to_date' | 'error' | string;
  currentVersion: string;
  latestVersion: string | null;
  releaseName: string | null;
  releaseUrl: string | null;
  notes: string | null;
  publishedAt: string | null;
  assets: UpdateAsset[];
  message: string | null;
}

export interface UpdateProgress {
  stage: 'preparing' | 'downloading' | 'verifying' | 'launching' | 'restarting' | string;
  downloaded: number;
  total: number | null;
  percent: number | null;
}

export interface AppInfo {
  name: string;
  version: string;
  publisher: string;
  isTauri: boolean;
}

export interface ProcessInfo {
  id: number;
  name: string;
  path: string;
}

export interface SpecialFolders {
  home: string;
  desktop: string;
  documents: string;
  downloads: string;
}

export interface ReleaseNote {
  version: string;
  en: string[];
  ar: string[];
}

export interface ProgramIconResult {
  dataUrl: string | null;
  tone: string | null;
  component?: boolean;
}
