import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { listen } from '@tauri-apps/api/event';
import { open as openDialog } from '@tauri-apps/plugin-dialog';
import { api } from '../api';
import { useApp } from '../context';
import { formatBytes, formatDuration, formatModified, formatNumber } from '../format';
import { Icon } from '../icons';
import { EmptyState, Modal, Spinner } from '../ui';
import type { DuplicateGroup, DuplicateScanResult } from '../types';

interface Props {
  initialRoot?: string;
  onBack: () => void;
}

const MIN_SIZES = [
  { value: 0, en: 'Any size', ar: 'أي حجم' },
  { value: 1024 * 1024, en: 'At least 1 MB', ar: '1 م.ب على الأقل' },
  { value: 10 * 1024 * 1024, en: 'At least 10 MB', ar: '10 م.ب على الأقل' },
  { value: 50 * 1024 * 1024, en: 'At least 50 MB', ar: '50 م.ب على الأقل' },
  { value: 100 * 1024 * 1024, en: 'At least 100 MB', ar: '100 م.ب على الأقل' },
  { value: 500 * 1024 * 1024, en: 'At least 500 MB', ar: '500 م.ب على الأقل' },
  { value: 1024 * 1024 * 1024, en: 'At least 1 GB', ar: '1 غ.ب على الأقل' },
];

export default function Duplicates({ initialRoot, onBack }: Props) {
  const { t, ar, log, toast, openModal } = useApp();
  const [root, setRoot] = useState(initialRoot ?? '');
  const [minSize, setMinSize] = useState(0);
  const [scanning, setScanning] = useState(false);
  const [cancelling, setCancelling] = useState(false);
  const [result, setResult] = useState<DuplicateScanResult | null>(null);
  const [groups, setGroups] = useState<DuplicateGroup[]>([]);
  const [progress, setProgress] = useState({ scanned: 0, hashed: 0, groups: 0 });
  const [expanded, setExpanded] = useState<Set<string>>(new Set());
  const [checked, setChecked] = useState<Set<string>>(new Set());
  const [search, setSearch] = useState('');
  const [sort, setSort] = useState<'wasted' | 'size' | 'name'>('wasted');
  const [cleanBusy, setCleanBusy] = useState(false);
  const [confirmPermanent, setConfirmPermanent] = useState(false);
  const [cleanupNote, setCleanupNote] = useState<string | null>(null);
  const progressRef = useRef({ scanned: 0, hashed: 0, groups: 0 });

  useEffect(() => {
    if (initialRoot) setRoot(initialRoot);
  }, [initialRoot]);

  useEffect(() => {
    let unlisten: (() => void) | null = null;
    listen<{ scanned?: number; hashed?: number; groups?: number }>('dup-progress', (event) => {
      const payload = event.payload;
      if (typeof payload.scanned === 'number') {
        progressRef.current = {
          scanned: payload.scanned ?? 0,
          hashed: payload.hashed ?? 0,
          groups: payload.groups ?? 0,
        };
        setProgress(progressRef.current);
      }
    })
      .then((fn) => {
        unlisten = fn;
      })
      .catch(() => undefined);
    return () => {
      unlisten?.();
    };
  }, []);

  const selectedFiles = useMemo(() => {
    const out: { path: string; size: number; groupId: string }[] = [];
    for (const group of groups) {
      for (const file of group.files) {
        if (checked.has(file.path)) out.push({ path: file.path, size: file.size, groupId: group.id });
      }
    }
    return out;
  }, [groups, checked]);

  const selectedBytes = useMemo(() => selectedFiles.reduce((sum, f) => sum + f.size, 0), [selectedFiles]);

  const liveSummary = useMemo(() => {
    const totalGroups = groups.length;
    const copies = groups.reduce((sum, g) => sum + Math.max(0, g.files.length - 1), 0);
    const wasted = groups.reduce((sum, g) => sum + g.size * Math.max(0, g.files.length - 1), 0);
    return { totalGroups, copies, wasted };
  }, [groups]);

  const visibleGroups = useMemo(() => {
    const q = search.trim().toLowerCase();
    let list = groups.map((g) => {
      if (!q) return g;
      const files = g.files.filter((f) => f.name.toLowerCase().includes(q) || f.dir.toLowerCase().includes(q));
      return files.length ? { ...g, files } : null;
    }).filter((g): g is DuplicateGroup => Boolean(g));
    list = [...list];
    if (sort === 'size') list.sort((a, b) => b.size - a.size);
    else if (sort === 'name') list.sort((a, b) => (a.files[0]?.name ?? '').localeCompare(b.files[0]?.name ?? ''));
    else list.sort((a, b) => b.wastedBytes - a.wastedBytes);
    return list;
  }, [groups, search, sort]);

  const browse = async () => {
    try {
      const selected = await openDialog({ directory: true, multiple: false, title: t('Choose a folder to scan for duplicates', 'اختر مجلدًا لفحص الملفات المكررة') });
      if (typeof selected === 'string' && selected) setRoot(selected);
    } catch (e) {
      toast(e instanceof Error ? e.message : String(e), 'error');
    }
  };

  const scan = async () => {
    const target = root.trim();
    if (!target) {
      toast(t('Choose a folder to scan first.', 'اختر مجلدًا لفحصه أولًا.'), 'info');
      return;
    }
    setScanning(true);
    setCancelling(false);
    setResult(null);
    setGroups([]);
    setChecked(new Set());
    setExpanded(new Set());
    setCleanupNote(null);
    progressRef.current = { scanned: 0, hashed: 0, groups: 0 };
    setProgress(progressRef.current);
    log('INFO', `Duplicate scan started: ${target}`);
    try {
      const data = await api.scanDuplicates(target, minSize);
      setResult(data);
      setGroups(data.groups);
      setRoot(data.root);
      setExpanded(new Set(data.groups.slice(0, 1).map((g) => g.id)));
      if (data.cancelled) {
        log('INFO', `Duplicate scan cancelled after ${data.scannedFiles} files.`);
        toast(t('Scan cancelled; partial results are shown.', 'أُلغي الفحص؛ تُعرض النتائج الجزئية.'), 'info');
      } else {
        log('INFO', `Duplicate scan finished: ${data.totalGroups} groups, ${formatBytes(data.wastedBytes, false)} reclaimable.`);
      }
    } catch (e) {
      const message = e instanceof Error ? e.message : String(e);
      log('ERROR', `Duplicate scan failed: ${message}`);
      toast(message, 'error');
    } finally {
      setScanning(false);
      setCancelling(false);
    }
  };

  const cancelScan = async () => {
    setCancelling(true);
    try {
      await api.cancelDuplicateScan();
    } catch {
      setCancelling(false);
    }
  };

  const toggleGroup = (id: string) => {
    const next = new Set(expanded);
    if (next.has(id)) next.delete(id);
    else next.add(id);
    setExpanded(next);
  };

  const toggleFile = (groupId: string, path: string) => {
    const group = groups.find((g) => g.id === groupId);
    if (!group) return;
    const next = new Set(checked);
    if (next.has(path)) {
      next.delete(path);
    } else {
      // Never allow every copy in a group to be selected — at least one must remain.
      const others = group.files.filter((f) => f.path !== path);
      const allOthersSelected = others.every((f) => next.has(f.path));
      if (allOthersSelected) {
        toast(t('At least one copy in each group must be kept.', 'يجب الإبقاء على نسخة واحدة على الأقل في كل مجموعة.'), 'info');
        return;
      }
      next.add(path);
    }
    setChecked(next);
  };

  const keepCopy = (groupId: string, path: string) => {
    const group = groups.find((g) => g.id === groupId);
    if (!group) return;
    const next = new Set(checked);
    for (const file of group.files) {
      if (file.path === path) next.delete(file.path);
      else next.add(file.path);
    }
    setChecked(next);
  };

  const toggleGroupAll = (group: DuplicateGroup) => {
    const next = new Set(checked);
    const selectedInGroup = group.files.filter((f) => next.has(f.path));
    if (selectedInGroup.length > 0) {
      group.files.forEach((f) => next.delete(f.path));
    } else {
      // select every copy except the first one
      group.files.slice(1).forEach((f) => next.add(f.path));
    }
    setChecked(next);
  };

  const clearSelection = () => setChecked(new Set());

  const selectVisibleCopies = useCallback(() => {
    const next = new Set(checked);
    for (const group of visibleGroups) {
      if (group.files.length < 2) continue;
      const anySelected = group.files.some((f) => next.has(f.path));
      if (anySelected) continue;
      group.files.slice(1).forEach((f) => next.add(f.path));
    }
    setChecked(next);
  }, [checked, visibleGroups]);

  const unselectVisibleCopies = () => {
    const next = new Set(checked);
    for (const group of visibleGroups) group.files.forEach((f) => next.delete(f.path));
    setChecked(next);
  };

  useEffect(() => {
    const handler = (event: KeyboardEvent) => {
      if (scanning || cleanBusy) return;
      const tag = (event.target as HTMLElement | null)?.tagName;
      if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') return;
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'a') {
        event.preventDefault();
        selectVisibleCopies();
      } else if (event.key === 'Escape') {
        clearSelection();
      }
    };
    window.addEventListener('keydown', handler);
    return () => window.removeEventListener('keydown', handler);
  }, [scanning, cleanBusy, selectVisibleCopies]);

  const applySmart = (value: string) => {
    if (!value) return;
    if (value === 'clear') {
      clearSelection();
      return;
    }
    const next = new Set<string>();
    for (const group of groups) {
      if (group.files.length < 2) continue;
      let keeper = group.files[0];
      if (value === 'newest') {
        keeper = [...group.files].sort((a, b) => (b.modified ?? 0) - (a.modified ?? 0))[0];
      } else if (value === 'oldest') {
        keeper = [...group.files].sort((a, b) => (a.modified ?? Number.MAX_SAFE_INTEGER) - (b.modified ?? Number.MAX_SAFE_INTEGER))[0];
      }
      for (const file of group.files) {
        if (file.path !== keeper.path) next.add(file.path);
      }
    }
    setChecked(next);
  };

  const copyPath = async (path: string) => {
    try {
      await navigator.clipboard.writeText(path);
      toast(t('Path copied', 'تم نسخ المسار'), 'success');
    } catch {
      toast(t('Could not copy the path.', 'تعذر نسخ المسار.'), 'error');
    }
  };

  const cleanup = async (permanent: boolean) => {
    setConfirmPermanent(false);
    if (selectedFiles.length === 0) return;
    setCleanBusy(true);
    const paths = selectedFiles.map((f) => f.path);
    try {
      const outcome = await api.cleanDuplicates(paths, permanent);
      const ok = outcome.items.filter((r) => r.success);
      const failed = outcome.items.filter((r) => !r.success);
      const removedSet = new Set(ok.map((r) => r.path.toLowerCase()));
      const nextGroups: DuplicateGroup[] = [];
      for (const group of groups) {
        const files = group.files.filter((f) => !removedSet.has(f.path.toLowerCase()));
        if (files.length >= 2) {
          nextGroups.push({ ...group, files, wastedBytes: group.size * (files.length - 1) });
        }
      }
      setGroups(nextGroups);
      const nextChecked = new Set<string>();
      for (const p of checked) if (!removedSet.has(p.toLowerCase())) nextChecked.add(p);
      setChecked(nextChecked);
      const okBytes = ok.reduce((sum, r) => sum + r.freedBytes, 0);
      if (ok.length > 0) {
        const note = permanent
          ? t(`${formatNumber(ok.length, ar)} duplicate file(s) permanently deleted · ${formatBytes(okBytes, ar)} reclaimed.`, `تم حذف ${formatNumber(ok.length, ar)} ملفًا مكررًا نهائيًا · تحرير ${formatBytes(okBytes, ar)}.`)
          : t(`${formatNumber(ok.length, ar)} duplicate file(s) moved to the Recycle Bin · ${formatBytes(okBytes, ar)}.`, `نُقل ${formatNumber(ok.length, ar)} ملفًا مكررًا إلى سلة المحذوفات · ${formatBytes(okBytes, ar)}.`);
        setCleanupNote(note);
        toast(note, 'success');
        log(failed.length > 0 ? 'WARNING' : 'SUCCESS', `Duplicate cleanup: ${ok.length} removed, ${failed.length} failed.`);
      }
      if (failed.length > 0) {
        toast(t(`${failed.length} file(s) could not be removed: ${failed[0].error ?? ''}`, `تعذرت إزالة ${failed.length} ملفًا: ${failed[0].error ?? ''}`), 'error');
        failed.forEach((f) => log('WARNING', `Duplicate cleanup failed: ${f.path} — ${f.error ?? ''}`));
      }
    } catch (e) {
      const message = e instanceof Error ? e.message : String(e);
      toast(message, 'error');
      log('ERROR', `Duplicate cleanup failed: ${message}`);
    } finally {
      setCleanBusy(false);
    }
  };

  const stat = (value: string, label: string, icon: 'grid' | 'copy' | 'database' | 'folder') => (
    <div className="dup-stat card">
      <span className="dup-stat-icon"><Icon name={icon === 'copy' ? 'document' : icon} size={18} /></span>
      <div>
        <strong>{value}</strong>
        <span>{label}</span>
      </div>
    </div>
  );

  return (
    <div className="duplicates-view">
      <div className="dup-head">
        <button className="btn btn-secondary btn-sm" onClick={onBack}>
          <Icon name={ar ? 'arrowRight' : 'arrowLeft'} size={15} />
          <span>{t('Return to File Browser', 'العودة إلى متصفح الملفات')}</span>
        </button>
        <div className="dup-head-titles">
          <h2>{t('Find Duplicate Files', 'البحث عن الملفات المكررة')}</h2>
          <p>{t('Scans a folder, groups files by exact size, then verifies identical contents with SHA-256 before showing them.', 'يفحص مجلدًا ويجمع الملفات حسب الحجم الدقيق، ثم يتحقق من تطابق المحتوى عبر SHA-256 قبل عرضها.')}</p>
        </div>
      </div>

      <div className="card dup-scan-card">
        <div className="dup-path-row">
          <div className="search-field grow">
            <Icon name="folderOpen" size={17} />
            <input
              value={root}
              onChange={(e) => setRoot(e.target.value)}
              placeholder={t('Folder to scan, for example C:\\Users\\You\\Downloads', 'المجلد المطلوب فحصه، مثال: C:\\Users\\You\\Downloads')}
              dir="ltr"
              aria-label={t('Folder to scan', 'المجلد المراد فحصه')}
            />
          </div>
          <button className="btn btn-secondary" onClick={browse} disabled={scanning}>
            <Icon name="folder" size={16} /><span>{t('Browse…', 'تصفّح…')}</span>
          </button>
          {scanning ? (
            <button className="btn btn-danger" onClick={cancelScan} disabled={cancelling}>
              {cancelling ? <Spinner size={15} /> : <Icon name="close" size={15} />}
              <span>{cancelling ? t('Cancelling…', 'جارٍ الإلغاء…') : t('Cancel scan', 'إلغاء الفحص')}</span>
            </button>
          ) : (
            <button className="btn btn-primary" onClick={scan}>
              <Icon name="search" size={16} /><span>{t('Scan for duplicates', 'افحص المكرر')}</span>
            </button>
          )}
        </div>
        <div className="dup-filters">
          <label className="inline-field">
            <span>{t('Minimum file size', 'أصغر حجم للملف')}</span>
            <select value={minSize} onChange={(e) => setMinSize(Number(e.target.value))} disabled={scanning}>
              {MIN_SIZES.map((item) => <option key={item.value} value={item.value}>{t(item.en, item.ar)}</option>)}
            </select>
          </label>
          <div className="dup-status-line">
            {scanning ? (
              <>
                <Spinner size={15} />
                <span>{t(`Scanning… ${formatNumber(progress.scanned, ar)} files examined, ${formatNumber(progress.hashed, ar)} hashed`, `جارٍ الفحص… تم فحص ${formatNumber(progress.scanned, ar)} ملفًا وتشفير ${formatNumber(progress.hashed, ar)}`)}</span>
              </>
            ) : result ? (
              <>
                <Icon name="check" size={15} />
                <span>
                  {result.cancelled ? t('Scan cancelled; partial results may be shown.', 'أُلغي الفحص؛ قد تظهر نتائج جزئية.') : t('Scan finished in', 'اكتمل الفحص في')} {formatDuration(result.durationMs, ar)} · {t(`${formatNumber(result.scannedFiles, ar)} files scanned, ${formatNumber(result.hashedFiles, ar)} hashed`, `${formatNumber(result.scannedFiles, ar)} ملفًا مفحوصًا، ${formatNumber(result.hashedFiles, ar)} مشفّرًا`)}
                  {result.errors > 0 ? ` · ${t(`${formatNumber(result.errors, ar)} inaccessible`, `${formatNumber(result.errors, ar)} تعذر الوصول إليها`)}` : ''}
                </span>
              </>
            ) : (
              <>
                <Icon name="shield" size={15} />
                <span>{t('Nothing is deleted during the scan. You choose every copy before cleanup.', 'لا يُحذف أي شيء أثناء الفحص. أنت تختار كل نسخة قبل التنظيف.')}</span>
              </>
            )}
          </div>
        </div>
        {scanning ? (
          <div className="dup-progress"><div className="progress-track"><div className="progress-fill indeterminate" /></div></div>
        ) : null}
      </div>

      {result ? (
        <>
          <div className="dup-stats-grid">
            {stat(formatNumber(liveSummary.totalGroups, ar), t('Duplicate groups', 'المجموعات المكررة'), 'grid')}
            {stat(formatNumber(liveSummary.copies, ar), t('Extra copies', 'النسخ الزائدة'), 'copy')}
            {stat(formatBytes(liveSummary.wasted, ar), t('Recoverable space', 'المساحة الممكن استعادتها'), 'database')}
            {stat(formatNumber(result.scannedFiles, ar), t('Files scanned', 'ملفات مفحوصة'), 'folder')}
          </div>

          {groups.length === 0 ? (
            <div className="card">
              <EmptyState
                icon="check"
                tone="success"
                title={t('No duplicate files found', 'لم يتم العثور على ملفات مكررة')}
                text={t('Every file in this scope is unique, or all duplicates were already removed.', 'كل ملف في هذا النطاق فريد، أو تمت إزالة جميع الملفات المكررة بالفعل.')}
              />
            </div>
          ) : (
            <>
              <div className="card dup-results-card">
                <div className="dup-results-toolbar">
                  <div className="search-field">
                    <Icon name="search" size={16} />
                    <input value={search} onChange={(e) => setSearch(e.target.value)} placeholder={t('Filter results by name or folder…', 'تصفية النتائج بالاسم أو المجلد…')} />
                  </div>
                  <div className="select-wrap">
                    <Icon name="sort" size={15} />
                    <select value={sort} onChange={(e) => setSort(e.target.value as 'wasted' | 'size' | 'name')} aria-label={t('Sort duplicate groups', 'ترتيب المجموعات المكررة')}>
                      <option value="wasted">{t('Largest waste first', 'الأكبر هدرًا أولًا')}</option>
                      <option value="size">{t('Largest First', 'الأكبر حجمًا أولًا')}</option>
                      <option value="name">{t('File name (A–Z)', 'اسم الملف (أ–ي)')}</option>
                    </select>
                  </div>
                  <div className="select-wrap">
                    <Icon name="wand" size={15} />
                    <select value="" onChange={(e) => { applySmart(e.target.value); e.currentTarget.value = ''; }} aria-label={t('Smart select ▾', 'التحديد الذكي ▾')}>
                      <option value="">{t('Smart select ▾', 'التحديد الذكي ▾')}</option>
                      <option value="all">{t('Select all extra copies (keep first)', 'تحديد كل النسخ الإضافية (إبقاء الأولى)')}</option>
                      <option value="newest">{t('Keep newest copy in each group', 'إبقاء أحدث نسخة في كل مجموعة')}</option>
                      <option value="oldest">{t('Keep oldest copy in each group', 'إبقاء أقدم نسخة في كل مجموعة')}</option>
                      <option value="clear">{t('Clear selection', 'ألغ التحديد')}</option>
                    </select>
                  </div>
                  <span className="dup-selection-tip">{t('Shortcuts: Ctrl+A select copies · Esc clear', 'اختصارات: Ctrl+A لتحديد النسخ · Esc للمسح')}</span>
                </div>

                {cleanupNote ? (
                  <div className="dup-cleanup-note"><Icon name="check" size={16} /><span>{cleanupNote}</span></div>
                ) : null}

                <div className="dup-groups">
                  {visibleGroups.map((group) => {
                    const isOpen = expanded.has(group.id);
                    const selectedInGroup = group.files.filter((f) => checked.has(f.path));
                    const keeper = group.files.find((f) => !checked.has(f.path));
                    const allGroupChecked = selectedInGroup.length === group.files.length - 1 && selectedInGroup.length > 0;
                    return (
                      <div key={group.id} className={`dup-group ${isOpen ? 'open' : ''}`}>
                        <div className="dup-group-head">
                          <button
                            className={`dup-check ${allGroupChecked ? 'checked' : selectedInGroup.length > 0 ? 'partial' : ''}`}
                            onClick={() => toggleGroupAll(group)}
                            aria-label={t('Select extra copies in this group', 'تحديد النسخ الإضافية في هذه المجموعة')}
                            title={t('Select all extra copies in this group', 'تحديد كل النسخ الإضافية في هذه المجموعة')}
                          >
                            {allGroupChecked ? <Icon name="check" size={13} /> : selectedInGroup.length > 0 ? <span /> : null}
                          </button>
                          <button className="dup-group-toggle" onClick={() => toggleGroup(group.id)}>
                            <span className="dup-group-icon"><Icon name="document" size={19} /></span>
                            <span className="dup-group-title">
                              <strong title={group.files[0]?.name}>{group.files[0]?.name ?? t('Duplicate files', 'ملفات مكررة')}</strong>
                              <span>
                                {t(`${group.files.length} copies · ${formatBytes(group.size, ar)} each · ${formatBytes(group.wastedBytes, ar)} reclaimable`, `${group.files.length} نسخ · ${formatBytes(group.size, ar)} لكل نسخة · ${formatBytes(group.wastedBytes, ar)} قابلة للاستعادة`)}
                              </span>
                            </span>
                            {selectedInGroup.length > 0 ? <span className="badge badge-accent">{t(`${selectedInGroup.length} selected`, `تم تحديد ${selectedInGroup.length}`)}</span> : null}
                            <span className="dup-chevron"><Icon name={isOpen ? 'chevronUp' : 'chevronDown'} size={17} /></span>
                          </button>
                          <button className="btn btn-ghost btn-sm" onClick={() => copyPath(group.files[0]?.dir ?? '')} title={t('Copy folder path', 'نسخ مسار المجلد')}>
                            <Icon name="copy" size={15} />
                          </button>
                        </div>
                        {isOpen ? (
                          <ul className="dup-files">
                            {group.files.map((file) => {
                              const isChecked = checked.has(file.path);
                              const isKeeper = keeper && keeper.path === file.path;
                              return (
                                <li key={file.path} className={`${isChecked ? 'selected' : ''} ${isKeeper ? 'keeper' : ''}`}>
                                  <label className="dup-file-label">
                                    <input type="checkbox" checked={isChecked} onChange={() => toggleFile(group.id, file.path)} />
                                    <span className="checkbox-box"><Icon name="check" size={12} /></span>
                                    <span className="dup-file-main">
                                      <span className="dup-file-name">
                                        {file.name}
                                        {isKeeper ? <span className="badge badge-keep">{t('Kept copy', 'نسخة محفوظة')}</span> : null}
                                      </span>
                                      <span className="mono dup-file-dir" dir="ltr">{file.dir}</span>
                                    </span>
                                    <span className="dup-file-meta">
                                      <strong>{formatBytes(file.size, ar)}</strong>
                                      <span>{formatModified(file.modified, ar)}</span>
                                    </span>
                                  </label>
                                  <div className="dup-file-actions">
                                    <button className="btn btn-ghost btn-sm" onClick={() => keepCopy(group.id, file.path)} title={t('Keep this copy and select the others', 'إبقاء هذه النسخة وتحديد الباقي')}>
                                      <Icon name="shield" size={14} /><span>{t('Keep this copy', 'أبقِ هذه النسخة')}</span>
                                    </button>
                                    <button className="icon-btn tiny" onClick={() => copyPath(file.path)} title={t('Copy full path', 'نسخ المسار الكامل')}>
                                      <Icon name="copy" size={14} />
                                    </button>
                                  </div>
                                </li>
                              );
                            })}
                          </ul>
                        ) : null}
                      </div>
                    );
                  })}
                  {visibleGroups.length === 0 ? (
                    <div className="dup-no-results"><Icon name="search" size={18} /><span>{t('No groups match this filter.', 'لا توجد مجموعات تطابق هذا التصفية.')}</span></div>
                  ) : null}
                </div>
              </div>

              <div className="card dup-selection-bar">
                <div className="dup-selection-info">
                  <Icon name="sparkles" size={18} />
                  <div>
                    <strong>{selectedFiles.length > 0 ? t(`${formatNumber(selectedFiles.length, ar)} copies selected`, `تم تحديد ${formatNumber(selectedFiles.length, ar)} نسخة`) : t('No copies selected yet', 'لم تُحدد أي نسخ بعد')}</strong>
                    <span>{selectedFiles.length > 0 ? t(`${formatBytes(selectedBytes, ar)} will be removed. At least one copy in each group is always kept.`, `ستتم إزالة ${formatBytes(selectedBytes, ar)}. تُبقى نسخة واحدة على الأقل في كل مجموعة دائمًا.`) : t('Use the checkboxes or Smart select to choose the copies you want to remove.', 'استخدم مربعات التحديد أو التحديد الذكي لاختيار النسخ التي تريد إزالتها.')}</span>
                  </div>
                </div>
                <div className="dup-selection-actions">
                  <button className="btn btn-ghost btn-sm" onClick={unselectVisibleCopies} disabled={selectedFiles.length === 0 || cleanBusy}>
                    <Icon name="close" size={15} /><span>{t('Clear selection', 'ألغ التحديد')}</span>
                  </button>
                  <button className="btn btn-secondary" onClick={() => cleanup(false)} disabled={selectedFiles.length === 0 || cleanBusy}>
                    {cleanBusy ? <Spinner size={15} /> : <Icon name="recycle" size={16} />}
                    <span>{t('Move to Recycle Bin', 'نقل إلى سلة المحذوفات')}</span>
                  </button>
                  <button className="btn btn-danger" onClick={() => setConfirmPermanent(true)} disabled={selectedFiles.length === 0 || cleanBusy}>
                    <Icon name="trash" size={16} />
                    <span>{t('Delete permanently', 'حذف نهائي')}</span>
                  </button>
                </div>
              </div>
            </>
          )}
        </>
      ) : !scanning ? (
        <div className="card">
          <EmptyState
            icon="document"
            title={t('Find files that exist more than once', 'اعثر على الملفات الموجودة أكثر من مرة')}
            text={t('Choose a folder above and start a scan. Files are compared first by size and then by exact SHA-256 content hash, so only true duplicates are listed.', 'اختر مجلدًا في الأعلى وابدأ الفحص. تُقارن الملفات أولًا بالحجم ثم ببصمة المحتوى SHA-256 الدقيقة، لذا لا تظهر إلا الملفات المكررة فعليًا.')}
            action={
              <div className="button-row">
                <button className="btn btn-secondary" onClick={() => openModal('support')}><Icon name="info" size={16} /><span>{t('Tips', 'نصائح')}</span></button>
              </div>
            }
          />
        </div>
      ) : null}

      {confirmPermanent ? (
        <Modal
          title={t('Delete duplicate files permanently?', 'حذف الملفات المكررة نهائيًا؟')}
          subtitle={t(`${formatNumber(selectedFiles.length, ar)} copies · ${formatBytes(selectedBytes, ar)}`, `${formatNumber(selectedFiles.length, ar)} نسخة · ${formatBytes(selectedBytes, ar)}`)}
          icon="warning"
          size="sm"
          onClose={() => setConfirmPermanent(false)}
          footer={
            <>
              <button className="btn btn-secondary" onClick={() => setConfirmPermanent(false)}>{t('Cancel', 'إلغاء')}</button>
              <button className="btn btn-danger" onClick={() => cleanup(true)}>
                <Icon name="trash" size={16} /><span>{t('Delete permanently', 'حذف نهائي')}</span>
              </button>
            </>
          }
        >
          <div className="confirm-warning">
            <Icon name="warning" size={18} />
            <span>{t('These files are bypassing the Recycle Bin and cannot be recovered. The kept copy of each group is never touched.', 'ستُحذف هذه الملفات متجاوزةً سلة المحذوفات ولا يمكن استعادتها. لا تُمس النسخة المحفوظة من كل مجموعة أبدًا.')}</span>
          </div>
          <ul className="permanent-list">
            {selectedFiles.slice(0, 12).map((f) => <li key={f.path} className="mono" dir="ltr">{f.path}</li>)}
            {selectedFiles.length > 12 ? <li className="dim-cell">… {t(`and ${selectedFiles.length - 12} more`, `و${selectedFiles.length - 12} أخرى`)}</li> : null}
          </ul>
        </Modal>
      ) : null}
    </div>
  );
}
