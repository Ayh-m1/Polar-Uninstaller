import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import type { CSSProperties, MouseEvent as ReactMouseEvent, ReactNode } from 'react';
import { open as openDialog } from '@tauri-apps/plugin-dialog';
import { api } from '../api';
import { useApp } from '../context';
import { formatBinarySize, formatModified, formatNumber, parentPath } from '../format';
import { Icon } from '../icons';
import { Modal, Spinner } from '../ui';
import type { ActionResult, BrowserEntry, DriveInfo, FolderSizeResult, ProgramIconResult, SpecialFolders } from '../types';
import Duplicates from './Duplicates';

export interface FilesRequest {
  path?: string;
  reveal?: string;
  duplicates?: boolean;
  nonce: number;
}

interface Props {
  request: FilesRequest | null;
}

const ROOTS = '::roots';
type SortKey = 'name' | 'size' | 'type' | 'modified';

// Arabic counted noun for "item" (1, 2, 3–10, 11+), mirroring WPF's plural forms.
function arItems(n: number): string {
  if (n === 1) return 'عنصر واحد';
  if (n === 2) return 'عنصرين';
  const rest = n % 100;
  if (rest >= 3 && rest <= 10) return `${formatNumber(n, true)} عناصر`;
  return `${formatNumber(n, true)} عنصرًا`;
}

// WPF BrowserEntry.Type: folders are localized, files are the uppercase
// extension including the dot (".EXE"); extensionless files have no type.
function typeLabel(entry: BrowserEntry, t: (en: string, ar: string) => string): string {
  if (entry.isDrive) return t('Drive', 'قرص');
  if (entry.isDir) return t('Folder', 'مجلد');
  return entry.extension ? `.${entry.extension.toUpperCase()}` : '';
}

// WPF BrowserText.ActionLabel plural forms for the selection action bar.
function actionLabel(ar: boolean, action: 'recycle' | 'permanent', count: number): string {
  const rem = count % 100;
  const form =
    count === 1 ? 'One' : ar && count === 2 ? 'Two' : ar && rem >= 3 && rem <= 10 ? 'Few' : ar && rem >= 11 && rem <= 99 ? 'Many' : 'Other';
  const n = formatNumber(count, ar);
  if (action === 'recycle') {
    if (!ar) return count === 1 ? 'Move 1 item to Recycle Bin' : `Move ${n} items to Recycle Bin`;
    if (form === 'One') return 'انقل عنصرًا واحدًا إلى السلة';
    if (form === 'Two') return 'انقل عنصرين إلى السلة';
    if (form === 'Few') return `انقل ${n} عناصر إلى السلة`;
    if (form === 'Many') return `انقل ${n} عنصرًا إلى السلة`;
    return `انقل العناصر إلى السلة (${n})`;
  }
  if (!ar) return count === 1 ? 'Delete 1 item permanently' : `Delete ${n} items permanently`;
  if (form === 'One') return 'احذف عنصرًا واحدًا نهائيًا';
  if (form === 'Two') return 'احذف عنصرين نهائيًا';
  if (form === 'Few') return `احذف ${n} عناصر نهائيًا`;
  if (form === 'Many') return `احذف ${n} عنصرًا نهائيًا`;
  return `احذف العناصر نهائيًا (${n})`;
}

// Shell icon loader mirroring WPF ProgramIconService: cached per path and
// limited to four concurrent extractions.
const shellIcons = new Map<string, ProgramIconResult | null>();
const shellPending = new Map<string, Promise<ProgramIconResult | null>>();
const shellQueue: Array<() => void> = [];
let shellActive = 0;

function pumpShellQueue() {
  while (shellActive < 4 && shellQueue.length > 0) {
    const run = shellQueue.shift();
    if (!run) break;
    shellActive += 1;
    run();
  }
}

function loadShellIcon(path: string): Promise<ProgramIconResult | null> {
  if (shellIcons.has(path)) return Promise.resolve(shellIcons.get(path) ?? null);
  const existing = shellPending.get(path);
  if (existing) return existing;
  const promise = new Promise<ProgramIconResult | null>((resolve) => {
    shellQueue.push(() => {
      api
        .getShellIcon(path)
        .then((result) => {
          const value = result.dataUrl ? result : null;
          shellIcons.set(path, value);
          resolve(value);
        })
        .catch(() => {
          shellIcons.set(path, null);
          resolve(null);
        })
        .finally(() => {
          shellPending.delete(path);
          shellActive -= 1;
          pumpShellQueue();
        });
    });
    pumpShellQueue();
  });
  shellPending.set(path, promise);
  return promise;
}

// WPF EntryIcon: draws the ▰/▤ glyph in the accent colour behind the shell
// image; the real icon replaces it once extracted. The details pane only
// shows the image (no glyph behind it).
function ShellIcon({ entry, size = 24, showGlyph = true }: { entry: BrowserEntry; size?: number; showGlyph?: boolean }) {
  const [icon, setIcon] = useState<ProgramIconResult | null | undefined>(() => shellIcons.get(entry.path));
  useEffect(() => {
    let alive = true;
    if (shellIcons.has(entry.path)) {
      setIcon(shellIcons.get(entry.path) ?? null);
      return () => {
        alive = false;
      };
    }
    setIcon(undefined);
    void loadShellIcon(entry.path).then((result) => {
      if (alive) setIcon(result);
    });
    return () => {
      alive = false;
    };
  }, [entry.path]);
  return (
    <span className="fb-entry-icon" style={{ width: size, height: size }} aria-hidden="true">
      {icon?.dataUrl ? (
        <img src={icon.dataUrl} alt="" draggable={false} />
      ) : showGlyph ? (
        <span className="fb-entry-glyph">{entry.isDir ? '▰' : '▤'}</span>
      ) : null}
    </span>
  );
}

export default function FileBrowser({ request }: Props) {
  const { t, ar, settings, updateSettings, log, toast, openModal, setOperationActive } = useApp();
  const [special, setSpecial] = useState<SpecialFolders | null>(null);
  const [path, setPath] = useState('');
  const [entries, setEntries] = useState<BrowserEntry[] | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [history, setHistory] = useState<string[]>([]);
  const [historyIndex, setHistoryIndex] = useState(-1);
  const indexRef = useRef(-1);
  const [query, setQuery] = useState('');
  const [sortKey, setSortKey] = useState<SortKey>(() => {
    const saved = settings.fileBrowserSort;
    return saved === 'size' || saved === 'type' || saved === 'modified' ? saved : 'name';
  });
  const [sortDir, setSortDir] = useState<'asc' | 'desc'>(() => (settings.fileBrowserSortDirection === 'desc' ? 'desc' : 'asc'));
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [anchorIndex, setAnchorIndex] = useState<number | null>(null);
  const [showDetails, setShowDetails] = useState(true);
  const [addressEdit, setAddressEdit] = useState<string | null>(null);
  const [folderSizes, setFolderSizes] = useState<Record<string, FolderSizeResult>>({});
  const sizeCache = useRef<Record<string, FolderSizeResult>>({});
  const autoSizeRun = useRef(0);
  const manualRun = useRef(0);
  const [sizeBusy, setSizeBusy] = useState<string | null>(null);
  const [confirmDelete, setConfirmDelete] = useState<{ permanent: boolean; paths: string[] } | null>(null);
  const [deleting, setDeleting] = useState(false);
  // WPF FileBrowserView.IsOperationActive = deleting || confirmationOpen.
  useEffect(() => {
    setOperationActive(deleting || confirmDelete !== null);
    return () => setOperationActive(false);
  }, [deleting, confirmDelete, setOperationActive]);
  const [dupMode, setDupMode] = useState(false);
  const [dupRoot, setDupRoot] = useState('');
  const [menuOpen, setMenuOpen] = useState(false);
  const [quickOpen, setQuickOpen] = useState(false);
  const [sortOpen, setSortOpen] = useState(false);
  const [drives, setDrives] = useState<DriveInfo[]>([]);
  const [hintsFit, setHintsFit] = useState(true);
  const [actionsMounted, setActionsMounted] = useState(false);
  const [actionsVisible, setActionsVisible] = useState(false);
  const [deleteResults, setDeleteResults] = useState<ActionResult[] | null>(null);
  const lastNonce = useRef(0);
  const initialised = useRef(false);
  const listRequest = useRef(0);
  const searchInputRef = useRef<HTMLInputElement>(null);
  const moreWrapRef = useRef<HTMLDivElement>(null);
  const quickWrapRef = useRef<HTMLDivElement>(null);
  const sortWrapRef = useRef<HTMLDivElement>(null);
  const pageRef = useRef<HTMLDivElement>(null);
  const mainRef = useRef<HTMLDivElement>(null);
  const sortCycleRef = useRef<{ column: SortKey | null; step: number }>({ column: null, step: 0 });
  const footerRef = useRef<HTMLDivElement>(null);
  const statusRef = useRef<HTMLDivElement>(null);
  const hintsRef = useRef<HTMLDivElement>(null);
  const hintsWidthRef = useRef(0);
  const [pageWidth, setPageWidth] = useState(() => Math.max(0, window.innerWidth - 80));
  const [mainWidth, setMainWidth] = useState(900);

  // WPF Quick Access menu: This PC, Desktop, Documents, Downloads and drives.
  useEffect(() => {
    let alive = true;
    api
      .getDrives()
      .then((list) => {
        if (alive) setDrives(list);
      })
      .catch(() => {});
    return () => {
      alive = false;
    };
  }, []);

  // Reset the measured hint width when the language changes so the new
  // labels are measured again instead of reusing the old language's width.
  useEffect(() => {
    hintsWidthRef.current = 0;
    setHintsFit(true);
  }, [ar]);

  // WPF ShortcutHintLine.Fit: hide the shortcut hints when they plus the
  // status text would overrun the footer width.
  useEffect(() => {
    const footer = footerRef.current;
    const status = statusRef.current;
    const hints = hintsRef.current;
    if (!footer || !status || !hints) return;
    const measure = () => {
      if (hints.offsetWidth > 0) hintsWidthRef.current = hints.offsetWidth;
      const width = footer.clientWidth;
      // WPF measures the status text itself (TextWidth) rather than the
      // stretched column, so use the natural inline width of the status span.
      const statusSpan = status.firstElementChild as HTMLElement | null;
      const statusWidth = statusSpan ? statusSpan.scrollWidth : status.scrollWidth;
      const fits = width > 0 && hintsWidthRef.current + statusWidth + 32 <= width;
      setHintsFit(fits);
    };
    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(footer);
    return () => observer.disconnect();
  });

  const showHidden = settings.showHiddenItems;

  // WPF FilesSizeChanged/SizeChanged: the details pane is visible above 850px
  // and the column widths follow the live list width.
  useEffect(() => {
    if (dupMode) return;
    const pageEl = pageRef.current;
    const mainEl = mainRef.current;
    if (!pageEl || !mainEl) return;
    const update = () => {
      setPageWidth(pageEl.clientWidth);
      setMainWidth(mainEl.clientWidth);
    };
    update();
    const observer = new ResizeObserver(update);
    observer.observe(pageEl);
    observer.observe(mainEl);
    return () => observer.disconnect();
  }, [dupMode, showDetails]);
  const anyMenu = menuOpen || quickOpen || sortOpen;

  const closeMenus = useCallback(() => {
    setMenuOpen(false);
    setQuickOpen(false);
    setSortOpen(false);
  }, []);

  const applySort = (key: SortKey, dir: 'asc' | 'desc') => {
    setSortKey(key);
    setSortDir(dir);
    updateSettings({ fileBrowserSort: key, fileBrowserSortDirection: dir });
  };

  const loadPath = useCallback(
    async (target: string, mode: 'push' | 'none' = 'push', targetIndex?: number): Promise<boolean> => {
      const wanted = target === ROOTS || target.trim().toLowerCase() === 'this pc' ? ROOTS : target.trim();
      if (!wanted) return false;
      const ticket = ++listRequest.current;
      setLoading(true);
      setError(null);
      if (mode === 'push') {
        setAddressEdit(null);
        setMenuOpen(false);
        setQuickOpen(false);
        setSortOpen(false);
      }
      try {
        const list = await api.listDirectory(wanted, showHidden || wanted === ROOTS);
        if (ticket !== listRequest.current) return false;
        setEntries(list);
        setPath(wanted);
        setSelected(new Set());
        setAnchorIndex(null);
        setQuery('');
        if (mode === 'push') {
          setHistory((prev) => {
            const cut = prev.slice(0, indexRef.current + 1);
            const next = [...cut, wanted];
            indexRef.current = next.length - 1;
            setHistoryIndex(indexRef.current);
            return next;
          });
        } else if (targetIndex !== undefined) {
          indexRef.current = targetIndex;
          setHistoryIndex(targetIndex);
        }
        return true;
      } catch (e) {
        if (ticket !== listRequest.current) return false;
        const message = e instanceof Error ? e.message : String(e);
        setError(message);
        if (mode === 'push') setEntries(null);
        toast(message, 'error');
        log('WARNING', `Folder could not be opened: ${wanted} — ${message}`);
        return false;
      } finally {
        if (ticket === listRequest.current) setLoading(false);
      }
    },
    [showHidden, toast, log],
  );

  // Initial load and navigation requests coming from other pages.
  useEffect(() => {
    let alive = true;
    api
      .getSpecialFolders()
      .then((folders) => {
        if (!alive) return;
        setSpecial(folders);
        if (initialised.current) return;
        initialised.current = true;
        const req = request && request.nonce !== lastNonce.current ? request : null;
        if (req) {
          lastNonce.current = req.nonce;
        } else if (lastNonce.current !== 0) {
          // The request effect already opened the path requested by another
          // page (for example a Dashboard folder card) while this component
          // was mounting. Loading the home folder here would replace it.
          return;
        }
        const initial = req?.path || folders.home;
        if (req?.duplicates) {
          setDupRoot(req.path || folders.home);
          setDupMode(true);
        }
        loadPath(initial, 'push');
      })
      .catch((e) => {
        if (!alive) return;
        const message = e instanceof Error ? e.message : String(e);
        setError(message);
        setLoading(false);
      });
    return () => {
      alive = false;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    if (!request || request.nonce === lastNonce.current) return;
    lastNonce.current = request.nonce;
    if (request.duplicates) {
      setDupRoot(request.path || (path && path !== ROOTS ? path : special?.downloads || special?.home || ''));
      setDupMode(true);
    } else if (request.path) {
      setDupMode(false);
      loadPath(request.path, 'push');
    }
  }, [request, path, special, loadPath]);

  // Close any open toolbar menu when clicking elsewhere or moving the window.
  useEffect(() => {
    if (!anyMenu) return;
    const onPointerDown = (event: PointerEvent) => {
      const target = event.target as Node | null;
      if (!target) return;
      if (moreWrapRef.current?.contains(target) || quickWrapRef.current?.contains(target) || sortWrapRef.current?.contains(target)) return;
      closeMenus();
    };
    window.addEventListener('pointerdown', onPointerDown);
    return () => window.removeEventListener('pointerdown', onPointerDown);
  }, [anyMenu, closeMenus]);

  // WPF-style background folder sizing: measure visible child folders in a couple of workers.
  useEffect(() => {
    if (!entries || path === ROOTS) return;
    const run = ++autoSizeRun.current;
    const dirs = entries.filter((e) => e.isDir && !e.isDrive && !e.isReparse && !sizeCache.current[e.path]);
    if (dirs.length === 0) return;
    let cursor = 0;
    const worker = async () => {
      while (run === autoSizeRun.current) {
        const index = cursor;
        cursor += 1;
        if (index >= dirs.length) return;
        const entry = dirs[index];
        try {
          const result = await api.folderSize(entry.path);
          if (run !== autoSizeRun.current) return;
          sizeCache.current[entry.path] = result;
          setFolderSizes((prev) => ({ ...prev, [entry.path]: result }));
        } catch {
          if (run !== autoSizeRun.current) return;
          const failed: FolderSizeResult = { bytes: 0, files: 0, directories: 0, ok: false, cancelled: false };
          sizeCache.current[entry.path] = failed;
          setFolderSizes((prev) => ({ ...prev, [entry.path]: failed }));
        }
      }
    };
    void worker();
    void worker();
    void worker();
    void worker();
    return () => {
      autoSizeRun.current += 1;
    };
  }, [entries, path]);

  const goBack = useCallback(() => {
    if (indexRef.current <= 0) return;
    const target = indexRef.current - 1;
    const targetPath = history[target];
    if (targetPath) loadPath(targetPath, 'none', target);
  }, [history, loadPath]);

  const goForward = useCallback(() => {
    if (indexRef.current >= history.length - 1) return;
    const target = indexRef.current + 1;
    const targetPath = history[target];
    if (targetPath) loadPath(targetPath, 'none', target);
  }, [history, loadPath]);

  const goUp = useCallback(() => {
    if (!path || path === ROOTS) return;
    const parent = parentPath(path);
    loadPath(parent ?? ROOTS, 'push');
  }, [path, loadPath]);

  const refresh = useCallback(() => {
    if (path) loadPath(path, 'none');
  }, [path, loadPath]);

  const openDuplicates = () => {
    const initial = path && path !== ROOTS ? path : special?.downloads || special?.home || '';
    setDupRoot(initial);
    closeMenus();
    setDupMode(true);
  };

  const openSelected = async (entry?: BrowserEntry) => {
    const targets = entry ? [entry] : (entries ?? []).filter((e) => selected.has(e.path));
    if (targets.length === 0) return;
    if (targets.length === 1) {
      const only = targets[0];
      if (only.isDir) {
        loadPath(only.path, 'push');
      } else {
        try {
          await api.openPath(only.path);
          log('INFO', `Opened file: ${only.path}`);
        } catch (e) {
          toast(e instanceof Error ? e.message : String(e), 'error');
        }
      }
    } else {
      const directory = targets.find((item) => item.isDir);
      if (directory) {
        loadPath(directory.path, 'push');
      } else {
        for (const target of targets.slice(0, 10)) {
          try {
            await api.openPath(target.path);
          } catch (e) {
            toast(e instanceof Error ? e.message : String(e), 'error');
          }
        }
      }
    }
  };

  const openLocation = async (entry: BrowserEntry) => {
    try {
      await api.revealPath(entry.path);
    } catch (e) {
      toast(e instanceof Error ? e.message : String(e), 'error');
    }
  };

  const copyText = async (text: string) => {
    try {
      await navigator.clipboard.writeText(text);
      toast(t('Path copied', 'تم نسخ المسار'), 'success');
    } catch {
      toast(t('Could not copy to the clipboard.', 'تعذر النسخ إلى الحافظة.'), 'error');
    }
  };

  const browse = async () => {
    try {
      const chosen = await openDialog({ directory: true, multiple: false, title: t('Choose a folder to browse', 'اختر مجلدًا لتصفحه') });
      if (typeof chosen === 'string' && chosen) loadPath(chosen, 'push');
    } catch (e) {
      toast(e instanceof Error ? e.message : String(e), 'error');
    }
  };

  const calculateSize = async (entry: BrowserEntry) => {
    if (!entry.isDir || entry.isDrive) return;
    const run = ++manualRun.current;
    setSizeBusy(entry.path);
    try {
      const result = await api.folderSize(entry.path);
      if (run !== manualRun.current) return;
      sizeCache.current[entry.path] = result;
      setFolderSizes((prev) => ({ ...prev, [entry.path]: result }));
      if (!result.ok) toast(t('Could not read this folder.', 'تعذرت قراءة هذا المجلد.'), 'error');
    } catch (e) {
      if (run === manualRun.current) toast(e instanceof Error ? e.message : String(e), 'error');
    } finally {
      if (run === manualRun.current) setSizeBusy(null);
    }
  };

  // WPF "Cancel size calculation": stop background folder sizing and detach
  // any manual calculation still in flight so its result is ignored.
  const cancelSizing = () => {
    autoSizeRun.current += 1;
    manualRun.current += 1;
    setSizeBusy(null);
    closeMenus();
  };

  // WPF BrowserEntry.CountedSize: files use their length, folders use the
  // measured folder size, and directory links are never counted.
  const sizeOf = useCallback(
    (entry: BrowserEntry): number | null => {
      if (entry.isDrive) return entry.driveTotal ?? null;
      if (entry.isDir) {
        if (entry.isReparse) return null;
        const known = folderSizes[entry.path];
        return known && known.ok ? known.bytes : null;
      }
      return entry.size;
    },
    [folderSizes],
  );

  const filtered = useMemo(() => {
    let list = entries ?? [];
    const q = query.trim().toLowerCase();
    if (q) list = list.filter((e) => e.name.toLowerCase().includes(q));
    const factor = sortDir === 'asc' ? 1 : -1;
    const collator = ar ? 'ar' : 'en';
    const byName = (a: BrowserEntry, b: BrowserEntry) => a.name.localeCompare(b.name, collator, { sensitivity: 'base', numeric: true });
    const fallback = (a: BrowserEntry, b: BrowserEntry) => {
      if (a.isDir !== b.isDir) return a.isDir ? -1 : 1;
      return byName(a, b);
    };
    return [...list].sort((a, b) => {
      switch (sortKey) {
        case 'size': {
          // WPF BrowserEntryComparer: unknown sizes always sort last.
          const av = sizeOf(a);
          const bv = sizeOf(b);
          if (av === null && bv === null) return fallback(a, b);
          if (av === null) return 1;
          if (bv === null) return -1;
          const diff = av - bv;
          if (diff !== 0) return sortDir === 'desc' ? -diff : diff;
          return fallback(a, b);
        }
        case 'type': {
          const diff = typeLabel(a, t).localeCompare(typeLabel(b, t), collator);
          return diff * factor || byName(a, b);
        }
        case 'modified': {
          const diff = (a.modified ?? 0) - (b.modified ?? 0);
          return diff * factor || byName(a, b);
        }
        default:
          return byName(a, b) * factor;
      }
    });
  }, [entries, query, sortKey, sortDir, sizeOf, ar, t]);

  const selectable = useMemo(() => (path === ROOTS ? [] : filtered), [filtered, path]);
  const selectedEntries = useMemo(() => filtered.filter((e) => selected.has(e.path)), [filtered, selected]);
  const detailEntry = selectedEntries.length === 1 ? selectedEntries[0] : null;
  const selectedDirs = useMemo(
    () => selectedEntries.filter((e) => e.isDir && !e.isDrive && !e.isReparse),
    [selectedEntries],
  );

  // Known bytes, calculating folders and unknown/unavailable folders of the
  // current selection (WPF UpdateSelectionState/UpdateStatus logic).
  const selectedStats = useMemo(() => {
    let known = 0;
    let calculating = 0;
    let unknown = 0;
    let files = 0;
    let folders = 0;
    for (const entry of selectedEntries) {
      if (!entry.isDir) {
        files += 1;
        known += entry.size ?? 0;
        continue;
      }
      folders += 1;
      if (entry.isDrive) continue;
      if (entry.isReparse) {
        // CountedSize is always null for directory links: their measured
        // target size is shown in the status/details, never summed.
        if (!folderSizes[entry.path]?.ok) unknown += 1;
        continue;
      }
      const result = folderSizes[entry.path];
      if (!result) calculating += 1;
      else if (result.ok) known += result.bytes;
      else unknown += 1;
    }
    return { known, calculating, unknown, files, folders };
  }, [selectedEntries, folderSizes]);

  const handleRowClick = (event: ReactMouseEvent, entry: BrowserEntry, index: number) => {
    if (path === ROOTS) return;
    if (event.shiftKey && anchorIndex !== null && anchorIndex >= 0 && anchorIndex < selectable.length) {
      const [from, to] = anchorIndex < index ? [anchorIndex, index] : [index, anchorIndex];
      const next = new Set(selected);
      for (let i = from; i <= to; i += 1) next.add(selectable[i].path);
      setSelected(next);
      return;
    }
    if (event.ctrlKey || event.metaKey) {
      const next = new Set(selected);
      if (next.has(entry.path)) next.delete(entry.path);
      else next.add(entry.path);
      setSelected(next);
      setAnchorIndex(index);
      return;
    }
    setSelected(new Set([entry.path]));
    setAnchorIndex(index);
  };

  const toggleCheckbox = (event: ReactMouseEvent, entry: BrowserEntry, index: number) => {
    event.stopPropagation();
    const next = new Set(selected);
    if (event.shiftKey && anchorIndex !== null && anchorIndex >= 0 && anchorIndex < selectable.length) {
      const [from, to] = anchorIndex < index ? [anchorIndex, index] : [index, anchorIndex];
      for (let i = from; i <= to; i += 1) next.add(selectable[i].path);
      setAnchorIndex(index);
    } else if (next.has(entry.path)) {
      next.delete(entry.path);
      setAnchorIndex(index);
    } else {
      next.add(entry.path);
      setAnchorIndex(index);
    }
    setSelected(next);
  };

  const selectAll = () => setSelected(new Set(selectable.map((e) => e.path)));
  const deselectAll = () => {
    setSelected(new Set());
    setAnchorIndex(null);
  };

  const copySelectedPaths = () => {
    if (selectedEntries.length === 0) return;
    void copyText(selectedEntries.map((e) => e.path).join('\n'));
  };

  const openSelectedLocations = () => {
    for (const entry of selectedEntries) void openLocation(entry);
  };

  const calculateSelectedDirs = async () => {
    for (const entry of selectedDirs) {
      await calculateSize(entry);
    }
  };

  const requestDelete = (permanent: boolean) => {
    if (path === ROOTS) return;
    const paths = selectedEntries.map((e) => e.path);
    if (paths.length === 0) {
      toast(t('Select one or more items first.', 'حدد عنصرًا واحدًا أو أكثر أولًا.'), 'info');
      return;
    }
    setDeleteResults(null);
    setConfirmDelete({ permanent, paths });
  };

  const runDelete = async () => {
    if (!confirmDelete) return;
    setDeleting(true);
    try {
      const results = await api.deletePaths(confirmDelete.paths, confirmDelete.permanent);
      const ok = results.filter((r) => r.success);
      const failed = results.filter((r) => !r.success);
      setDeleteResults(results);
      if (ok.length > 0) {
        const bytes = ok.reduce((sum, r) => sum + r.freedBytes, 0);
        const note = confirmDelete.permanent
          ? t(`${formatNumber(ok.length, ar)} item(s) permanently deleted${bytes > 0 ? ` · ${formatBinarySize(bytes)} freed` : ''}.`, `تم حذف ${arItems(ok.length)} نهائيًا${bytes > 0 ? ` · تحرير ${formatBinarySize(bytes)}` : ''}.`)
          : t(`${formatNumber(ok.length, ar)} item(s) moved to the Recycle Bin${bytes > 0 ? ` · ${formatBinarySize(bytes)}` : ''}.`, `تم نقل ${arItems(ok.length)} إلى سلة المحذوفات${bytes > 0 ? ` · ${formatBinarySize(bytes)}` : ''}.`);
        toast(note, 'success');
        log(failed.length > 0 ? 'WARNING' : 'SUCCESS', `File Browser delete (${confirmDelete.permanent ? 'permanent' : 'recycle bin'}): ${ok.length} succeeded, ${failed.length} failed.`);
      }
      if (failed.length > 0) {
        toast(t(`${failed.length} item(s) could not be deleted: ${failed[0].error ?? ''}`, `تعذر حذف ${arItems(failed.length)}: ${failed[0].error ?? ''}`), 'error');
        failed.forEach((f) => log('WARNING', `Could not delete ${f.path}: ${f.error ?? ''}`));
      }
      if (failed.length === 0) {
        setConfirmDelete(null);
      }
      setSelected(new Set());
      setDeleteResults(null);
      if (path) await loadPath(path, 'none');
    } catch (e) {
      const message = e instanceof Error ? e.message : String(e);
      toast(message, 'error');
      log('ERROR', `Delete failed: ${message}`);
    } finally {
      setDeleting(false);
    }
  };

  // Refresh the current listing when the hidden-items preference changes.
  const hiddenRef = useRef(showHidden);
  useEffect(() => {
    if (hiddenRef.current === showHidden) return;
    hiddenRef.current = showHidden;
    if (initialised.current && path) loadPath(path, 'none');
  }, [showHidden, path, loadPath]);

  // Keyboard shortcuts.
  useEffect(() => {
    const handler = (event: KeyboardEvent) => {
      if (dupMode || confirmDelete) return;
      const key = event.key;
      if (anyMenu) {
        if (key === 'Escape') {
          event.preventDefault();
          closeMenus();
          return;
        }
        if (key === 'F1') {
          event.preventDefault();
          closeMenus();
          openModal('shortcuts');
          return;
        }
      }
      const el = event.target as HTMLElement | null;
      const tag = el?.tagName;
      if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || el?.isContentEditable) return;
      if (key === 'F1') {
        event.preventDefault();
        openModal('shortcuts');
        return;
      }
      if (key === 'F5') {
        event.preventDefault();
        refresh();
        return;
      }
      if (key === 'Delete') {
        event.preventDefault();
        requestDelete(event.shiftKey);
        return;
      }
      if (key === 'Enter') {
        event.preventDefault();
        openSelected();
        return;
      }
      if (key === 'Backspace') {
        event.preventDefault();
        goBack();
        return;
      }
      if (key === 'Escape' || (event.ctrlKey && key.toLowerCase() === 'd')) {
        event.preventDefault();
        deselectAll();
        return;
      }
      if ((event.ctrlKey || event.metaKey) && key.toLowerCase() === 'a') {
        event.preventDefault();
        selectAll();
        return;
      }
      if (event.altKey && key === 'ArrowLeft') {
        event.preventDefault();
        goBack();
      } else if (event.altKey && key === 'ArrowRight') {
        event.preventDefault();
        goForward();
      } else if (event.altKey && key === 'ArrowUp') {
        event.preventDefault();
        goUp();
      }
    };
    window.addEventListener('keydown', handler);
    return () => window.removeEventListener('keydown', handler);
  });

  const crumbs = useMemo(() => {
    if (!path || path === ROOTS) return [{ label: t('This PC', 'هذا الكمبيوتر'), path: ROOTS }];
    const list: { label: string; path: string }[] = [];
    const normalized = path.replace(/\//g, '\\');
    if (normalized.startsWith('\\\\')) {
      return [{ label: normalized, path: normalized }];
    }
    const driveRoot = normalized.slice(0, 3);
    if (/^[A-Za-z]:\\$/.test(driveRoot)) {
      list.push({ label: driveRoot, path: driveRoot });
      const rest = normalized.slice(3).split('\\').filter(Boolean);
      let current = driveRoot;
      for (const segment of rest) {
        current = current.endsWith('\\') ? current + segment : `${current}\\${segment}`;
        list.push({ label: segment, path: current });
      }
    }
    return list.length > 0 ? list : [{ label: normalized, path: normalized }];
  }, [path, t]);

  const addressSubmit = async () => {
    if (addressEdit === null) return;
    await loadPath(addressEdit, 'push');
  };

  const sortLabel = (key: SortKey) =>
    key === 'name' ? t('Name', 'الاسم') : key === 'size' ? t('Size', 'الحجم') : key === 'type' ? t('Type', 'النوع') : t('Modified', 'التعديل');

  const defaultAscending = (key: SortKey) => key === 'name' || key === 'type';

  const sortHeader = (key: SortKey, en: string, arLabel: string) => {
    const active = sortKey === key;
    return (
      <button
        type="button"
        className={`fb-th fb-th-${key}${active ? ' active' : ''}`}
        onClick={() => {
          // WPF 3-step header cycle: default direction, reverse, then size ↓.
          const step = sortCycleRef.current.column === key ? sortCycleRef.current.step + 1 : 1;
          if (step >= 3) {
            sortCycleRef.current = { column: null, step: 0 };
            applySort('size', 'desc');
          } else {
            sortCycleRef.current = { column: key, step };
            const asc = step === 1 ? defaultAscending(key) : !defaultAscending(key);
            applySort(key, asc ? 'asc' : 'desc');
          }
        }}
      >
        <span>{t(en, arLabel)}</span>
        <span className="fb-th-arrow">{active ? (sortDir === 'asc' ? '▲' : '▼') : '↕'}</span>
      </button>
    );
  };

  const chooseSort = (key: SortKey) => {
    sortCycleRef.current = { column: null, step: 0 };
    applySort(key, defaultAscending(key) ? 'asc' : 'desc');
    closeMenus();
  };

  const chooseSortDirection = (dir: 'asc' | 'desc') => {
    sortCycleRef.current = { column: null, step: 0 };
    applySort(sortKey, dir);
    closeMenus();
  };

  // WPF ShowActionBar: fade in over 90ms when a selection appears, fade out
  // and collapse after the animation when it is cleared.
  const actionsWanted = selectedEntries.length > 0 && !dupMode;
  useEffect(() => {
    if (actionsWanted) {
      setActionsMounted(true);
      const frame = requestAnimationFrame(() => setActionsVisible(true));
      return () => cancelAnimationFrame(frame);
    }
    setActionsVisible(false);
    const timer = window.setTimeout(() => setActionsMounted(false), 90);
    return () => window.clearTimeout(timer);
  }, [actionsWanted]);

  if (dupMode) {
    return (
      <div className="page files-page fb-page fb-dup-page">
        <Duplicates
          initialRoot={dupRoot}
          onBack={() => {
            setDupMode(false);
            if (path) loadPath(path, 'none');
          }}
        />
      </div>
    );
  }

  const inRoots = path === ROOTS;
  const selectedCount = selectedEntries.length;
  const detailsVisible = showDetails && pageWidth >= 850;
  const filesWidth = Math.min(1440, mainWidth) - 96;
  const compactColumns = filesWidth < 740;
  const sizeCol = compactColumns ? 108 : 134;
  const typeCol = compactColumns ? 108 : 134;
  const dateCol = compactColumns ? 174 : 214;
  const nameCol = Math.max(100, filesWidth - sizeCol - typeCol - dateCol);
  const gridStyle: CSSProperties = {
    gridTemplateColumns: `64px ${nameCol}px ${sizeCol}px ${typeCol}px ${dateCol}px`,
  };

  // WPF BrowserEntry.DisplaySize: "…" while calculating, "—" when unavailable
  // and a " ↗" suffix for directory links; drive rows keep the Tauri-only
  // free-space readout instead.
  const displaySize = (entry: BrowserEntry): string => {
    if (entry.isDrive) return '—';
    if (entry.isDir) {
      const known = folderSizes[entry.path];
      if (entry.isReparse) {
        return known && known.ok ? `${formatBinarySize(known.bytes)} ↗` : '—';
      }
      if (!known) return '…';
      if (!known.ok) return '—';
      return formatBinarySize(known.bytes);
    }
    return entry.size !== null && entry.size !== undefined ? formatBinarySize(entry.size) : '—';
  };

  const detailSizeText = detailEntry
    ? detailEntry.isDrive
      ? t(
          `${formatBinarySize(detailEntry.driveFree ?? 0)} free of ${formatBinarySize(detailEntry.driveTotal ?? 0)}`,
          `${formatBinarySize(detailEntry.driveFree ?? 0)} متاح من ${formatBinarySize(detailEntry.driveTotal ?? 0)}`,
        )
      : displaySize(detailEntry)
    : '';
  const detailLinkUnavailable =
    !!detailEntry && detailEntry.isDir && detailEntry.isReparse && !folderSizes[detailEntry.path]?.ok;
  const oneLink = selectedCount === 1 && !!detailEntry && detailEntry.isDir && detailEntry.isReparse;
  const recycleActionLabel = actionLabel(ar, 'recycle', selectedCount || 1);
  const deleteActionLabel = actionLabel(ar, 'permanent', selectedCount || 1);
  const singleExplorerLabel = selectedEntries[0]?.isDir
    ? t('Open Folder', 'افتح المجلد')
    : t('Open File', 'افتح الملف');

  const sizeCell = (entry: BrowserEntry): ReactNode => {
    if (entry.isDrive) {
      const usedPercent = entry.driveTotal ? ((entry.driveTotal - (entry.driveFree ?? 0)) / entry.driveTotal) * 100 : 0;
      return (
        <div className="fb-drive-size">
          <span>{t(`${formatBinarySize(entry.driveFree ?? 0)} free`, `${formatBinarySize(entry.driveFree ?? 0)} متاح`)}</span>
          <div className="fb-drive-bar"><span style={{ width: `${Math.max(2, Math.min(100, usedPercent))}%` }} /></div>
        </div>
      );
    }
    const text = displaySize(entry);
    if (entry.isDir && !entry.isReparse && text === '…') {
      return (
        <span className="fb-size-pending" title={t('Calculating size…', 'جارٍ حساب الحجم…')} aria-label={t('Calculating size…', 'جارٍ حساب الحجم…')}>
          {text}
        </span>
      );
    }
    return text;
  };

  const sortStateLabel = `${t('Sort by', 'الفرز حسب')}: ${sortLabel(sortKey)} ${sortDir === 'asc' ? '↑' : '↓'} ▾`;
  const sortChoices: { key: SortKey; label: string }[] = [
    { key: 'name', label: t('Name', 'الاسم') },
    { key: 'size', label: t('Size', 'الحجم') },
    { key: 'type', label: t('Type', 'النوع') },
    { key: 'modified', label: t('Modified', 'التعديل') },
  ];

  return (
    <div className="page files-page fb-page" ref={pageRef}>
      <div className="fb-nav">
        <div className="fb-toolbar">
          <button
            type="button"
            className="fb-tool"
            onClick={goBack}
            disabled={historyIndex <= 0 || loading}
            title={t('Back (Alt+Left)', 'رجوع (Alt+Left)')}
            aria-label={t('Back', 'رجوع')}
          >
            <Icon name={ar ? 'arrowRight' : 'arrowLeft'} size={15} strokeWidth={1.6} />
          </button>
          <button
            type="button"
            className="fb-tool"
            onClick={goForward}
            disabled={historyIndex >= history.length - 1 || loading}
            title={t('Forward (Alt+Right)', 'تقدّم (Alt+Right)')}
            aria-label={t('Forward', 'التالي')}
          >
            <Icon name={ar ? 'arrowLeft' : 'arrowRight'} size={15} strokeWidth={1.6} />
          </button>
          <button
            type="button"
            className="fb-tool"
            onClick={goUp}
            disabled={!path || path === ROOTS || loading}
            title={t('Up (Alt+Up)', 'أعلى (Alt+Up)')}
            aria-label={t('Up', 'للأعلى')}
          >
            <Icon name="arrowUp" size={15} strokeWidth={1.6} />
          </button>
          <span className="fb-tool-sep" aria-hidden="true" />
          <button
            type="button"
            className="fb-tool"
            onClick={refresh}
            disabled={loading}
            title={t('Refresh (F5)', 'تحديث (F5)')}
            aria-label={t('Refresh', 'تحديث')}
          >
            <Icon name="refresh" size={15} strokeWidth={1.6} />
          </button>
          <button
            type="button"
            className="fb-tool"
            onClick={() => {
              const home = special?.home;
              if (home) loadPath(home, 'push');
            }}
            disabled={!special?.home || loading}
            title={t('Home', 'الرئيسية')}
            aria-label={t('Home', 'الرئيسية')}
          >
            <Icon name="home" size={15} strokeWidth={1.6} />
          </button>

          <div className="fb-tool-wrap" ref={quickWrapRef}>
            <button
              type="button"
              className={`fb-tool${quickOpen ? ' open' : ''}`}
              onClick={() => {
                setQuickOpen((v) => !v);
                setMenuOpen(false);
                setSortOpen(false);
              }}
              title={t('Quick Access / This PC and drives', 'الوصول السريع / هذا الكمبيوتر والأقراص')}
              aria-label={t('Quick Access', 'الوصول السريع')}
              aria-haspopup="menu"
              aria-expanded={quickOpen}
            >
              <Icon name="columns" size={15} strokeWidth={1.6} />
            </button>
            {quickOpen ? (
              <div className="fb-menu fb-quick-menu" role="menu">
                {special ? (
                  <>
                    <button
                      type="button"
                      role="menuitem"
                      onClick={() => {
                        closeMenus();
                        loadPath(special.desktop, 'push');
                      }}
                    >
                      <Icon name="grid" size={16} />
                      <span>{t('Desktop', 'سطح المكتب')}</span>
                    </button>
                    <button
                      type="button"
                      role="menuitem"
                      onClick={() => {
                        closeMenus();
                        loadPath(special.documents, 'push');
                      }}
                    >
                      <Icon name="document" size={16} />
                      <span>{t('Documents', 'المستندات')}</span>
                    </button>
                    <button
                      type="button"
                      role="menuitem"
                      onClick={() => {
                        closeMenus();
                        loadPath(special.downloads, 'push');
                      }}
                    >
                      <Icon name="download" size={16} />
                      <span>{t('Downloads', 'التنزيلات')}</span>
                    </button>
                  </>
                ) : null}
                <button
                  type="button"
                  role="menuitem"
                  onClick={() => {
                    closeMenus();
                    loadPath(ROOTS, 'push');
                  }}
                >
                  <Icon name="monitor" size={16} />
                  <span>{t('This PC', 'هذا الكمبيوتر')}</span>
                </button>
                {drives.map((drive) => (
                  <button
                    key={drive.root}
                    type="button"
                    role="menuitem"
                    onClick={() => {
                      closeMenus();
                      loadPath(drive.root, 'push');
                    }}
                  >
                    <Icon name="drive" size={16} />
                    <span>{drive.name}</span>
                  </button>
                ))}
              </div>
            ) : null}
          </div>

          <div className="fb-tool-wrap" ref={moreWrapRef}>
            <button
              type="button"
              className={`fb-tool${menuOpen ? ' open' : ''}`}
              onClick={() => {
                setMenuOpen((v) => !v);
                setQuickOpen(false);
                setSortOpen(false);
              }}
              title={t('More', 'المزيد')}
              aria-label={t('More', 'المزيد')}
              aria-haspopup="menu"
              aria-expanded={menuOpen}
            >
              <Icon name="more" size={16} strokeWidth={1.7} />
            </button>
            {menuOpen ? (
              <div className="fb-menu fb-more-menu" role="menu">
                <div className="fb-menu-title">{t('View', 'العرض')}</div>
                <button
                  type="button"
                  role="menuitemcheckbox"
                  aria-checked={showDetails}
                  onClick={() => {
                    setShowDetails((v) => !v);
                    closeMenus();
                  }}
                >
                  <span className="fb-menu-check">{showDetails ? <Icon name="check" size={14} strokeWidth={2} /> : null}</span>
                  <span>{t('Details', 'التفاصيل')}</span>
                </button>
                <button
                  type="button"
                  role="menuitem"
                  onClick={() => {
                    closeMenus();
                    void browse();
                  }}
                >
                  <Icon name="folderOpen" size={16} />
                  <span>{t('Browse', 'استعرض')}</span>
                </button>
                <button
                  type="button"
                  role="menuitemcheckbox"
                  aria-checked={showHidden}
                  onClick={() => {
                    closeMenus();
                    updateSettings({ showHiddenItems: !showHidden });
                  }}
                >
                  <span className="fb-menu-check">{showHidden ? '◆' : ''}</span>
                  <span>{t('Show hidden items', 'إظهار العناصر المخفية')}</span>
                  <kbd className="fb-menu-key">Ctrl+H</kbd>
                </button>
                <div className="fb-menu-sep" />
                <div className="fb-menu-title">{t('Selection', 'التحديد')}</div>
                <button
                  type="button"
                  role="menuitem"
                  disabled={selectable.length === 0}
                  onClick={() => {
                    selectAll();
                    closeMenus();
                  }}
                >
                  <Icon name="check" size={16} />
                  <span>{t('Select all', 'حدد الكل')}</span>
                  <kbd className="fb-menu-key">Ctrl+A</kbd>
                </button>
                <button
                  type="button"
                  role="menuitem"
                  disabled={selected.size === 0}
                  onClick={() => {
                    deselectAll();
                    closeMenus();
                  }}
                >
                  <Icon name="close" size={16} />
                  <span>{t('Deselect', 'ألغ التحديد')}</span>
                  <kbd className="fb-menu-key">Ctrl+D / Esc</kbd>
                </button>
                <div className="fb-menu-sep" />
                <div className="fb-menu-title">{t('Tools', 'الأدوات')}</div>
                <button
                  type="button"
                  role="menuitem"
                  onClick={() => {
                    openDuplicates();
                  }}
                >
                  <Icon name="document" size={16} />
                  <span>{t('Find Duplicate Files', 'البحث عن الملفات المكررة')}</span>
                </button>
                <button type="button" role="menuitem" onClick={cancelSizing}>
                  <Icon name="close" size={16} />
                  <span>{t('Cancel size calculation', 'ألغ حساب الحجم')}</span>
                </button>
              </div>
            ) : null}
          </div>

          <div className="fb-tool-wrap" ref={sortWrapRef}>
            <button
              type="button"
              className={`fb-sort-btn${sortOpen ? ' open' : ''}`}
              onClick={() => {
                setSortOpen((v) => !v);
                setMenuOpen(false);
                setQuickOpen(false);
              }}
              title={t('Sort by', 'الفرز حسب')}
              aria-label={sortStateLabel}
              aria-haspopup="menu"
              aria-expanded={sortOpen}
            >
              <span>{sortStateLabel}</span>
            </button>
            {sortOpen ? (
              <div className="fb-menu fb-sort-menu" role="menu">
                {sortChoices.map((choice) => {
                  const active = sortKey === choice.key;
                  return (
                    <button
                      key={choice.key}
                      type="button"
                      role="menuitemradio"
                      aria-checked={active}
                      className={active ? 'active' : ''}
                      onClick={() => chooseSort(choice.key)}
                    >
                      <span className="fb-menu-check">{active ? '●' : '○'}</span>
                      <span>{choice.label}</span>
                    </button>
                  );
                })}
                <div className="fb-menu-sep" />
                {(['asc', 'desc'] as const).map((dir) => {
                  const active = sortDir === dir;
                  return (
                    <button
                      key={dir}
                      type="button"
                      role="menuitemradio"
                      aria-checked={active}
                      className={active ? 'active' : ''}
                      onClick={() => chooseSortDirection(dir)}
                    >
                      <span className="fb-menu-check">{active ? '●' : '○'}</span>
                      <span>{dir === 'asc' ? t('Ascending', 'تصاعدي') : t('Descending', 'تنازلي')}</span>
                    </button>
                  );
                })}
              </div>
            ) : null}
          </div>

          <button
            type="button"
            className="fb-tool fb-help"
            onClick={() => openModal('shortcuts')}
            title={t('Keyboard shortcuts (F1)', 'اختصارات لوحة المفاتيح (F1)')}
            aria-label={t('Keyboard shortcuts', 'اختصارات لوحة المفاتيح')}
          >
            ?
          </button>
        </div>

        <div className="fb-crumb-zone">
          {addressEdit !== null ? (
            <input
              className="fb-address"
              autoFocus
              value={addressEdit}
              onChange={(e) => setAddressEdit(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === 'Enter') {
                  e.preventDefault();
                  void addressSubmit();
                } else if (e.key === 'Escape') {
                  e.preventDefault();
                  setAddressEdit(null);
                }
              }}
              onBlur={() => setAddressEdit(null)}
              dir="ltr"
              spellCheck={false}
              aria-label={t('Folder path', 'مسار المجلد')}
            />
          ) : (
            <div
              className="fb-crumbs"
              dir="ltr"
              title={t('Click to edit the address', 'انقر لتحرير العنوان')}
              onClick={() => setAddressEdit(path || '')}
            >
              {crumbs.map((crumb, idx) => (
                <span key={`${crumb.path}-${idx}`} className="fb-crumb-wrap">
                  {idx > 0 ? <span className="fb-crumb-sep" aria-hidden="true">›</span> : null}
                  <button
                    type="button"
                    className={`fb-crumb${idx === crumbs.length - 1 ? ' current' : ''}`}
                    onClick={(e) => {
                      e.stopPropagation();
                      if (crumb.path !== path) void loadPath(crumb.path, 'push');
                    }}
                  >
                    {crumb.label}
                  </button>
                </span>
              ))}
            </div>
          )}
        </div>

        <div className="fb-search">
          <span className="fb-search-icon" aria-hidden="true"><Icon name="search" size={19} strokeWidth={1.8} /></span>
          <input
            ref={searchInputRef}
            className="fb-search-input"
            value={query}
            onChange={(e) => setQuery(e.target.value)}
            placeholder={t('Search in current folder...', 'بحث في المجلد الحالي...')}
            spellCheck={false}
            aria-label={t('Search this folder', 'بحث في هذا المجلد')}
          />
          <button
            type="button"
            className="fb-search-clear"
            onClick={() => {
              setQuery('');
              searchInputRef.current?.focus();
            }}
            title={t('Clear search', 'امسح البحث')}
            aria-label={t('Clear search', 'امسح البحث')}
          >
            <span aria-hidden="true">×</span>
          </button>
        </div>
      </div>

      <div className="fb-body">
        <div className="fb-main" ref={mainRef}>
          <div className="fb-list-wrap">
            <div className="fb-table-head">
              <div className="fb-header-row" style={gridStyle}>
                <span aria-hidden="true" />
                {sortHeader('name', 'Name', 'الاسم')}
                {sortHeader('size', 'Size', 'الحجم')}
                {sortHeader('type', 'Type', 'النوع')}
                {sortHeader('modified', 'Modified', 'التعديل')}
              </div>
            </div>

            <div className="fb-list" role="listbox" aria-label={t('Files and folders', 'الملفات والمجلدات')} aria-multiselectable="true">
              {loading && !entries ? (
                <div className="fb-state">
                  <Spinner size={22} />
                  <span>{t('Loading this folder…', 'جارٍ تحميل هذا المجلد…')}</span>
                </div>
              ) : error && !entries ? (
                <div className="fb-state fb-state-error">
                  <Icon name="warning" size={24} />
                  <span>{error}</span>
                  <button type="button" className="fb-btn" onClick={() => loadPath(path || special?.home || ROOTS, 'none')}>
                    {t('Retry', 'أعد المحاولة')}
                  </button>
                </div>
              ) : filtered.length === 0 ? (
                <div className="fb-state">
                  <Icon name={query ? 'search' : 'folderOpen'} size={26} strokeWidth={1.5} />
                  <span>
                    {query
                      ? t('No items match your search.', 'لا توجد عناصر تطابق بحثك.')
                      : t('This folder is empty.', 'هذا المجلد فارغ.')}
                  </span>
                </div>
              ) : (
                filtered.map((entry) => {
                  const sel = selected.has(entry.path);
                  const selectIndex = selectable.findIndex((e) => e.path === entry.path);
                  const sizeTitle =
                    entry.isDir && entry.isReparse
                      ? folderSizes[entry.path]?.ok
                        ? t('Linked folder size', 'حجم المجلد المرتبط')
                        : t('The linked folder size is unavailable.', 'تعذّر حساب حجم المجلد المرتبط.')
                      : undefined;
                  return (
                    <div
                      key={entry.path}
                      className={`fb-row${sel ? ' selected' : ''}${entry.isDir ? ' is-dir' : ''}${entry.isDrive ? ' is-drive' : ''}`}
                      style={gridStyle}
                      role="option"
                      aria-selected={sel}
                      onClick={(e) => handleRowClick(e, entry, selectIndex)}
                      onDoubleClick={() => void openSelected(entry)}
                      tabIndex={-1}
                    >
                      <div className="fb-cell-lead">
                        <span className={`fb-lead-grid${sel ? ' selected' : ''}`} aria-hidden="true">
                          <span className="fb-lead-indicator">{sel ? '✓' : '○'}</span>
                          <span className="fb-lead-icon"><ShellIcon entry={entry} size={24} /></span>
                        </span>
                        {inRoots ? null : (
                          <button
                            type="button"
                            className="fb-check"
                            onClick={(e) => toggleCheckbox(e, entry, selectIndex)}
                            onDoubleClick={(e) => e.stopPropagation()}
                            aria-label={t('Select', 'تحديد')}
                            aria-pressed={sel}
                            tabIndex={-1}
                          />
                        )}
                      </div>
                      <div className="fb-cell-name" title={entry.name}>
                        <span className="fb-name-text">{entry.hidden ? `${entry.name}  ◇` : entry.name}</span>
                      </div>
                      <div className="fb-cell-size" title={sizeTitle}>{sizeCell(entry)}</div>
                      <div className="fb-cell-type" title={typeLabel(entry, t)}>{typeLabel(entry, t)}</div>
                      <div className="fb-cell-modified" dir="ltr">{formatModified(entry.modified, ar)}</div>
                    </div>
                  );
                })
              )}
            </div>
          </div>

          {actionsMounted ? (
            <div className={`fb-actions${actionsVisible ? ' show' : ''}`} aria-hidden={!actionsVisible}>
              {selectedCount === 1 ? (
                <button
                  type="button"
                  className="fb-btn fb-btn-soft"
                  tabIndex={actionsVisible ? 0 : -1}
                  onClick={() => void openLocation(selectedEntries[0])}
                >
                  {singleExplorerLabel}
                </button>
              ) : null}
              <button
                type="button"
                className="fb-btn fb-btn-primary"
                tabIndex={actionsVisible ? 0 : -1}
                onClick={() => requestDelete(false)}
              >
                {recycleActionLabel}
              </button>
              <span className="fb-actions-spacer" aria-hidden="true" />
              <button
                type="button"
                className="fb-btn fb-btn-danger"
                tabIndex={actionsVisible ? 0 : -1}
                onClick={() => requestDelete(true)}
              >
                {deleteActionLabel}
              </button>
            </div>
          ) : null}
        </div>

        {detailsVisible ? (
          <aside className="fb-details">
            <div className="fb-details-scroll">
              <h3 className="fb-details-head">
                {selectedCount > 1
                  ? t(`${formatNumber(selectedCount, ar)} selected`, `المحدد: ${formatNumber(selectedCount, ar)}`)
                  : t('Details', 'التفاصيل')}
              </h3>

              <div className="fb-detail-icon">
                {detailEntry ? <ShellIcon entry={detailEntry} size={64} showGlyph={false} /> : null}
              </div>

              <div className="fb-detail-text">
                {selectedCount === 0 ? (
                  <div>{t('Select an item to see its details.', 'حدد عنصرًا لعرض تفاصيله.')}</div>
                ) : detailEntry ? (
                  <>
                    <div className="fb-detail-name">{detailEntry.name}</div>
                    <div className="fb-detail-field">
                      <span>
                        {detailEntry.isDir && detailEntry.isReparse
                          ? t('Linked folder size', 'حجم المجلد المرتبط')
                          : t('Size', 'الحجم')}
                        :{' '}
                      </span>
                      <bdi dir="ltr">{detailSizeText}</bdi>
                    </div>
                    {detailLinkUnavailable ? (
                      <div className="fb-detail-note">
                        {t('The linked folder size is unavailable.', 'تعذّر حساب حجم المجلد المرتبط.')}
                      </div>
                    ) : null}
                    <div className="fb-detail-field">
                      <span>{t('Type', 'النوع')}: </span>
                      <bdi dir="auto">{typeLabel(detailEntry, t)}</bdi>
                    </div>
                    <div className="fb-detail-field">
                      <span>{t('Created', 'الإنشاء')}: </span>
                      <bdi dir="ltr">{formatModified(detailEntry.created, ar)}</bdi>
                    </div>
                    <div className="fb-detail-field">
                      <span>{t('Modified', 'التعديل')}: </span>
                      <bdi dir="ltr">{formatModified(detailEntry.modified, ar)}</bdi>
                    </div>
                  </>
                ) : (
                  <>
                    <div>
                      {t(
                        `${formatNumber(selectedCount, ar)} selected · ${formatNumber(selectedStats.files, ar)} files · ${formatNumber(selectedStats.folders, ar)} folders`,
                        `التحديد: ${formatNumber(selectedCount, ar)} · ملفات: ${formatNumber(selectedStats.files, ar)} · مجلدات: ${formatNumber(selectedStats.folders, ar)}`,
                      )}
                    </div>
                    <div className="fb-detail-field">
                      <span>{t('Known size', 'الحجم المعروف')}: </span>
                      <bdi dir="ltr">{formatBinarySize(selectedStats.known)}</bdi>
                    </div>
                    {selectedStats.calculating > 0 ? (
                      <div className="fb-detail-note">{t('Calculating size…', 'جارٍ حساب الحجم…')}</div>
                    ) : selectedStats.unknown > 0 ? (
                      <div className="fb-detail-note">
                        {t(
                          'Some selected sizes are unknown or partial; the total shown includes known bytes only.',
                          'بعض الأحجام غير معروفة أو غير مكتملة؛ الإجمالي يشمل الأحجام المعروفة فقط.',
                        )}
                      </div>
                    ) : null}
                  </>
                )}
              </div>

              <div className="fb-detail-path" dir="ltr">{detailEntry?.path ?? ''}</div>

              <button
                type="button"
                className="fb-detail-btn fb-detail-copy"
                disabled={selectedCount === 0}
                onClick={copySelectedPaths}
              >
                {t('Copy path', 'انسخ المسار')}
              </button>
              <button
                type="button"
                className="fb-detail-btn fb-detail-primary"
                disabled={selectedCount === 0}
                onClick={openSelectedLocations}
              >
                {t('Open location', 'افتح الموقع')}
              </button>
              <button
                type="button"
                className="fb-detail-btn fb-detail-size"
                disabled={selectedDirs.length === 0 || sizeBusy !== null}
                onClick={() => void calculateSelectedDirs()}
              >
                {t('Calculate folder size', 'احسب حجم المجلد')}
              </button>
              {sizeBusy !== null ? <div className="fb-detail-progress" aria-hidden="true" /> : null}
            </div>
          </aside>
        ) : null}
      </div>

      <div className="fb-footer" ref={footerRef}>
        <div className="fb-status" ref={statusRef}>
          <span>
            {t(`${formatNumber(filtered.length, ar)} items`, `العناصر: ${formatNumber(filtered.length, ar)}`)}
            {' · '}
            {t(`${formatNumber(selectedCount, ar)} selected`, `المحدد: ${formatNumber(selectedCount, ar)}`)}
            {' · '}
            {oneLink ? t('Linked folder size', 'حجم المجلد المرتبط') : t('Known size', 'الحجم المعروف')}:{' '}
            <bdi dir="ltr">{oneLink && detailEntry ? displaySize(detailEntry) : formatBinarySize(selectedStats.known)}</bdi>
            {selectedStats.calculating > 0
              ? ` · ${t('Calculating size…', 'جارٍ حساب الحجم…')}`
              : selectedStats.unknown > 0
                ? ` · ${t(
                    'Some selected sizes are unknown or partial; the total shown includes known bytes only.',
                    'بعض الأحجام غير معروفة أو غير مكتملة؛ الإجمالي يشمل الأحجام المعروفة فقط.',
                  )}`
                : ''}
          </span>
        </div>
        <div className={`fb-hints${hintsFit ? '' : ' fb-hints-hidden'}`} ref={hintsRef} aria-hidden={!hintsFit}>
          <span className="fb-hint">
            <kbd className="fb-kbd">Ctrl+Click</kbd>
            <span>{t('select multiple', 'تحديد متعدد')}</span>
          </span>
          <span className="fb-hint-dot" aria-hidden="true"> · </span>
          <span className="fb-hint">
            <kbd className="fb-kbd">Shift+Click</kbd>
            <span>{t('select range', 'تحديد نطاق')}</span>
          </span>
          <span className="fb-hint-dot" aria-hidden="true"> · </span>
          <span className="fb-hint">
            <kbd className="fb-kbd">Ctrl+A</kbd>
            <span>{t('select all', 'تحديد الكل')}</span>
          </span>
        </div>
      </div>

      {confirmDelete ? (
        <Modal
          title={confirmDelete.permanent ? t('Delete permanently?', 'حذف نهائي؟') : t('Move to Recycle Bin?', 'نقل إلى سلة المحذوفات؟')}
          subtitle={t(`${formatNumber(confirmDelete.paths.length, ar)} item(s)`, `${formatNumber(confirmDelete.paths.length, ar)} عنصر`)}
          icon={confirmDelete.permanent ? 'warning' : 'recycle'}
          size="sm"
          onClose={() => {
            if (!deleting) setConfirmDelete(null);
          }}
          dismissable={!deleting}
          footer={
            <>
              <button className="btn btn-secondary" onClick={() => setConfirmDelete(null)} disabled={deleting}>
                {t('Cancel', 'إلغاء')}
              </button>
              <button className={confirmDelete.permanent ? 'btn btn-danger' : 'btn btn-primary'} onClick={runDelete} disabled={deleting}>
                {deleting ? <Spinner size={16} /> : <Icon name={confirmDelete.permanent ? 'trash' : 'recycle'} size={16} />}
                <span>
                  {deleting
                    ? t('Deleting…', 'جارٍ الحذف…')
                    : confirmDelete.permanent
                      ? t('Delete permanently', 'حذف نهائي')
                      : t('Move to Recycle Bin', 'نقل إلى سلة المحذوفات')}
                </span>
              </button>
            </>
          }
        >
          <div className={`confirm-warning ${confirmDelete.permanent ? '' : 'soft'}`}>
            <Icon name={confirmDelete.permanent ? 'warning' : 'info'} size={18} />
            <span>
              {confirmDelete.permanent
                ? t('These items bypass the Recycle Bin and cannot be recovered. Protected system locations and links are always refused.', 'تتجاوز هذه العناصر سلة المحذوفات ولا يمكن استعادتها. تُرفض مواقع النظام المحمية والروابط دائمًا.')
                : t('The items are moved to the Windows Recycle Bin and can be restored from there until it is emptied.', 'تُنقل العناصر إلى سلة محذوفات ويندوز ويمكن استعادتها منها إلى أن تُفرغ.')}
            </span>
          </div>
          <ul className="permanent-list">
            {confirmDelete.paths.slice(0, 10).map((p) => (
              <li key={p} className="mono" dir="ltr">{p}</li>
            ))}
            {confirmDelete.paths.length > 10 ? (
              <li className="dim-cell">… {t(`and ${confirmDelete.paths.length - 10} more`, `و${confirmDelete.paths.length - 10} أخرى`)}</li>
            ) : null}
          </ul>
          {deleteResults && deleteResults.some((r) => !r.success) ? (
            <div className="cleanup-failures">
              <strong>{t('Some items could not be deleted', 'تعذر حذف بعض العناصر')}</strong>
              <ul>
                {deleteResults
                  .filter((r) => !r.success)
                  .map((r) => (
                    <li key={r.path}>
                      <span className="mono wrap" dir="ltr">{r.path}</span>
                      <span>{r.error}</span>
                    </li>
                  ))}
              </ul>
            </div>
          ) : null}
        </Modal>
      ) : null}
    </div>
  );
}
