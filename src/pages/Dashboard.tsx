import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { open as openDialog } from '@tauri-apps/plugin-dialog';
import { api } from '../api';
import { useApp } from '../context';
import { formatBytes, formatNumber } from '../format';
import { Icon } from '../icons';
import { Ring } from '../ui';
import type { DashboardStats, DriveInfo, HistoryEntry, ManualItem, StorageItem, StorageScanResult } from '../types';

type Tab = 'folders' | 'files';

const FILE_FILTERS = [
  { value: 0, en: 'All file sizes', ar: 'جميع أحجام الملفات' },
  { value: 10 * 1024 * 1024, en: '10 MB or larger', ar: '10 ميغابايت أو أكبر' },
  { value: 50 * 1024 * 1024, en: '50 MB or larger', ar: '50 ميغابايت أو أكبر' },
  { value: 100 * 1024 * 1024, en: '100 MB or larger', ar: '100 ميغابايت أو أكبر' },
  { value: 500 * 1024 * 1024, en: '500 MB or larger', ar: '500 ميغابايت أو أكبر' },
  { value: 1024 * 1024 * 1024, en: '1 GB or larger', ar: '1 غيغابايت أو أكبر' },
  { value: 5 * 1024 * 1024 * 1024, en: '5 GB or larger', ar: '5 غيغابايت أو أكبر' },
];

const DEFAULT_VISIBLE = 50;
const PAGE_SIZE = 8;

/** Date/time in WPF "G" / "g" style: 12/23/2026 5:15 PM (or with seconds omitted). */
function formatWpfDateTime(iso: string | null | undefined): string {
  if (!iso) return '-';
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return iso;
  try {
    return new Intl.DateTimeFormat('en-US', {
      year: 'numeric',
      month: 'numeric',
      day: 'numeric',
      hour: 'numeric',
      minute: '2-digit',
    })
      .format(date)
      .replace(',', '');
  } catch {
    return date.toLocaleString();
  }
}

function HistoryIcon({ entry }: { entry: HistoryEntry }) {
  const [src, setSrc] = useState<string | null>(entry.iconDataUrl ?? null);
  useEffect(() => {
    let alive = true;
    setSrc(entry.iconDataUrl ?? null);
    if (!entry.iconDataUrl) {
      api
        .historyIcon(entry.operationId)
        .then((result) => {
          if (alive && result.dataUrl) setSrc(result.dataUrl);
        })
        .catch(() => undefined);
    }
    return () => {
      alive = false;
    };
  }, [entry.operationId, entry.iconDataUrl]);
  const initial =
    Array.from(entry.name.trim()).find((ch) => /[A-Za-z0-9\u0600-\u06FF]/.test(ch))?.toUpperCase() ?? '•';
  return (
    <span className="dash-recent-icon" aria-hidden="true">
      {src ? <img src={src} alt="" draggable={false} /> : <span className="dash-recent-glyph">{initial}</span>}
    </span>
  );
}

export default function Dashboard() {
  const { t, ar, log, toast, navigate, refreshKey } = useApp();
  const [stats, setStats] = useState<DashboardStats | null>(null);
  const [loadingStats, setLoadingStats] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [selectedDriveRoot, setSelectedDriveRoot] = useState<string>('');
  const [result, setResult] = useState<StorageScanResult | null>(null);
  const [resultCached, setResultCached] = useState(false);
  const [resultAt, setResultAt] = useState<string>('');
  const [manual, setManual] = useState<ManualItem[]>([]);
  const [scanning, setScanning] = useState(false);
  const [cancelling, setCancelling] = useState(false);
  const [scanError, setScanError] = useState<string | null>(null);
  const [scanTarget, setScanTarget] = useState('');
  const [tab, setTab] = useState<Tab>('folders');
  const [minFile, setMinFile] = useState(0);
  const [visible, setVisible] = useState(DEFAULT_VISIBLE);
  const [historyBusy, setHistoryBusy] = useState<string | null>(null);
  const [manualBusy, setManualBusy] = useState<string | null>(null);
  const [hiddenScan, setHiddenScan] = useState<Set<string>>(new Set());
  const [elapsed, setElapsed] = useState(0);
  const [scanNote, setScanNote] = useState<string>('');
  const scanStartRef = useRef(0);

  const loadStats = useCallback(async () => {
    try {
      const data = await api.dashboardStats();
      setStats(data);
      setSelectedDriveRoot((current) => {
        if (current) return current;
        const sys = data.drives.find((d) => d.letter.toUpperCase() === data.systemDrive.replace(':', '').toUpperCase());
        return (sys ?? data.drives[0])?.root ?? '';
      });
    } catch (e) {
      const message = e instanceof Error ? e.message : String(e);
      log('ERROR', `Dashboard statistics failed: ${message}`);
    } finally {
      setLoadingStats(false);
    }
  }, [log]);

  useEffect(() => {
    loadStats();
    api.getManualItems().then(setManual).catch(() => undefined);
    api
      .getCachedStorage()
      .then((cached) => {
        if (cached) {
          setResult(cached);
          setResultCached(true);
          setResultAt(new Date().toISOString());
          setScanTarget(cached.root);
          setSelectedDriveRoot(cached.root);
        }
      })
      .catch(() => undefined);
  }, [loadStats, refreshKey]);

  useEffect(() => {
    if (!scanning) return;
    scanStartRef.current = Date.now();
    setElapsed(0);
    const timer = window.setInterval(() => setElapsed(Math.floor((Date.now() - scanStartRef.current) / 1000)), 500);
    return () => window.clearInterval(timer);
  }, [scanning]);

  const drives = stats?.drives ?? [];
  const drive: DriveInfo | undefined = drives.find((d) => d.root === selectedDriveRoot) ?? drives[0];

  const runScan = useCallback(
    async (root: string, minBytes: number) => {
      if (!root) return;
      setScanning(true);
      setCancelling(false);
      setScanError(null);
      setScanNote('');
      setScanTarget(root);
      log('INFO', `Storage scan started: ${root}`);
      try {
        const data = await api.scanStorage(root, minBytes, 60);
        setResult(data);
        setResultCached(false);
        setResultAt(new Date().toISOString());
        setHiddenScan(new Set());
        setVisible(DEFAULT_VISIBLE);
        if (data.cancelled) {
          log('INFO', `Storage scan cancelled: ${data.root}`);
          setScanNote(t('Scan cancelled; partial sizes retained.', 'أُلغي الفحص؛ احتُفظ بالأحجام الجزئية.'));
        } else {
          log('INFO', `Storage scan finished: ${data.root}, ${formatBytes(data.totalBytes, false)} across ${data.scannedFiles} files.`);
          setScanNote(t('Analysis complete.', 'اكتمل التحليل.'));
        }
      } catch (e) {
        const message = e instanceof Error ? e.message : String(e);
        setScanError(message);
        toast(message, 'error');
        log('ERROR', `Storage scan failed: ${message}`);
      } finally {
        setScanning(false);
        setCancelling(false);
      }
    },
    [log, toast, t],
  );

  const cancelScan = async () => {
    setCancelling(true);
    try {
      await api.cancelStorageScan();
    } catch {
      setCancelling(false);
    }
  };

  const refreshAll = async () => {
    if (scanning || refreshing) return;
    setRefreshing(true);
    try {
      await loadStats();
      const items = await api.getManualItems().catch(() => manual);
      setManual(items);
      const root = scanTarget || drive?.root || '';
      if (root) await runScan(root, minFile);
    } finally {
      setRefreshing(false);
    }
  };

  const clearCache = async () => {
    if (scanning) return;
    try {
      await api.clearDashboardCache();
      setResult(null);
      setResultCached(false);
      setScanTarget('');
      setScanNote('');
      setStats((prev) => (prev ? { ...prev, history: [] } : prev));
      setManual([]);
      toast(t('Dashboard cache cleared.', 'تم مسح ذاكرة لوحة المعلومات المؤقتة.'), 'success');
    } catch (e) {
      toast(e instanceof Error ? e.message : String(e), 'error');
    }
  };

  const changeDrive = (root: string) => {
    setSelectedDriveRoot(root);
    if (scanning) {
      api.cancelStorageScan().catch(() => undefined);
    }
    const targetDrive = drives.find((d) => d.root === root);
    if (targetDrive) {
      setResult(null);
      setResultCached(false);
      runScan(targetDrive.root, minFile);
    }
  };

  const changeMinFile = (value: number) => {
    setMinFile(value);
    setVisible(DEFAULT_VISIBLE);
    const root = result?.root || scanTarget;
    if (root && !scanning) runScan(root, value);
  };

  const addFolder = async () => {
    try {
      const chosen = await openDialog({ directory: true, multiple: false, title: t('Choose a folder to analyze', 'اختر مجلدًا لتحليله') });
      if (typeof chosen === 'string' && chosen) {
        setResult(null);
        await runScan(chosen, minFile);
      }
    } catch (e) {
      toast(e instanceof Error ? e.message : String(e), 'error');
    }
  };

  const addFiles = async () => {
    try {
      const chosen = await openDialog({ multiple: true, title: t('Choose files to add to the dashboard', 'اختر ملفات لإضافتها إلى لوحة المعلومات') });
      const paths = Array.isArray(chosen) ? chosen.filter((v): v is string => typeof v === 'string') : typeof chosen === 'string' ? [chosen] : [];
      if (paths.length === 0) return;
      const items = await api.addManualItems(paths);
      setManual(items);
      setVisible(DEFAULT_VISIBLE);
      toast(t(`${paths.length} item(s) added to the dashboard.`, `تمت إضافة ${paths.length} عنصرًا إلى لوحة المعلومات.`), 'success');
      log('INFO', `Dashboard manual items added: ${paths.length}.`);
    } catch (e) {
      toast(e instanceof Error ? e.message : String(e), 'error');
    }
  };

  const refreshManual = async (path: string) => {
    setManualBusy(path);
    try {
      setManual(await api.refreshManualItem(path));
    } catch (e) {
      toast(e instanceof Error ? e.message : String(e), 'error');
    } finally {
      setManualBusy(null);
    }
  };

  const removeManual = async (path: string) => {
    try {
      setManual(await api.removeManualItem(path));
    } catch (e) {
      toast(e instanceof Error ? e.message : String(e), 'error');
    }
  };

  const rescanHistory = async (entry: HistoryEntry) => {
    setHistoryBusy(entry.operationId);
    try {
      const history = await api.refreshHistorySizes();
      setStats((prev) => (prev ? { ...prev, history } : prev));
      const updated = history.find((h) => h.operationId === entry.operationId);
      if (updated?.sizeBytes) toast(t(`Detected size: ${formatBytes(updated.sizeBytes, ar)}`, `الحجم المكتشف: ${formatBytes(updated.sizeBytes, ar)}`), 'success');
      else toast(t('The size could not be recovered for this entry. It remains marked as Unknown.', 'تعذر استرداد الحجم لهذا السجل. سيبقى معروضًا كغير معروف.'), 'info');
    } catch (e) {
      toast(e instanceof Error ? e.message : String(e), 'error');
    } finally {
      setHistoryBusy(null);
    }
  };

  const removeHistory = async (entry: HistoryEntry) => {
    setHistoryBusy(entry.operationId);
    try {
      const history = await api.removeHistoryEntry(entry.operationId);
      setStats((prev) => (prev ? { ...prev, history } : prev));
      log('INFO', `Removed history entry: ${entry.name}`);
    } catch (e) {
      toast(e instanceof Error ? e.message : String(e), 'error');
    } finally {
      setHistoryBusy(null);
    }
  };

  const usedPercent = drive && drive.total > 0 ? (drive.used / drive.total) * 100 : 0;
  const lowSpace = drive ? drive.free / drive.total < 0.1 : false;
  const systemDrive = stats?.drives.find((d) => d.letter.toUpperCase() === (stats?.systemDrive ?? '').replace(':', '').toUpperCase()) ?? drive;

  const automaticFolders = useMemo(() => result?.folders ?? [], [result]);
  const automaticFiles = useMemo(() => result?.files ?? [], [result]);

  const isDriveRoot = (root: string) => /^[a-zA-Z]:[\\/]?$/.test(root.trim());
  const scopeText = result?.root || scanTarget
    ? isDriveRoot(result?.root || scanTarget)
      ? t(`entire drive ${result?.root || scanTarget}`, `كامل القرص ${result?.root || scanTarget}`)
      : t(`folder ${result?.root || scanTarget}`, `المجلد ${result?.root || scanTarget}`)
    : t('No scan yet', 'لم يتم الفحص بعد');

  const manualFolders: StorageItem[] = useMemo(
    () =>
      manual
        .filter((m) => m.isDir && !m.missing)
        .map((m) => ({
          path: m.path,
          name: m.name,
          bytes: m.bytes,
          files: 0,
          isDir: true,
          isProtected: false,
          manual: true,
        })),
    [manual],
  );
  const manualFiles: StorageItem[] = useMemo(
    () =>
      manual
        .filter((m) => !m.isDir && !m.missing)
        .map((m) => ({
          path: m.path,
          name: m.name,
          bytes: m.bytes,
          files: 0,
          isDir: false,
          isProtected: false,
          manual: true,
        })),
    [manual],
  );
  const manualByPath = useMemo(() => {
    const map = new Map<string, ManualItem>();
    for (const m of manual) map.set(m.path.toLowerCase(), m);
    return map;
  }, [manual]);

  const folders = useMemo(() => {
    const merged = [...automaticFolders, ...manualFolders].filter((item) => !hiddenScan.has(item.path));
    const seen = new Set<string>();
    return merged
      .filter((item) => {
        const key = item.path.toLowerCase();
        if (seen.has(key)) return false;
        seen.add(key);
        return true;
      })
      .sort((a, b) => b.bytes - a.bytes || a.name.localeCompare(b.name));
  }, [automaticFolders, manualFolders, hiddenScan]);

  const files = useMemo(() => {
    const merged = [...automaticFiles, ...manualFiles];
    const seen = new Set<string>();
    return merged
      .filter((item) => {
        const key = item.path.toLowerCase();
        if (seen.has(key)) return false;
        seen.add(key);
        return true;
      })
      .filter((item) => item.bytes >= minFile)
      .sort((a, b) => b.bytes - a.bytes || a.name.localeCompare(b.name));
  }, [automaticFiles, manualFiles, minFile]);

  const activeItems = tab === 'folders' ? folders : files;
  const maxBytes = Math.max(1, ...activeItems.slice(0, 1).map((i) => i.bytes));
  const shownItems = activeItems.slice(0, visible);
  const remaining = activeItems.length - shownItems.length;

  const openFolder = (item: StorageItem) => {
    if (item.manual) {
      api.revealPath(item.path).catch((e) => toast(String(e.message ?? e), 'error'));
      return;
    }
    navigate('files', { filesPath: item.path });
  };

  const revealItem = (path: string) => {
    api.revealPath(path).catch((e) => toast(String(e.message ?? e), 'error'));
  };

  const refreshRow = async (item: StorageItem) => {
    if (scanning) return;
    if (item.manual) {
      await refreshManual(item.path);
    } else {
      const root = result?.root;
      if (root) {
        setManual(await api.removeManualItem(item.path).catch(() => manual));
        await runScan(root, minFile);
      }
    }
  };

  const removeRow = async (item: StorageItem) => {
    if (scanning) return;
    if (item.manual) {
      await removeManual(item.path);
    } else {
      setHiddenScan((prev) => new Set(prev).add(item.path));
    }
  };

  const sourceLabel = (item: StorageItem) => {
    if (item.manual) {
      const meta = manualByPath.get(item.path.toLowerCase());
      if (meta) return t('Partial size', 'حجم جزئي');
      return t('Saved', 'محفوظ');
    }
    const root = result?.root || scanTarget;
    if (!root) return '';
    if (result?.cancelled) return t(`Partial · ${scopeText}`, `جزئي · ${scopeText}`);
    return scopeText;
  };

  // WPF builds the scan status from mixed runs; keep every number/date/size as
  // its own LTR run so Arabic never reorders "6.65 GB" into "GB 6.65".
  const showStatus = (): React.ReactNode => {
    if (scanning) {
      const secs = elapsed > 0 ? ` · ${elapsed}s` : '';
      return <>{t(`Scanning ${scopeText}…${secs}`, `جارٍ فحص ${scopeText}…${secs}`)}</>;
    }
    if (scanError) return t('Action could not finish; see Activity Log.', 'تعذر إكمال الإجراء؛ راجع سجل النشاط.');
    if (scanNote) {
      return result ? (
        <>
          {t('Updated · ', 'محدّث · ')}
          <bdi dir="ltr">{formatWpfDateTime(resultAt)}</bdi>
          {t(` · ${scopeText} · `, ` · ${scopeText} · `)}
          <bdi dir="ltr">{formatNumber(result.scannedFiles, ar)}</bdi>
          {t(' files · ', ' ملف · ')}
          <bdi dir="ltr">{formatBytes(result.totalBytes, ar)}</bdi>
          {t(' · ', ' · ')}
          <bdi dir="ltr">{formatNumber(result.scannedDirs, ar)}</bdi>
          {t(' folders', ' مجلد')}
        </>
      ) : (
        scanNote
      );
    }
    if (result) {
      return (
        <>
          {resultCached ? t('Cached · ', 'ذاكرة مؤقتة · ') : t('Updated · ', 'محدّث · ')}
          <bdi dir="ltr">{formatWpfDateTime(resultAt)}</bdi>
          {t(` · ${scopeText} · `, ` · ${scopeText} · `)}
          <bdi dir="ltr">{formatNumber(result.scannedFiles, ar)}</bdi>
          {t(' files · ', ' ملف · ')}
          <bdi dir="ltr">{formatBytes(result.totalBytes, ar)}</bdi>
          {t(' · ', ' · ')}
          <bdi dir="ltr">{formatNumber(result.scannedDirs, ar)}</bdi>
          {t(' folders', ' مجلد')}
        </>
      );
    }
    if (manual.length === 0) return t('Select a drive and scan it, or choose a folder to analyze.', 'اختر قرصًا وافحصه، أو اختر مجلدًا للتحليل.');
    return '';
  };

  return (
    <div className="page dashboard-page">
      <header className="dash-head">
        <div className="dash-head-text">
          <h1 className="page-title">{t('Dashboard', 'لوحة المعلومات')}</h1>
          <p className="dash-subtitle">{t('System overview and quick insights', 'نظرة على النظام وإحصاءات سريعة')}</p>
        </div>
        <div className="dash-head-actions">
          <button className="dash-btn" onClick={refreshAll} disabled={scanning || loadingStats || refreshing}>
            {refreshing ? t('Refreshing…', 'جارٍ التحديث…') : t('Refresh', 'تحديث')}
          </button>
          <button
            className="dash-btn"
            onClick={clearCache}
            disabled={scanning || refreshing}
            title={t(
              'Reset dashboard statistics, uninstall history, cached scans and saved scan items',
              'إعادة تعيين إحصاءات لوحة المعلومات وسجل الإزالة ونتائج الفحص المحفوظة وعناصر الفحص المضافة',
            )}
          >
            {t('Clear Cache', 'إزالة الكاش')}
          </button>
        </div>
      </header>

      <div className="dash-stats">
        <div className="dash-stat">
          <span className="dash-stat-icon"><Icon name="grid" size={28} strokeWidth={1.7} /></span>
          <div className="dash-stat-text">
            <div className="dash-stat-label">{t('Programs installed', 'البرامج المثبّتة')}</div>
            <div className="dash-stat-value">
              {stats ? <bdi dir="ltr">{formatNumber(stats.programs, ar)}</bdi> : loadingStats ? t('Loading…', 'جارٍ التحميل…') : t('Unavailable', 'غير متاح')}
            </div>
            <div className="dash-stat-detail">{t('Shared with Deep Uninstaller', 'من فحص الإزالة العميقة')}</div>
          </div>
        </div>
        <div className="dash-stat">
          <span className="dash-stat-icon"><Icon name="download" size={28} strokeWidth={1.7} /></span>
          <div className="dash-stat-text">
            <div className="dash-stat-label">{t('Space freed so far', 'المساحة المحررة حتى الآن')}</div>
            <div className="dash-stat-value">
              {stats ? <bdi dir="ltr">{formatBytes(stats.spaceFreed, ar)}</bdi> : loadingStats ? t('Loading…', 'جارٍ التحميل…') : t('Unavailable', 'غير متاح')}
            </div>
            <div className="dash-stat-detail">{t('Recorded cleanups + known uninstall sizes', 'التنظيف المسجّل وأحجام الإزالة المعروفة')}</div>
          </div>
        </div>
        <div className="dash-stat">
          <span className="dash-stat-icon"><Icon name="drive" size={28} strokeWidth={1.7} /></span>
          <div className="dash-stat-text">
            <div className="dash-stat-label">{t('Free Space', 'المساحة المتاحة')}</div>
            <div className="dash-stat-value">
              {systemDrive ? <bdi dir="ltr">{formatBytes(systemDrive.free, ar)}</bdi> : t('Unavailable', 'غير متاح')}
            </div>
            <div className="dash-stat-detail">
              {systemDrive ? t(`${systemDrive.letter}: · ${Math.round((systemDrive.used / Math.max(1, systemDrive.total)) * 100)}% used`, `${systemDrive.letter}: · ${Math.round((systemDrive.used / Math.max(1, systemDrive.total)) * 100)}% مستخدم`) : t('Drive unavailable', 'القرص غير متاح')}
            </div>
          </div>
        </div>
      </div>

      <div className="dash-grid">
        <section className="dash-card dash-storage">
          <div className="dash-storage-head">
            <label className="dash-drive-select" dir="ltr">
              <select
                value={drive?.root ?? ''}
                onChange={(e) => changeDrive(e.target.value)}
                disabled={scanning || drives.length === 0}
                aria-label={t('Choose a drive', 'اختر قرصًا')}
              >
                {drives.map((d) => (
                  <option key={d.root} value={d.root}>{d.letter}: {d.label}</option>
                ))}
              </select>
              <Icon name="chevronDown" size={13} strokeWidth={1.8} />
            </label>
            <div className="dash-section-title">
              <span>{t('Storage Overview', 'نظرة على التخزين')}</span>
              <Icon name="drive" size={17} strokeWidth={1.7} />
            </div>
          </div>

          {drive ? (
            <div className="dash-storage-body">
              <div className="dash-ring-wrap">
                <Ring percent={usedPercent} size={146} stroke={13} />
                <div className="dash-ring-text">
                  <strong>{Math.round(usedPercent)}%</strong>
                  <span>{t('used', 'مستخدم')}</span>
                </div>
              </div>
              <div className="dash-storage-info">
                <div className="dash-drive-title"><bdi dir="ltr">{drive.letter}:</bdi></div>
                <div className="dash-drive-summary">
                  {ar ? (
                    <>
                      <bdi dir="ltr">{formatBytes(drive.used, ar)}</bdi> مستخدم من <bdi dir="ltr">{formatBytes(drive.total, ar)}</bdi>
                    </>
                  ) : (
                    <>
                      <bdi dir="ltr">{formatBytes(drive.used, ar)}</bdi> of <bdi dir="ltr">{formatBytes(drive.total, ar)}</bdi> used
                    </>
                  )}
                </div>
                <div className="dash-usage-bar"><span style={{ width: `${Math.min(100, Math.max(0, usedPercent))}%` }} /></div>
                <div className="dash-drive-detail">
                  {ar ? (
                    <>المتاح: <bdi dir="ltr">{formatBytes(drive.free, ar)}</bdi></>
                  ) : (
                    <>Available: <bdi dir="ltr">{formatBytes(drive.free, ar)}</bdi></>
                  )}
                </div>
                {lowSpace ? (
                  <div className="dash-storage-warning">
                    <span>{t('Storage is nearly full. Free up temporary files.', 'مساحة التخزين قاربت الامتلاء. يمكنك تنظيف الملفات المؤقتة.')}</span>
                    <button className="dash-btn" onClick={() => navigate('cleaner')}>{t('Open Quick Cleaner', 'فتح التنظيف السريع')}</button>
                  </div>
                ) : null}
              </div>
            </div>
          ) : (
            <div className="dash-storage-body dash-storage-empty">
              <span>{t('Drive unavailable', 'القرص غير متاح')}</span>
            </div>
          )}

          <div className="dash-totals">
            <div className="dash-total">
              <span>{t('Used', 'مستخدم')}</span>
              <strong><bdi dir="ltr">{drive ? formatBytes(drive.used, ar) : '-'}</bdi></strong>
            </div>
            <div className="dash-total-sep" />
            <div className="dash-total">
              <span>{t('Available', 'متاح')}</span>
              <strong><bdi dir="ltr">{drive ? formatBytes(drive.free, ar) : '-'}</bdi></strong>
            </div>
            <div className="dash-total-sep" />
            <div className="dash-total">
              <span>{t('Total', 'الإجمالي')}</span>
              <strong><bdi dir="ltr">{drive ? formatBytes(drive.total, ar) : '-'}</bdi></strong>
            </div>
          </div>

          <div className="dash-divider" />
          <div className="dash-recent-title">{t('Recent Uninstalls', 'آخر عمليات الإزالة')}</div>
          <div className="dash-recent-list">
            {!stats ? (
              <div className="dash-recent-empty">{t('Loading…', 'جارٍ التحميل…')}</div>
            ) : stats.history.length === 0 ? (
              <div className="dash-recent-empty">
                <span>{t('Your completed uninstalls will appear here.', 'ستظهر عمليات الإزالة المكتملة هنا.')}</span>
                <button className="dash-btn" onClick={() => navigate('uninstall')}>
                  {t('Browse installed programs', 'استعراض البرامج المثبّتة')}
                </button>
              </div>
            ) : (
              <ul className="dash-recent-ul">
                {stats.history.slice(0, 8).map((entry) => {
                  const date = formatWpfDateTime(entry.removedAt);
                  const subtitle = entry.source ? `${entry.source} · ${date}` : date;
                  return (
                    <li key={entry.operationId} className="dash-recent-row">
                      <HistoryIcon entry={entry} />
                      <div className="dash-recent-info">
                        <strong title={entry.name}>{entry.name}</strong>
                        <span>{subtitle}</span>
                      </div>
                      {entry.sizeBytes === null ? (
                        <button
                          className="dash-row-icon-btn"
                          onClick={() => rescanHistory(entry)}
                          disabled={historyBusy === entry.operationId}
                          title={t('Rescan item', 'أعد فحص العنصر')}
                        >
                          <Icon name="refresh" size={13} />
                        </button>
                      ) : null}
                      <span className={`dash-recent-size ${entry.sizeBytes ? '' : 'unknown'}`}>
                        {entry.sizeBytes ? <bdi dir="ltr">{formatBytes(entry.sizeBytes, ar)}</bdi> : t('Unknown', 'غير معروف')}
                      </span>
                      <button
                        className="dash-row-icon-btn"
                        onClick={() => removeHistory(entry)}
                        disabled={historyBusy === entry.operationId}
                        title={t('Remove from this list only', 'أزل من القائمة فقط')}
                      >
                        <Icon name="close" size={13} />
                      </button>
                    </li>
                  );
                })}
              </ul>
            )}
          </div>
        </section>

        <section className="dash-card dash-largest">
          <div className="dash-largest-head">
            <div className="dash-largest-title">
              <strong>{t('Largest Folders & Files', 'أكبر المجلدات والملفات')}</strong>
              <span title={scanTarget || result?.root || ''}>{scopeText}</span>
            </div>
            <div className="dash-largest-actions">
              {scanning ? (
                <button className="dash-btn dash-btn-danger" onClick={cancelScan} disabled={cancelling}>
                  {cancelling ? t('Cancelling…', 'جارٍ الإلغاء…') : t('Cancel scan', 'إلغاء الفحص')}
                </button>
              ) : null}
              <button
                className="dash-btn"
                onClick={addFolder}
                disabled={scanning}
                title={t('Scan an entire folder', 'فحص مجلد كامل')}
              >
                {t('Choose Folder', 'اختيار مجلد')}
              </button>
              <button className="dash-btn" onClick={addFiles} disabled={scanning}>
                {t('Add File', 'إضافة ملف')}
              </button>
            </div>
          </div>

          <div className="dash-tabs-row">
            <div className="dash-tabs">
              <button className={`dash-tab ${tab === 'folders' ? 'active' : ''}`} onClick={() => { setTab('folders'); setVisible(DEFAULT_VISIBLE); }}>
                {t('Largest Folders', 'أكبر المجلدات')}
              </button>
              <button className={`dash-tab ${tab === 'files' ? 'active' : ''}`} onClick={() => { setTab('files'); setVisible(DEFAULT_VISIBLE); }}>
                {t('Largest Files', 'أكبر الملفات')}
              </button>
            </div>
            {tab === 'files' ? (
              <label className="dash-size-filter" title={t('Only list files at or above this size', 'اعرض فقط الملفات بهذا الحجم أو أكبر')}>
                <select value={minFile} onChange={(e) => changeMinFile(Number(e.target.value))} disabled={scanning} aria-label={t('Only list files at or above this size', 'اعرض فقط الملفات بهذا الحجم أو أكبر')}>
                  {FILE_FILTERS.map((item) => (
                    <option key={item.value} value={item.value}>{t(item.en, item.ar)}</option>
                  ))}
                </select>
                <Icon name="chevronDown" size={12} strokeWidth={1.8} />
              </label>
            ) : null}
          </div>

          <div className="dash-largest-list">
            {scanning && !result ? (
              <div className="dash-list-empty">
                {t(`Scanning ${scopeText}…`, `جارٍ فحص ${scopeText}…`)}
                <span>{t('Large drives can take a minute or two. You can cancel at any time.', 'قد تستغرق الأقراص الكبيرة دقيقة أو دقيقتين. يمكنك الإلغاء في أي وقت.')}</span>
              </div>
            ) : shownItems.length > 0 ? (
              shownItems.map((item) => {
                const pct = Math.max(2, Math.min(100, (item.bytes / maxBytes) * 100));
                const busy = manualBusy === item.path;
                return (
                  <div
                    key={item.path}
                    className="dash-row"
                    title={item.path}
                    onClick={() => (item.isDir ? openFolder(item) : revealItem(item.path))}
                  >
                    <span className="dash-row-icon">
                      <Icon name={item.isDir ? 'folder' : 'file'} size={18} strokeWidth={1.7} />
                    </span>
                    <div className="dash-row-main">
                      <strong>{item.name}</strong>
                      <span className="dash-row-path" dir="ltr">{item.path}</span>
                      <span className="dash-row-source">{sourceLabel(item)}</span>
                      <div className="dash-row-bar"><span style={{ width: `${pct}%` }} /></div>
                    </div>
                    <span className="dash-row-size" dir="ltr">{formatBytes(item.bytes, ar)}</span>
                    <div className="dash-row-actions">
                      <button
                        className="dash-row-icon-btn"
                        onClick={(e) => { e.stopPropagation(); refreshRow(item); }}
                        disabled={scanning || busy}
                        title={t('Rescan item', 'أعد فحص العنصر')}
                      >
                        <Icon name="refresh" size={13} />
                      </button>
                      <button
                        className="dash-row-icon-btn"
                        onClick={(e) => { e.stopPropagation(); removeRow(item); }}
                        disabled={scanning}
                        title={t('Remove from this list only', 'أزل من القائمة فقط')}
                      >
                        <Icon name="close" size={13} />
                      </button>
                    </div>
                  </div>
                );
              })
            ) : result ? (
              <div className="dash-list-empty">
                {tab === 'files' && minFile > 0
                  ? t('No files match this size filter.', 'لا توجد ملفات تطابق عامل تصفية الحجم.')
                  : t('Nothing to show for this scan yet.', 'لا يوجد ما يُعرض من هذا الفحص بعد.')}
                {tab === 'files' ? (
                  <span>{t('Choose a smaller minimum file size above to see more results.', 'اختر حدًا أدنى أصغر لحجم الملف في الأعلى لرؤية المزيد من النتائج.')}</span>
                ) : null}
              </div>
            ) : (
              <div className="dash-list-empty">
                {t('No scan yet', 'لم يتم الفحص بعد')}
                <span>{t('Choose a folder or add files to see what takes up the most space.', 'اختر مجلدًا أو أضف ملفات لمعرفة ما يستهلك أكبر مساحة.')}</span>
              </div>
            )}
          </div>

          <div className="dash-largest-foot">
            {remaining > 0 && !scanning ? (
              <button className="dash-btn dash-showmore" onClick={() => setVisible((v) => v + PAGE_SIZE)}>
                {t(`Show more (${formatNumber(remaining, ar)} remaining)`, `عرض المزيد (${formatNumber(remaining, ar)} متبقٍ)`)}
              </button>
            ) : null}
            <div className="dash-scan-status" dir="auto">{showStatus()}</div>
          </div>
        </section>
      </div>
    </div>
  );
}
