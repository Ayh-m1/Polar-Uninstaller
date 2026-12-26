import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import type { RefObject } from 'react';
import { listen } from '@tauri-apps/api/event';
import { api } from '../api';
import { useApp } from '../context';
import { EASE_OUT, effectsAllowed } from '../effects';
import { formatBytes } from '../format';
import { hexRgb } from '../themes';
import { Icon } from '../icons';
import { ProgramIcon, useProgramIcon, useProgramSizes } from '../ProgramIcon';
import { Modal, Spinner, ToggleRow } from '../ui';
import type {
  ActionResult,
  CleanupOutcome,
  LeftoverItem,
  ProcessInfo,
  Program,
  ProgramIconResult,
  UninstallOutcome,
  UninstallProgress,
} from '../types';

type SortKey = 'name' | 'sizeDesc' | 'sizeAsc';
type Filter = 'all' | 'programs' | 'games';
type Method = 'Unavailable' | 'Games' | 'Deep';

interface SmartDecision {
  method: Method;
  reason: string;
}

interface OperationState {
  program: Program;
  phase: 'confirm' | 'running' | 'result';
  outcome?: UninstallOutcome;
  cleanup?: CleanupOutcome | null;
  busy?: boolean;
  rechecking?: boolean;
  processes?: ProcessInfo[];
  closingProcesses?: boolean;
  scanned?: boolean;
  progress?: UninstallProgress;
}

interface BatchResult {
  program: Program;
  verified: boolean;
  message: string;
  leftovers: number;
}

interface BatchState {
  mode: 'deep' | 'games';
  programs: Program[];
  phase: 'confirm' | 'running' | 'done';
  results: BatchResult[];
  current: string;
}

interface GestureMods {
  ctrlKey: boolean;
  metaKey: boolean;
  shiftKey: boolean;
}

interface RectBox {
  x: number;
  y: number;
  w: number;
  h: number;
}

interface OpenPanelState {
  id: string;
  from: RectBox;
  to: RectBox;
}

/* ==========================================================================
   WPF SmartUninstallSelectionService (read-only capability selection)
   ========================================================================== */

function numericId(value: string): boolean {
  return value.length > 0 && value !== '0' && /^[0-9]+$/.test(value);
}

function isStorePackage(program: Program): boolean {
  return Boolean(program.isStore) || program.source === 'Microsoft Store' || Boolean(program.packageFullName);
}

function hasRegisteredCommand(program: Program): boolean {
  return Boolean(program.uninstall && program.uninstall.trim().length > 0);
}

function isVerifiedSteamGame(program: Program): boolean {
  const id = program.identifier ?? '';
  if (!id.toLowerCase().startsWith('steam:')) return false;
  return numericId(id.slice(6));
}

function isPolarOwned(program: Program): boolean {
  const name = (program.name || '').trim().toLowerCase();
  if (name === 'polar uninstaller' || name.startsWith('polar uninstaller ')) return true;
  const location = (program.location || '').toLowerCase();
  const identifier = (program.identifier || '').toLowerCase();
  return location.includes('polar-uninstaller') || identifier.includes('com.ayhm.polaruninstaller');
}

function evaluateSmart(program: Program, ar: boolean): SmartDecision {
  const L = (en: string, arabic: string) => (ar ? arabic : en);
  if (isPolarOwned(program)) {
    return { method: 'Unavailable', reason: L('Polar cannot remove its own installation here.', 'لا يمكن إزالة تثبيت Polar من هنا.') };
  }
  const id = program.identifier ?? '';
  const store = isStorePackage(program);
  const command = hasRegisteredCommand(program);
  const location = (program.location ?? '').trim();

  if (program.isGame) {
    if (store) {
      return {
        method: 'Games',
        reason: L(
          'Microsoft Store game: Polar removes this exact installed package through Windows package management, then verifies it is gone. Personal files and saves outside the package are preserved.',
          'لعبة Microsoft Store: يزيل Polar هذه الحزمة المثبتة تحديدًا عبر إدارة حزم Windows ثم يتحقق من زوالها. تُحفظ الملفات الشخصية وبيانات الحفظ خارج الحزمة.',
        ),
      };
    }
    if (command) {
      return {
        method: 'Games',
        reason: L("Run this game's registered official uninstaller; confirmation may be required.", 'تشغيل المزيل الرسمي المسجل لهذه اللعبة؛ قد يُطلب التأكيد.'),
      };
    }
    if (id.toLowerCase().startsWith('steam:') && numericId(id.slice(6))) {
      return {
        method: 'Games',
        reason: L("Open Steam's uninstall dialog for the selected App ID.", 'افتح نافذة إزالة Steam لمعرّف التطبيق المحدد.'),
      };
    }
    if (id.toLowerCase().startsWith('ubisoft:') && numericId(id.slice(8))) {
      return {
        method: 'Games',
        reason: L("Open Ubisoft Connect's uninstall dialog for this exact game ID.", 'افتح نافذة إزالة Ubisoft Connect لمعرّف اللعبة المحدد.'),
      };
    }
    if (id.toLowerCase().startsWith('gog:') && numericId(id.slice(4)) && location.length > 0) {
      return {
        method: 'Games',
        reason: L(
          "Run this game's verified GOG payload uninstaller for this installation.",
          'تشغيل أداة إزالة GOG المتحقق منها داخل مجلد اللعبة لهذا التثبيت.',
        ),
      };
    }
    return {
      method: 'Unavailable',
      reason: L(
        'No verified game uninstall route is available. Direct deletion is blocked to protect launcher records, shared files and saves.',
        'لا يتوفر مسار إزالة متحقق منه لهذه اللعبة. الحذف المباشر محظور لحماية سجلات اللانشر والملفات المشتركة والحفظ.',
      ),
    };
  }

  if (store) {
    return {
      method: 'Deep',
      reason: L(
        'Microsoft Store app: Deep Uninstall removes this exact installed package through Windows package management, then verifies it is gone. Files outside the package are preserved.',
        'تطبيق Microsoft Store: تُزيل الإزالة العميقة هذه الحزمة المثبتة تحديدًا عبر إدارة حزم Windows ثم تتحقق من زوالها. تُحفظ الملفات خارج الحزمة.',
      ),
    };
  }
  if (!command) {
    if (location.length === 0) {
      return {
        method: 'Deep',
        reason: L(
          'The registered uninstaller and the installation payload are missing. Deep Uninstall backs up and removes this exact uninstall registration without deleting any file.',
          'مزيل التثبيت المسجل وملفات التثبيت مفقودة. تنسخ الإزالة العميقة تسجيل إلغاء التثبيت المطابق احتياطيًا وتزيله دون حذف أي ملف.',
        ),
      };
    }
    return {
      method: 'Deep',
      reason: L(
        'No supported registered uninstaller was found. Deep Uninstall closes the app processes, directly removes the verified installation files while preserving saves and personal settings, then cleans eligible leftovers.',
        'لم يُعثر على مزيل مسجل مدعوم. تُغلق الإزالة العميقة عمليات التطبيق، وتحذف ملفات التثبيت المتحقق منها مباشرة مع الحفاظ على الحفظ والإعدادات الشخصية، ثم تنظّف البقايا المؤهلة.',
      ),
    };
  }
  return {
    method: 'Deep',
    reason: L(
      'Deep Uninstall closes the app processes, runs the registered official uninstaller, verifies removal, removes remaining installation files while preserving personal data, then cleans eligible leftovers automatically.',
      'تُغلق الإزالة العميقة عمليات التطبيق، وتشغّل المزيل الرسمي المسجل، وتتحقق من الإزالة، وتحذف ملفات التثبيت المتبقية مع الحفاظ على البيانات الشخصية، ثم تنظّف البقايا المؤهلة تلقائيًا.',
    ),
  };
}

function normalizePath(value: string): string {
  return (value ?? '').trim().replace(/\//g, '\\').replace(/\\+$/g, '').toLowerCase();
}

/** WPF DeepUninstallerView.HasSharedSelection. */
function hasSharedSelection(selected: Program[], all: Program[]): boolean {
  return selected.some((program) => {
    const name = (program.name || '').trim().toLowerCase();
    if (name === 'adobe creative cloud' || name === 'apple mobile device support') return true;
    const publisher = (program.publisher || '').toLowerCase();
    if (publisher.includes('riot') && /(vanguard|anti-cheat|anticheat|riot client|rclient)/.test(name)) return true;
    const location = normalizePath(program.location);
    return location.length > 0 && all.some((other) => other.id !== program.id && normalizePath(other.location) === location);
  });
}

/** WPF IconWash: a linear wash of the icon's dominant tone (or the accent when there is no icon). */
function washGradient(icon: ProgramIconResult | undefined, accentHex: string): string {
  const hasIcon = Boolean(icon?.dataUrl && icon.tone);
  const colour = hasIcon ? icon!.tone! : accentHex;
  const strength = hasIcon ? 105 : 34;
  const rgb = hexRgb(colour);
  return `linear-gradient(180deg, rgba(${rgb}, ${(strength / 255).toFixed(4)}) 0%, rgba(${rgb}, ${(8 / 255).toFixed(4)}) 100%)`;
}

function normalizeSort(raw: string | null): SortKey {
  switch ((raw || '').toLowerCase()) {
    case 'sizedesc':
    case 'largest':
      return 'sizeDesc';
    case 'sizeasc':
    case 'smallest':
      return 'sizeAsc';
    default:
      return 'name';
  }
}

function CheckBox({
  checked,
  label,
  onToggle,
}: {
  checked: boolean;
  label: string;
  onToggle: () => void;
}) {
  return (
    <button
      type="button"
      role="checkbox"
      aria-checked={checked}
      aria-label={label}
      className={`deep-check${checked ? ' is-checked' : ''}`}
      onMouseDown={(event) => event.stopPropagation()}
      onClick={(event) => {
        event.preventDefault();
        event.stopPropagation();
        onToggle();
      }}
    >
      {checked ? <span className="deep-check-tick">✓</span> : null}
    </button>
  );
}

/* ---------- WPF CardTemplate (TilePanel tile) ---------- */

function DeepCard({
  program,
  size,
  picked,
  label,
  accentHex,
  onClick,
  onToggle,
  register,
}: {
  program: Program;
  size: number | null;
  picked: boolean;
  label: string;
  accentHex: string;
  onClick: (program: Program, event: GestureMods, source: HTMLElement) => void;
  onToggle: (program: Program) => void;
  register: (id: string, el: HTMLElement | null) => void;
}) {
  const { ar } = useApp();
  const icon = useProgramIcon(program);
  const sizeText = size !== null ? formatBytes(size, ar) : '—';
  return (
    <div className="deep-card-tile">
      <article
        ref={(el) => register(program.id, el)}
        className={`deep-card${picked ? ' is-selected' : ''}`}
        tabIndex={0}
        aria-label={program.name}
        onClick={(event) => onClick(program, event, event.currentTarget)}
        onKeyDown={(event) => {
          if (event.key === 'Enter' || event.key === ' ') {
            event.preventDefault();
            onClick(program, event, event.currentTarget);
          }
        }}
      >
        <span className="deep-card-wash" aria-hidden="true" style={{ background: washGradient(icon, accentHex) }} />
        <div className="deep-card-content">
          <div className="deep-card-top">
            <ProgramIcon program={program} size={60} />
            <CheckBox checked={picked} label={label} onToggle={() => onToggle(program)} />
          </div>
          <div className="deep-card-names">
            <span className="deep-name" dir="auto" title={program.name}>
              {program.name || '—'}
            </span>
            <span className="deep-publisher" dir="auto" title={program.publisher || '—'}>
              {program.publisher || '—'}
            </span>
          </div>
          <div className="deep-card-size">
            <bdi dir="ltr">{sizeText}</bdi>
          </div>
        </div>
      </article>
    </div>
  );
}

/* ---------- WPF RowTemplate (list view) ---------- */

function DeepRow({
  program,
  size,
  picked,
  label,
  onClick,
  onToggle,
}: {
  program: Program;
  size: number | null;
  picked: boolean;
  label: string;
  onClick: (program: Program, event: GestureMods) => void;
  onToggle: (program: Program) => void;
}) {
  const { ar } = useApp();
  const version = (program.version || '').trim() || '—';
  const publisher = (program.publisher || '').trim() || '—';
  const location = (program.location || '').trim() || '—';
  const sizeText = size !== null ? formatBytes(size, ar) : '—';
  return (
    <div
      role="option"
      aria-selected={picked}
      tabIndex={0}
      className={`deep-row${picked ? ' is-selected' : ''}`}
      onClick={(event) => onClick(program, event)}
      onKeyDown={(event) => {
        if (event.key === 'Enter') {
          event.preventDefault();
          onClick(program, event);
        }
      }}
    >
      <span className="deep-row-icon">
        <ProgramIcon program={program} size={40} />
      </span>
      <span className="deep-row-name" dir="auto" title={program.name}>
        {program.name || '—'}
      </span>
      <span className="deep-row-meta">
        <span className="deep-row-version" title={version}>
          <bdi dir="ltr">{version}</bdi>
        </span>
        <span className="deep-row-location" title={location}>
          <bdi dir="ltr">{location}</bdi>
        </span>
      </span>
      <span className="deep-row-publisher" dir="auto" title={publisher}>
        {publisher}
      </span>
      <span className="deep-row-size" title={sizeText}>
        <bdi dir="ltr">{sizeText}</bdi>
      </span>
      <span className="deep-row-check">
        <CheckBox checked={picked} label={label} onToggle={() => onToggle(program)} />
      </span>
    </div>
  );
}

/* ---------- WPF OpenLayer panel content ---------- */

function PanelContent({
  program,
  size,
  ar,
  accentHex,
  t,
  deepEnabled,
  gamesEnabled,
  deepTip,
  gamesTip,
  onDeep,
  onGames,
  onClose,
  contentRef,
}: {
  program: Program;
  size: number | null;
  ar: boolean;
  accentHex: string;
  t: (en: string, arText: string) => string;
  deepEnabled: boolean;
  gamesEnabled: boolean;
  deepTip: string;
  gamesTip: string;
  onDeep: () => void;
  onGames: () => void;
  onClose: () => void;
  contentRef: RefObject<HTMLDivElement | null>;
}) {
  const icon = useProgramIcon(program);
  const sizeText = size !== null ? formatBytes(size, ar) : '—';
  const facts: { label: string; value: string; location?: boolean }[] = [
    { label: t('Size', 'الحجم'), value: sizeText },
    { label: t('Version', 'الإصدار'), value: (program.version || '').trim() || '—' },
    { label: t('Publisher', 'الناشر'), value: (program.publisher || '').trim() || '—' },
    { label: t('Location', 'المكان'), value: (program.location || '').trim() || '—', location: true },
  ];
  return (
    <>
      <span className="deep-panel-wash" aria-hidden="true" style={{ background: washGradient(icon, accentHex) }} />
      <div className="deep-panel-content" ref={contentRef}>
        <div className="deep-panel-top">
          <ProgramIcon program={program} size={76} />
          <button
            type="button"
            className="deep-panel-close"
            onClick={onClose}
            title={t('Close', 'إغلاق')}
            aria-label={t('Close', 'إغلاق')}
          >
            ×
          </button>
        </div>
        <div className="deep-panel-name" dir="auto" title={program.name}>
          {program.name || '—'}
        </div>
        <div className="deep-panel-facts">
          {facts.map((fact) => (
            <div className="deep-panel-fact" key={fact.label}>
              <span className="deep-fact-label">{fact.label}</span>
              <span className={`deep-fact-value${fact.location ? ' is-location' : ''}`} title={fact.value}>
                <bdi dir="ltr">{fact.value}</bdi>
              </span>
            </div>
          ))}
        </div>
        <div className="deep-panel-actions">
          <button
            type="button"
            className="wpf-calm wpf-calm-primary deep-twin"
            disabled={!deepEnabled}
            title={deepTip || undefined}
            onClick={onDeep}
          >
            {t('Deep Uninstall', 'الإزالة العميقة')}
          </button>
          <button
            type="button"
            className="wpf-calm deep-twin"
            disabled={!gamesEnabled}
            title={gamesTip || undefined}
            onClick={onGames}
          >
            {t('Games Uninstall', 'إزالة الألعاب')}
          </button>
        </div>
      </div>
    </>
  );
}

/* ==========================================================================
   Deep Uninstaller page
   ========================================================================== */

export default function Uninstaller() {
  const { t, ar, settings, updateSettings, log, toast, openModal, setOperationActive } = useApp();
  const [programs, setPrograms] = useState<Program[] | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [query, setQuery] = useState('');
  const [filter, setFilter] = useState<Filter>('all');
  const [op, setOp] = useState<OperationState | null>(null);
  const [, setQuarantineCount] = useState(0);
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [quarantineCopy, setQuarantineCopy] = useState(true);
  const [picked, setPicked] = useState<Set<string>>(new Set());
  const [batch, setBatch] = useState<BatchState | null>(null);
  const [openPanel, setOpenPanel] = useState<OpenPanelState | null>(null);
  const anchorRef = useRef<string | null>(null);
  const openPanelRef = useRef<OpenPanelState | null>(null);
  openPanelRef.current = openPanel;
  const closingRef = useRef(false);
  const panelRef = useRef<HTMLDivElement | null>(null);
  const panelContentRef = useRef<HTMLDivElement | null>(null);
  const layerRef = useRef<HTMLDivElement | null>(null);
  const cardElsRef = useRef<Map<string, HTMLElement>>(new Map());
  const scrollRef = useRef<HTMLDivElement | null>(null);
  const lastScrollTopRef = useRef(0);

  const sort = normalizeSort(settings.deepUninstallerSort);
  const cards = settings.programCards;
  const accentHex = getComputedStyle(document.documentElement).getPropertyValue('--wpf-accent').trim() || '#E3C15A';

  const refreshQuarantineCount = useCallback(() => {
    api.listQuarantine().then((list) => setQuarantineCount(list.length)).catch(() => undefined);
  }, []);

  const load = useCallback(
    async (force = false) => {
      setLoading(true);
      setError(null);
      try {
        const list = await api.scanInventory(force);
        setPrograms(list);
        if (force) log('INFO', `Application scan completed: ${list.length} entries.`);
      } catch (e) {
        const message = e instanceof Error ? e.message : String(e);
        setError(message);
        log('ERROR', `Application inventory failed: ${message}`);
      } finally {
        setLoading(false);
      }
    },
    [log],
  );

  useEffect(() => {
    refreshQuarantineCount();
    load(false);
  }, [load, refreshQuarantineCount]);

  // WPF IsOperationActive = busy || batchActive: no page change or notice meanwhile.
  useEffect(() => {
    const active = op !== null || batch !== null || loading;
    setOperationActive(active);
    return () => setOperationActive(false);
  }, [op, batch, loading, setOperationActive]);

  // Keep only picked programs that still exist after a refresh.
  useEffect(() => {
    if (!programs) return;
    setPicked((prev) => {
      if (prev.size === 0) return prev;
      const existing = new Set(programs.map((p) => p.id));
      const next = new Set([...prev].filter((id) => existing.has(id)));
      return next.size === prev.size ? prev : next;
    });
  }, [programs]);

  useEffect(() => {
    if (op?.phase !== 'running') return;
    let unlisten: (() => void) | null = null;
    let disposed = false;
    listen<UninstallProgress>('uninstall-progress', (event) => {
      const payload = event.payload;
      if (!payload || typeof payload.stage !== 'string') return;
      setOp((current) =>
        current && current.phase === 'running' && current.program.id === payload.programId
          ? { ...current, progress: payload }
          : current,
      );
    })
      .then((fn) => {
        if (disposed) fn();
        else unlisten = fn;
      })
      .catch(() => undefined);
    return () => {
      disposed = true;
      unlisten?.();
    };
  }, [op?.phase, op?.program.id]);

  // Lazy size measurement for rows/cards without a registry EstimatedSize.
  const sizeOverrides = useProgramSizes(programs);
  const sizeOf = useCallback(
    (program: Program): number | null => {
      if (program.sizeBytes !== null && program.sizeBytes !== undefined && program.sizeBytes > 0) return program.sizeBytes;
      const measured = sizeOverrides[program.id];
      return measured === undefined ? null : measured;
    },
    [sizeOverrides],
  );

  const byName = useCallback(
    (a: Program, b: Program) => a.name.localeCompare(b.name, ar ? 'ar' : 'en', { sensitivity: 'base' }),
    [ar],
  );

  const filtered = useMemo(() => {
    let list = [...(programs ?? [])];
    if (filter === 'games') list = list.filter((p) => p.isGame);
    if (filter === 'programs') list = list.filter((p) => !p.isGame);
    const q = query.trim().toLowerCase();
    if (q) {
      // WPF FilterCard: Name or Details (publisher · version · size · source).
      list = list.filter((p) =>
        [p.name, p.publisher, p.version, p.source].filter(Boolean).some((value) => value.toLowerCase().includes(q)),
      );
    }
    switch (sort) {
      case 'sizeDesc':
        list.sort((a, b) => {
          const x = sizeOf(a);
          const y = sizeOf(b);
          if (x === null && y === null) return byName(a, b);
          if (x === null) return 1;
          if (y === null) return -1;
          return y - x || byName(a, b);
        });
        break;
      case 'sizeAsc':
        list.sort((a, b) => {
          const x = sizeOf(a);
          const y = sizeOf(b);
          if (x === null && y === null) return byName(a, b);
          if (x === null) return 1;
          if (y === null) return -1;
          return x - y || byName(a, b);
        });
        break;
      default:
        list.sort(byName);
    }
    return list;
  }, [programs, filter, query, sort, byName, sizeOf]);

  const visibleIds = useMemo(() => new Set(filtered.map((p) => p.id)), [filtered]);

  // WPF RefreshFilter drops hidden selections and the hidden anchor.
  useEffect(() => {
    if (!programs) return;
    setPicked((prev) => {
      if (prev.size === 0) return prev;
      const next = new Set([...prev].filter((id) => visibleIds.has(id)));
      return next.size === prev.size ? prev : next;
    });
    if (anchorRef.current && !visibleIds.has(anchorRef.current)) anchorRef.current = null;
  }, [visibleIds, programs]);

  // WPF UpdateActions: controls are disabled while busy / batch active / refreshing.
  const locked = loading || Boolean(batch) || op !== null;

  const pickedVisible = useMemo(() => filtered.filter((p) => picked.has(p.id)), [filtered, picked]);
  const pickedCount = pickedVisible.length;

  const decisions = useMemo(() => {
    const map = new Map<string, SmartDecision>();
    for (const program of pickedVisible) map.set(program.id, evaluateSmart(program, ar));
    return map;
  }, [pickedVisible, ar]);

  const singleDecision = pickedCount === 1 ? decisions.get(pickedVisible[0].id) ?? null : null;
  const batchHint = t(
    'Runs selected compatible items in sequence; unsupported items are skipped.',
    'تُزال العناصر المحددة المناسبة بالتتابع، وتُتجاوز العناصر غير المدعومة.',
  );

  let deepEnabled = false;
  let gamesEnabled = false;
  let deepTip = '';
  let gamesTip = '';
  if (!locked && pickedCount > 0) {
    if (pickedCount === 1 && singleDecision) {
      deepEnabled = singleDecision.method === 'Deep';
      gamesEnabled = singleDecision.method === 'Games';
      deepTip =
        singleDecision.method === 'Deep'
          ? singleDecision.reason
          : t('This method is not appropriate. ', 'هذه الطريقة غير مناسبة. ') + singleDecision.reason;
      gamesTip =
        singleDecision.method === 'Games'
          ? singleDecision.reason
          : t('This method is not appropriate. ', 'هذه الطريقة غير مناسبة. ') + singleDecision.reason;
    } else {
      const list = [...decisions.values()];
      deepEnabled = list.some((d) => d.method === 'Deep');
      gamesEnabled = list.some((d) => d.method === 'Games');
      deepTip = batchHint;
      gamesTip = batchHint;
    }
  }

  const singleProgram = pickedCount === 1 ? pickedVisible[0] : null;
  const steamId = singleProgram && isVerifiedSteamGame(singleProgram) ? singleProgram.identifier.slice(6) : null;

  /* ---------------- selection gestures (WPF DeepUninstallerView.Selection) ---------------- */

  const selectionAllows = useCallback(
    (program: Program): boolean => pickedVisible.length === 0 || pickedVisible[0].isGame === program.isGame,
    [pickedVisible],
  );

  const toggleCheckbox = useCallback(
    (program: Program) => {
      if (locked) return;
      if (!selectionAllows(program)) {
        // WPF plain checkbox press on an incompatible card replaces the selection with it.
        anchorRef.current = program.id;
        setPicked(new Set([program.id]));
        return;
      }
      anchorRef.current = program.id;
      setPicked((prev) => {
        const next = new Set(prev);
        if (next.has(program.id)) next.delete(program.id);
        else next.add(program.id);
        return next;
      });
    },
    [locked, selectionAllows],
  );

  const applyGesture = useCallback(
    (program: Program, ctrl: boolean, shift: boolean) => {
      if (locked) return;
      if (ctrl || shift) {
        if (!selectionAllows(program)) return;
        if (!shift) {
          anchorRef.current = program.id;
          setPicked((prev) => {
            const next = new Set(prev);
            if (next.has(program.id)) next.delete(program.id);
            else next.add(program.id);
            return next;
          });
          return;
        }
        const selectedKind: boolean | null = pickedVisible.length > 0 ? pickedVisible[0].isGame : null;
        const end = filtered.findIndex((p) => p.id === program.id);
        if (end < 0) return;
        let start = anchorRef.current ? filtered.findIndex((p) => p.id === anchorRef.current) : -1;
        if (start < 0) {
          anchorRef.current = program.id;
          start = end;
        }
        const low = Math.min(start, end);
        const high = Math.max(start, end);
        let candidates = filtered.slice(low, high + 1);
        if (selectedKind !== null) candidates = candidates.filter((p) => p.isGame === selectedKind);
        const eligible = candidates.filter((p) => evaluateSmart(p, ar).method !== 'Unavailable');
        if (eligible.length === 0 && selectedKind !== null) return;
        const kind = selectedKind ?? (eligible.length > 0 ? eligible[0].isGame : null);
        if (kind === null) return;
        const next = new Set(ctrl ? picked : []);
        for (const item of eligible) if (item.isGame === kind) next.add(item.id);
        setPicked(next);
        return;
      }
      // Plain click selects this card alone (already-selected single keeps the selection).
      anchorRef.current = program.id;
      if (picked.size === 1 && picked.has(program.id) && pickedVisible.length === 1) return;
      setPicked(new Set([program.id]));
    },
    [locked, selectionAllows, pickedVisible, filtered, ar, picked],
  );

  /* ---------------- WPF card panel (OpenLayer) ---------------- */

  const closePanel = useCallback(() => {
    const panel = panelRef.current;
    if (!panel || closingRef.current) {
      openPanelRef.current = null;
      setOpenPanel(null);
      return;
    }
    closingRef.current = true;
    panel.style.pointerEvents = 'none';
    const finish = () => {
      closingRef.current = false;
      openPanelRef.current = null;
      setOpenPanel(null);
    };
    if (effectsAllowed()) {
      panel.animate([{ opacity: 1 }, { opacity: 0 }], { duration: 140, easing: EASE_OUT });
      window.setTimeout(finish, 160);
    } else {
      finish();
    }
  }, []);

  const openCardFor = useCallback(
    (program: Program, source: HTMLElement | null) => {
      if (!cards || locked) return;
      const layer = layerRef.current;
      const sourceEl = source ?? cardElsRef.current.get(program.id) ?? null;
      if (!layer || !sourceEl) return;
      const layerRect = layer.getBoundingClientRect();
      if (layerRect.width < 260 || layerRect.height < 200) return;
      if (openPanelRef.current?.id === program.id) return;
      if (openPanelRef.current) {
        // WPF CloseCard before opening another panel; reuse the owner state instead of fading twice.
        setOpenPanel(null);
      }
      const rect = sourceEl.getBoundingClientRect();
      const from: RectBox = {
        x: rect.left - layerRect.left,
        y: rect.top - layerRect.top,
        w: Math.max(1, rect.width),
        h: Math.max(1, rect.height),
      };
      const width = Math.min(480, layerRect.width);
      const height = Math.min(344, layerRect.height);
      const to: RectBox = {
        x: Math.min(Math.max(from.x + (from.w - width) / 2, 0), layerRect.width - width),
        y: Math.min(Math.max(from.y + (from.h - height) / 2, 0), layerRect.height - height),
        w: width,
        h: height,
      };
      closingRef.current = false;
      setOpenPanel({ id: program.id, from, to });
    },
    [cards, locked],
  );

  // Expand the panel out of the source card (WPF Motion.Expand: 320 ms cubic ease-out).
  useLayoutEffect(() => {
    if (!openPanel) return;
    const panel = panelRef.current;
    if (!panel) return;
    if (!effectsAllowed()) return;
    const { from, to } = openPanel;
    panel.animate(
      [
        { left: `${from.x}px`, top: `${from.y}px`, width: `${from.w}px`, height: `${from.h}px` },
        { left: `${to.x}px`, top: `${to.y}px`, width: `${to.w}px`, height: `${to.h}px` },
      ],
      { duration: 320, easing: EASE_OUT },
    );
    panelContentRef.current?.animate([{ opacity: 0 }, { opacity: 1 }], {
      duration: 220,
      delay: 120,
      easing: EASE_OUT,
      fill: 'backwards',
    });
  }, [openPanel]);

  // WPF closes the panel when the selection changes, the list is disabled, or its card disappears.
  useEffect(() => {
    if (!openPanel) return;
    const stillValid =
      !locked &&
      cards &&
      picked.size === 1 &&
      picked.has(openPanel.id) &&
      filtered.some((p) => p.id === openPanel.id);
    if (!stillValid) closePanel();
  }, [openPanel, locked, cards, picked, filtered, closePanel]);

  // WPF List.SizeChanged closes the panel.
  useEffect(() => {
    if (!openPanel) return;
    const onResize = () => closePanel();
    window.addEventListener('resize', onResize);
    return () => window.removeEventListener('resize', onResize);
  }, [openPanel, closePanel]);

  const handleCardClick = (program: Program, event: GestureMods, source: HTMLElement) => {
    if (locked) return;
    const ctrl = event.ctrlKey || event.metaKey;
    const shift = event.shiftKey;
    applyGesture(program, ctrl, shift);
    if (!ctrl && !shift) openCardFor(program, source);
  };

  const handleRowClick = (program: Program, event: GestureMods) => {
    if (locked) return;
    applyGesture(program, event.ctrlKey || event.metaKey, event.shiftKey);
  };

  const registerCard = useCallback((id: string, el: HTMLElement | null) => {
    if (el) cardElsRef.current.set(id, el);
    else cardElsRef.current.delete(id);
  }, []);

  const selectEligibleAll = useCallback(() => {
    if (locked) return;
    const selectedKind: boolean | null = pickedVisible.length > 0 ? pickedVisible[0].isGame : null;
    let candidates = filtered;
    if (selectedKind !== null) candidates = candidates.filter((p) => p.isGame === selectedKind);
    const eligible = candidates.filter((p) => evaluateSmart(p, ar).method !== 'Unavailable');
    if (eligible.length === 0 && selectedKind !== null) return;
    const kind = selectedKind ?? (eligible.length > 0 ? eligible[0].isGame : null);
    const next = new Set<string>();
    if (kind !== null) for (const item of eligible) if (item.isGame === kind) next.add(item.id);
    setPicked(next);
  }, [locked, pickedVisible, filtered, ar]);

  const clearSelection = useCallback(() => {
    anchorRef.current = null;
    setPicked(new Set());
  }, []);

  // Keyboard: F1 help, Ctrl+A eligible, Ctrl+D / Esc clear, Shift+arrows range, Enter opens a card.
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'F1') {
        if (op || batch) return;
        event.preventDefault();
        openModal('shortcuts');
        return;
      }
      if (op || batch) return;
      const target = event.target as HTMLElement | null;
      const typing =
        target &&
        (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.tagName === 'SELECT' || target.isContentEditable);
      if (typing || locked) return;
      const ctrl = event.ctrlKey || event.metaKey;
      const key = event.key;
      if (key === 'Escape') {
        if (openPanelRef.current) {
          event.preventDefault();
          closePanel();
          return;
        }
        if (picked.size > 0) {
          event.preventDefault();
          clearSelection();
        }
        return;
      }
      if (ctrl && !event.shiftKey && !event.altKey && key.toLowerCase() === 'a') {
        event.preventDefault();
        selectEligibleAll();
        return;
      }
      if (ctrl && !event.shiftKey && !event.altKey && key.toLowerCase() === 'd') {
        event.preventDefault();
        clearSelection();
        return;
      }
      if (key === 'Enter' && cards && pickedCount === 1 && !openPanelRef.current) {
        const card = pickedVisible[0];
        event.preventDefault();
        openCardFor(card, cardElsRef.current.get(card.id) ?? null);
        return;
      }
      if ((event.shiftKey && !ctrl) && filtered.length > 0 && ['ArrowUp', 'ArrowDown', 'Home', 'End', 'PageUp', 'PageDown'].includes(key)) {
        const active = document.activeElement as HTMLElement | null;
        const activeId = active?.closest('[data-program-id]')?.getAttribute('data-program-id') ?? null;
        const current = activeId ? filtered.findIndex((p) => p.id === activeId) : pickedCount > 0 ? filtered.findIndex((p) => p.id === pickedVisible[pickedVisible.length - 1].id) : -1;
        const columns = cards ? Math.max(1, Math.floor((layerRef.current?.clientWidth ?? 1200) / 241)) : 1;
        const rowsPerPage = cards
          ? Math.max(1, Math.floor((layerRef.current?.clientHeight ?? 600) / 206)) * columns
          : Math.max(1, Math.floor((layerRef.current?.clientHeight ?? 600) / 66));
        let next = current;
        if (key === 'Home') next = 0;
        else if (key === 'End') next = filtered.length - 1;
        else if (key === 'ArrowUp') next = current < 0 ? 0 : current - columns;
        else if (key === 'ArrowDown') next = current < 0 ? 0 : current + columns;
        else if (key === 'PageUp') next = current < 0 ? 0 : current - rowsPerPage;
        else next = current < 0 ? 0 : current + rowsPerPage;
        next = Math.max(0, Math.min(filtered.length - 1, next));
        const card = filtered[next];
        anchorRef.current = anchorRef.current ?? card.id;
        event.preventDefault();
        applyGesture(card, false, true);
        const el = cards ? cardElsRef.current.get(card.id) : scrollRef.current?.querySelector<HTMLElement>(`[data-program-id="${CSS.escape(card.id)}"]`) ?? undefined;
        el?.scrollIntoView({ block: 'nearest' });
        el?.focus({ preventScroll: true });
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [
    op,
    batch,
    openModal,
    locked,
    openPanel,
    picked,
    pickedCount,
    pickedVisible,
    filtered,
    cards,
    ar,
    clearSelection,
    closePanel,
    selectEligibleAll,
    applyGesture,
    openCardFor,
  ]);

  /* ---------------- actions / operation flow ---------------- */

  const sourceKey = (source: string): string => {
    if (source === 'Microsoft Store') return 'store';
    if (source === 'Steam') return 'steam';
    if (source === 'Epic Games') return 'epic';
    if (source === 'Ubisoft') return 'ubisoft';
    if (source === 'EA') return 'ea';
    if (source === 'Battle.net') return 'battlenet';
    if (source === 'Rockstar Games') return 'rockstar';
    if (source === 'GOG') return 'gog';
    if (source === 'Riot Games') return 'riot';
    return 'windows';
  };

  const setSort = (value: SortKey) => updateSettings({ deepUninstallerSort: value });

  const stageLabel = (key: string | undefined): string => {
    switch (key) {
      case 'closing_processes':
        return t('Closing processes that lock the installation…', 'جارٍ إغلاق العمليات التي تقفل ملفات التثبيت…');
      case 'running_uninstaller':
        return t(
          'Running the official uninstaller or launcher removal route…',
          'جارٍ تشغيل أداة الإزالة الرسمية أو مسار الإزالة عبر المشغّل…',
        );
      case 'removing_files':
        return t(
          'Removing remaining installation files (saves and personal settings are preserved)…',
          'جارٍ حذف ملفات التثبيت المتبقية مع الحفاظ على الحفظ والإعدادات الشخصية…',
        );
      case 'verifying':
        return t('Verifying removal…', 'جارٍ التحقق من الإزالة…');
      case 'scanning_leftovers':
        return t(
          'Scanning for leftover files, folders and registry keys…',
          'جارٍ فحص الملفات والمجلدات ومفاتيح التسجيل المتبقية…',
        );
      case 'cleaning_leftovers':
        return t(
          'Backing up and cleaning eligible leftovers automatically…',
          'جارٍ نسخ وتنظيف البقايا المؤهلة تلقائيًا…',
        );
      case 'done':
        return t('Finishing…', 'جارٍ الإنهاء…');
      default:
        return t('Preparing deep removal…', 'جارٍ تحضير الإزالة العميقة…');
    }
  };

  const startUninstall = (program: Program) => {
    setSelected(new Set());
    setQuarantineCopy(true);
    setOp({ program, phase: 'confirm' });
  };

  const runUninstall = async (program: Program) => {
    setOp({ program, phase: 'running' });
    log('INFO', `Uninstall started: ${program.name}`);
    try {
      const outcome = await api.runUninstall(program);
      const closed = outcome.closedProcesses?.length ?? 0;
      const autoCleaned = outcome.cleanup?.items.filter((result) => result.success).length ?? 0;
      log(
        outcome.verified ? 'SUCCESS' : 'WARNING',
        outcome.verified
          ? `${program.name} was removed${outcome.directRemoval ? ' (verified direct removal)' : ''}.${closed ? ` ${closed} process(es) closed.` : ''}${autoCleaned ? ` ${autoCleaned} eligible leftover item(s) cleaned automatically.` : ''} ${outcome.leftovers.items.length} item(s) remain for review.`
          : `Uninstall could not be verified for ${program.name}: ${outcome.message}`,
      );
      let processes: ProcessInfo[] = [];
      if (!outcome.verified) {
        processes = await api.blockingProcesses(program).catch(() => []);
      }
      setSelected(new Set(outcome.leftovers.items.filter((item) => !item.preserved).map((item) => item.id)));
      setOp({ program, phase: 'result', outcome, processes, cleanup: outcome.cleanup ?? undefined });
      refreshQuarantineCount();
      load(true);
    } catch (e) {
      const message = e instanceof Error ? e.message : String(e);
      log('ERROR', `Uninstall failed for ${program.name}: ${message}`);
      setOp({
        program,
        phase: 'result',
        outcome: {
          operationId: '',
          programId: program.id,
          name: program.name,
          status: 'unavailable',
          verified: false,
          message,
          exitCode: null,
          sizeBytes: program.sizeBytes ?? 0,
          historyRecorded: false,
          leftovers: { items: [], totalBytes: 0, scannedAt: new Date().toISOString() },
          attempts: 1,
        },
        processes: [],
      });
    }
  };

  const recheck = async () => {
    if (!op?.outcome) return;
    setOp({ ...op, rechecking: true });
    try {
      const outcome = await api.recheckRemoval(op.program, op.outcome.operationId || undefined);
      log(
        outcome.verified ? 'SUCCESS' : 'WARNING',
        outcome.verified ? `${op.program.name}: re-check confirmed removal.` : `${op.program.name}: re-check still unverified.`,
      );
      const processes = outcome.verified ? [] : await api.blockingProcesses(op.program).catch(() => []);
      setSelected(new Set(outcome.leftovers.items.filter((item) => !item.preserved).map((item) => item.id)));
      setOp({ program: op.program, phase: 'result', outcome, processes });
      if (outcome.verified) {
        toast(t('Removal verified.', 'تم التحقق من الإزالة.'), 'success');
        load(true);
      }
    } catch (e) {
      toast(e instanceof Error ? e.message : String(e), 'error');
    } finally {
      setOp((current) => (current ? { ...current, rechecking: false } : current));
    }
  };

  const closeProcesses = async () => {
    if (!op) return;
    setOp({ ...op, closingProcesses: true });
    try {
      const results = await api.closeBlockingProcesses(op.program);
      const closed = results.filter((r) => r.success).length;
      const failed = results.filter((r) => !r.success);
      log(failed.length ? 'WARNING' : 'INFO', `Closed ${closed} blocking process(es) for ${op.program.name}.`);
      failed.forEach((r) => log('WARNING', `${r.path}: ${r.error ?? 'could not be closed'}`));
      const processes = await api.blockingProcesses(op.program).catch(() => []);
      setOp((current) => (current ? { ...current, processes, closingProcesses: false } : current));
      if (closed > 0) toast(t(`${closed} process(es) closed. Re-check the removal next.`, `تم إغلاق ${closed} عملية. أعد فحص الإزالة الآن.`), 'success');
    } catch (e) {
      setOp((current) => (current ? { ...current, closingProcesses: false } : current));
      toast(e instanceof Error ? e.message : String(e), 'error');
    }
  };

  const scanLeftoversNow = async () => {
    if (!op) return;
    setOp({ ...op, scanned: true, busy: true });
    try {
      const scan = await api.scanLeftovers(op.program);
      setSelected(new Set(scan.items.filter((item) => !item.preserved).map((item) => item.id)));
      setOp((current) =>
        current && current.outcome ? { ...current, busy: false, outcome: { ...current.outcome, leftovers: scan } } : current,
      );
    } catch (e) {
      setOp((current) => (current ? { ...current, busy: false } : current));
      toast(e instanceof Error ? e.message : String(e), 'error');
    }
  };

  const cleanLeftovers = async () => {
    if (!op?.outcome) return;
    const items: LeftoverItem[] = op.outcome.leftovers.items.filter((item) => selected.has(item.id));
    if (items.length === 0) return;
    setOp({ ...op, busy: true });
    try {
      const cleanup = await api.removeLeftovers(
        items,
        op.program.name,
        quarantineCopy,
        op.outcome.operationId || Date.now().toString(16),
      );
      const ok = cleanup.items.filter((r) => r.success).length;
      const cleanedPaths = new Set(
        cleanup.items.filter((result) => result.success).map((result) => result.path.toLowerCase()),
      );
      log(
        cleanup.items.some((r) => !r.success) ? 'WARNING' : 'SUCCESS',
        `Leftover cleanup for ${op.program.name}: ${ok}/${items.length} removed, ${formatBytes(cleanup.freedBytes, false)} processed.`,
      );
      setOp((current) => {
        if (!current?.outcome) return current ? { ...current, busy: false, cleanup } : current;
        const remaining = current.outcome.leftovers.items.filter(
          (item) => !cleanedPaths.has(item.path.toLowerCase()),
        );
        return {
          ...current,
          busy: false,
          cleanup,
          outcome: {
            ...current.outcome,
            leftovers: {
              ...current.outcome.leftovers,
              items: remaining,
              totalBytes: remaining.reduce((sum, item) => sum + item.sizeBytes, 0),
            },
          },
        };
      });
      setSelected(new Set());
      refreshQuarantineCount();
      if (cleanup.quarantined > 0) {
        toast(t('Leftovers moved to Polar Quarantine. You can restore them later.', 'نُقلت المخلفات إلى حجر Polar. يمكنك استعادتها لاحقًا.'), 'success');
      }
    } catch (e) {
      setOp((current) => (current ? { ...current, busy: false } : current));
      toast(e instanceof Error ? e.message : String(e), 'error');
    }
  };

  const beginAction = (mode: 'deep' | 'games') => {
    if (locked) return;
    const list = pickedVisible.filter((program) => {
      const decision = evaluateSmart(program, ar);
      return mode === 'games' ? decision.method === 'Games' : decision.method === 'Deep';
    });
    if (list.length === 0) return;
    if (list.length === 1) {
      startUninstall(list[0]);
      return;
    }
    setBatch({ mode, programs: list, phase: 'confirm', results: [], current: '' });
  };

  const runBatch = async () => {
    if (!batch || batch.phase !== 'confirm') return;
    const list = batch.programs;
    setBatch({ ...batch, phase: 'running', current: list[0].name, results: [] });
    const results: BatchResult[] = [];
    for (const program of list) {
      setBatch((current) => (current ? { ...current, current: program.name } : current));
      log('INFO', `Uninstall started: ${program.name}`);
      try {
        const outcome = await api.runUninstall(program);
        results.push({ program, verified: outcome.verified, message: outcome.message, leftovers: outcome.leftovers.items.length });
        log(
          outcome.verified ? 'SUCCESS' : 'WARNING',
          outcome.verified
            ? `${program.name} was removed. ${outcome.leftovers.items.length} leftover item(s) found.`
            : `Uninstall could not be verified for ${program.name}: ${outcome.message}`,
        );
      } catch (e) {
        const message = e instanceof Error ? e.message : String(e);
        results.push({ program, verified: false, message, leftovers: 0 });
        log('ERROR', `Uninstall failed for ${program.name}: ${message}`);
      }
      setBatch((current) => (current ? { ...current, results: [...results] } : current));
    }
    setBatch((current) => (current ? { ...current, phase: 'done', results, current: '' } : current));
    setPicked(new Set());
    load(true);
  };

  const totalCount = programs?.length ?? 0;

  /* ---------------- tip bar status (WPF ShowSelectionStatus + SelectionChanged) ---------------- */

  const selectionTip = t(
    'Tip: you can select more than one program. Hold Ctrl to select several, or Shift to select a range. They are removed one after another.',
    'نصيحة: يمكنك تحديد أكثر من برنامج. اضغط Ctrl لتحديد عدة برامج أو Shift لتحديد نطاق، وتتم إزالتها واحدًا تلو الآخر.',
  );
  const sharedWarning = t(
    'Other programs may depend on shared components in this selection.',
    'قد تعتمد برامج أخرى على المكوّنات المشتركة ضمن التحديد.',
  );

  let statusNode: React.ReactNode;
  if (pickedCount === 0) {
    statusNode = selectionTip;
  } else if (pickedCount > 1) {
    const shared = hasSharedSelection(pickedVisible, programs ?? []);
    statusNode = ar ? (
      <>
        المحدد: <bdi dir="ltr">{pickedCount}</bdi>. تتم الإزالة برنامجًا برنامجًا، ويُتحقق من كل إزالة قبل بدء التالية.
        {shared ? ` ${sharedWarning}` : ''}
      </>
    ) : (
      <>
        Selected: <bdi dir="ltr">{pickedCount}</bdi>. Programs are removed one at a time, and each removal is verified
        before the next one starts.{shared ? ` ${sharedWarning}` : ''}
      </>
    );
  } else {
    statusNode = singleDecision?.reason ?? '';
  }

  const showSelectedDetails = pickedCount === 1 && !locked;
  const steamVisible = Boolean(steamId) && showSelectedDetails;

  const openProgram = openPanel ? programs?.find((p) => p.id === openPanel.id) ?? null : null;

  const tipbarDeepEnabled = deepEnabled && openProgram !== null;
  const tipbarGamesEnabled = gamesEnabled && openProgram !== null;

  return (
    <div className="page deep-page">
      <h1 className="page-title deep-heading">{t('Deep Uninstaller', 'الإزالة العميقة')}</h1>

      <div className="deep-toolbar">
        <div className="deep-search">
          <svg width="16" height="16" viewBox="0 0 20 20" aria-hidden="true">
            <path
              d="M17 11 A6 6 0 1 1 5 11 A6 6 0 1 1 17 11 M15.5 15.5 L20 20"
              fill="none"
              stroke="currentColor"
              strokeWidth="1.8"
              strokeLinecap="round"
            />
          </svg>
          <input
            value={query}
            onChange={(event) => setQuery(event.target.value)}
            disabled={locked}
            aria-label={t('Search installed applications', 'البحث في البرامج المثبتة')}
            title={t('Search installed applications', 'البحث في البرامج المثبتة')}
            spellCheck={false}
            autoComplete="off"
          />
        </div>
        <span className="deep-count">
          {ar ? (
            <>
              العناصر: <bdi dir="ltr">{totalCount}</bdi>
            </>
          ) : (
            <>
              <bdi dir="ltr">{totalCount}</bdi> items
            </>
          )}
        </span>
        <button
          type="button"
          className="wpf-calm deep-refresh"
          onClick={() => load(true)}
          disabled={loading || Boolean(batch) || op !== null}
          title={t('Refresh', 'تحديث')}
        >
          {t('Refresh', 'تحديث')}
        </button>
        <label className="deep-combo deep-sort" title={t('Sort applications', 'ترتيب التطبيقات')}>
          <select
            value={sort}
            onChange={(event) => setSort(event.target.value as SortKey)}
            disabled={locked}
            aria-label={t('Sort applications', 'ترتيب التطبيقات')}
          >
            <option value="name">{t('Name (A–Z)', 'الاسم (أ–ي)')}</option>
            <option value="sizeDesc">{t('Largest First', 'الأكبر حجمًا أولًا')}</option>
            <option value="sizeAsc">{t('Smallest First', 'الأصغر حجمًا أولًا')}</option>
          </select>
          <span className="deep-combo-glyph" aria-hidden="true" />
        </label>
        <label className="deep-combo deep-filter" title={t('Filter applications', 'تصفية البرامج')}>
          <select
            value={filter}
            onChange={(event) => setFilter(event.target.value as Filter)}
            disabled={locked}
            aria-label={t('Filter applications', 'تصفية البرامج')}
          >
            <option value="all">{t('All', 'الكل')}</option>
            <option value="programs">{t('Programs', 'البرامج')}</option>
            <option value="games">{t('Games', 'الألعاب')}</option>
          </select>
          <span className="deep-combo-glyph" aria-hidden="true" />
        </label>
        <button
          type="button"
          className="wpf-calm deep-round"
          onClick={() => openModal('shortcuts')}
          title={t('Deep Uninstaller shortcuts (F1)', 'اختصارات الإزالة العميقة (F1)')}
          aria-label={t('Deep Uninstaller shortcuts (F1)', 'اختصارات الإزالة العميقة (F1)')}
        >
          ?
        </button>
        <button
          type="button"
          className="wpf-calm deep-transparent deep-quarantine"
          onClick={() => openModal('quarantine')}
          title={t('Open Polar Quarantine and restore a quarantined item', 'فتح حجر Polar واستعادة عنصر محجور')}
        >
          {t('Quarantine', 'الحجر')}
        </button>
        <button
          type="button"
          className="wpf-calm deep-view-toggle"
          onClick={() => {
            closePanel();
            updateSettings({ programCards: !cards });
          }}
          title={cards ? t('Switch to list view', 'التبديل إلى عرض القائمة') : t('Switch to cards view', 'التبديل إلى عرض البطاقات')}
          aria-label={cards ? t('Switch to list view', 'التبديل إلى عرض القائمة') : t('Switch to cards view', 'التبديل إلى عرض البطاقات')}
        >
          <svg width="18" height="18" viewBox="0 0 18 18" aria-hidden="true">
            {cards ? (
              <path
                d="M 2,4.5 H 16 M 2,9 H 16 M 2,13.5 H 16"
                fill="none"
                stroke="currentColor"
                strokeWidth="1.8"
                strokeLinecap="round"
              />
            ) : (
              <path
                d="M 2.5,2.5 H 7.5 V 7.5 H 2.5 Z M 10.5,2.5 H 15.5 V 7.5 H 10.5 Z M 2.5,10.5 H 7.5 V 15.5 H 2.5 Z M 10.5,10.5 H 15.5 V 15.5 H 10.5 Z"
                fill="none"
                stroke="currentColor"
                strokeWidth="1.8"
                strokeLinecap="round"
                strokeLinejoin="round"
              />
            )}
          </svg>
        </button>
      </div>

      <div className="deep-list-area">
        <div
          className="deep-scroll"
          ref={scrollRef}
          onScroll={(event) => {
            const top = event.currentTarget.scrollTop;
            if (top !== lastScrollTopRef.current && openPanelRef.current) closePanel();
            lastScrollTopRef.current = top;
          }}
        >
          {loading && !programs ? (
            <div className="deep-state">
              <Spinner size={30} />
              <div>
                <strong>{t('Scanning applications…', 'جارٍ فحص التطبيقات…')}</strong>
                <span>{t('Windows registrations, Microsoft Store packages and game launchers.', 'تسجيلات ويندوز وحزم متجر مايكروسوفت ومشغّلات الألعاب.')}</span>
              </div>
            </div>
          ) : error && !programs ? (
            <div className="deep-state deep-state-error">
              <Icon name="warning" size={28} />
              <h3>{t('Could not load applications', 'تعذر تحميل التطبيقات')}</h3>
              <p>{error}</p>
              <button type="button" className="wpf-calm wpf-calm-primary deep-state-btn" onClick={() => load(true)}>
                {t('Retry', 'أعد المحاولة')}
              </button>
            </div>
          ) : filtered.length === 0 ? (
            <div className="deep-state deep-state-empty">
              <Icon name="search" size={26} />
              <strong>
                {query
                  ? t('No applications match your search', 'لا توجد تطبيقات تطابق بحثك')
                  : t('No applications found', 'لم يتم العثور على تطبيقات')}
              </strong>
              <span>
                {query
                  ? t('Try a different name, publisher or clear the search.', 'جرّب اسمًا أو ناشرًا مختلفًا أو امسح البحث.')
                  : t('Refresh to look for installed applications again.', 'اضغط تحديث للبحث عن التطبيقات المثبتة مجددًا.')}
              </span>
              {query || filter !== 'all' ? (
                <button
                  type="button"
                  className="wpf-calm deep-state-btn"
                  onClick={() => {
                    setQuery('');
                    setFilter('all');
                  }}
                >
                  {t('Clear filters', 'مسح عوامل التصفية')}
                </button>
              ) : null}
            </div>
          ) : cards ? (
            <div className="deep-grid">
              {filtered.map((program) => (
                <DeepCard
                  key={program.id}
                  program={program}
                  size={sizeOf(program)}
                  picked={picked.has(program.id)}
                  label={t(`Select ${program.name}`, `تحديد ${program.name}`)}
                  accentHex={accentHex}
                  onClick={handleCardClick}
                  onToggle={toggleCheckbox}
                  register={registerCard}
                />
              ))}
            </div>
          ) : (
            <div className="deep-rows" role="listbox" aria-multiselectable="true">
              {filtered.map((program) => (
                <div key={program.id} data-program-id={program.id}>
                  <DeepRow
                    program={program}
                    size={sizeOf(program)}
                    picked={picked.has(program.id)}
                    label={t(`Select ${program.name}`, `تحديد ${program.name}`)}
                    onClick={handleRowClick}
                    onToggle={toggleCheckbox}
                  />
                </div>
              ))}
            </div>
          )}
        </div>

        <div className="deep-open-layer" ref={layerRef}>
          {openPanel && openProgram ? (
            <div
              key={openPanel.id}
              ref={panelRef}
              className="deep-panel"
              role="dialog"
              aria-label={openProgram.name}
              style={{
                left: `${openPanel.to.x}px`,
                top: `${openPanel.to.y}px`,
                width: `${openPanel.to.w}px`,
                height: `${openPanel.to.h}px`,
              }}
            >
              <PanelContent
                program={openProgram}
                size={sizeOf(openProgram)}
                ar={ar}
                accentHex={accentHex}
                t={t}
                deepEnabled={tipbarDeepEnabled}
                gamesEnabled={tipbarGamesEnabled}
                deepTip={deepTip}
                gamesTip={gamesTip}
                contentRef={panelContentRef}
                onDeep={() => {
                  closePanel();
                  beginAction('deep');
                }}
                onGames={() => {
                  closePanel();
                  beginAction('games');
                }}
                onClose={closePanel}
              />
            </div>
          ) : null}
        </div>
      </div>

      <div className="deep-tipbar">
        <span className="deep-selected-details">
          {showSelectedDetails ? (
            steamVisible && steamId ? (
              <>
                {ar ? 'معرف Steam App ID: ' : 'Steam App ID: '}
                <bdi dir="ltr">{steamId}</bdi>
              </>
            ) : (
              <>
                {t('Selected: ', 'المحدد: ')}
                <bdi dir="ltr">1</bdi>
              </>
            )
          ) : null}
        </span>
        <span className="deep-status">{statusNode}</span>
        <button
          type="button"
          className="wpf-calm wpf-calm-primary deep-btn deep-btn-primary"
          disabled={!deepEnabled}
          title={deepTip || undefined}
          onClick={() => beginAction('deep')}
        >
          {t('Deep Uninstall', 'الإزالة العميقة')}
        </button>
        <button
          type="button"
          className="wpf-calm deep-btn"
          disabled={!gamesEnabled}
          title={gamesTip || undefined}
          onClick={() => beginAction('games')}
        >
          {t('Games Uninstall', 'إزالة الألعاب')}
        </button>
        <button
          type="button"
          className="wpf-calm deep-transparent deep-steamdb"
          style={{ display: steamVisible ? undefined : 'none' }}
          title={t('Open in SteamDB', 'فتح في SteamDB')}
          onClick={() => {
            if (steamId) api.openUrl(`https://steamdb.info/app/${steamId}/`).catch((e) => toast(String(e.message ?? e), 'error'));
          }}
        >
          {t('Open in SteamDB', 'فتح في SteamDB')}
        </button>
      </div>

      {op?.phase === 'confirm' ? (
        <Modal
          title={t('Uninstall application?', 'إزالة التطبيق؟')}
          subtitle={op.program.name}
          icon="trash"
          size="sm"
          onClose={() => setOp(null)}
          footer={
            <>
              <button className="btn btn-secondary" onClick={() => setOp(null)}>{t('Cancel', 'إلغاء')}</button>
              <button className="btn btn-danger" onClick={() => runUninstall(op.program)}>
                <Icon name="trash" size={16} />
                <span>{t('Uninstall now', 'إزالة الآن')}</span>
              </button>
            </>
          }
        >
          <div className="confirm-body">
            <div className="confirm-program">
              <ProgramIcon program={op.program} size={44} />
              <div>
                <strong>{op.program.name}</strong>
                <span>
                  {op.program.publisher || '-'}
                  {op.program.version ? ` · v${op.program.version}` : ''}
                </span>
              </div>
            </div>
            <ul className="confirm-points">
              <li>
                <Icon name="info" size={16} />
                <span>
                  {t(
                    'Save your work first. Polar closes processes that run from the installation folder automatically; the official uninstaller may still show its own prompts.',
                    'احفظ عملك أولًا. يُغلق Polar العمليات التي تعمل من مجلد التثبيت تلقائيًا؛ وقد تعرض أداة الإزالة الرسمية نوافذ أو مطالبات خاصة بها.',
                  )}
                </span>
              </li>
              {sourceKey(op.program.source) === 'store' ? (
                <li>
                  <Icon name="shield" size={16} />
                  <span>{t('The Microsoft Store package is removed silently for the current user.', 'تُزال حزمة متجر مايكروسوفت بصمت للمستخدم الحالي.')}</span>
                </li>
              ) : null}
              {sourceKey(op.program.source) === 'steam' || sourceKey(op.program.source) === 'epic' ? (
                <li>
                  <Icon name="info" size={16} />
                  <span>
                    {t(
                      'The launcher opens to uninstall the game. Polar waits and verifies the game files are gone.',
                      'يُفتح المشغّل لإزالة اللعبة. ينتظر Polar ويتحقق من اختفاء ملفات اللعبة.',
                    )}
                  </span>
                </li>
              ) : null}
              {['ubisoft', 'ea', 'battlenet', 'rockstar', 'gog', 'riot'].includes(
                sourceKey(op.program.source),
              ) ? (
                <li>
                  <Icon name="info" size={16} />
                  <span>
                    {t(
                      'The game’s official uninstaller or the launcher’s removal dialog opens. Polar waits and verifies removal.',
                      'تُفتح أداة إزالة اللعبة الرسمية أو نافذة الإزالة في المشغّل. ينتظر Polar ويتحقق من الإزالة.',
                    )}
                  </span>
                </li>
              ) : null}
              <li>
                <Icon name="shield" size={16} />
                <span>
                  {t(
                    'Polar verifies removal, deletes remaining installation files except saves and personal settings, then automatically cleans eligible registry, shortcut and application-data leftovers with a .reg backup or Quarantine copy.',
                    'يتحقق Polar من الإزالة، ويحذف ملفات التثبيت المتبقية عدا الحفظ والإعدادات الشخصية، ثم ينظّف تلقائيًا البقايا المؤهلة من السجل والاختصارات وبيانات التطبيقات مع نسخة احتياطية .reg أو نقلها إلى حجر Polar.',
                  )}
                </span>
              </li>
            </ul>
          </div>
        </Modal>
      ) : null}

      {op?.phase === 'running' ? (
        <Modal title={t('Uninstalling…', 'جارٍ الإزالة…')} subtitle={op.program.name} icon="trash" size="sm" dismissable={false}>
          <div className="running-panel">
            <div className="running-spinner"><Spinner size={44} /></div>
            <strong>{op.program.name}</strong>
            <p key={op.progress?.stage ?? 'preparing'} className="stage-text">
              {stageLabel(op.progress?.stage)}
            </p>
            <span className="running-hint">
              {t(
                'Polar automatically closes app processes, runs the official uninstaller, then removes remaining files and cleans eligible leftovers. Keep the uninstaller’s own window open until it finishes.',
                'يُغلق Polar عمليات التطبيق تلقائيًا، ويشغّل أداة الإزالة الرسمية، ثم يحذف الملفات المتبقية وينظّف البقايا المؤهلة تلقائيًا. أبقِ نافذة أداة الإزالة مفتوحة حتى تنتهي.',
              )}
            </span>
          </div>
        </Modal>
      ) : null}

      {batch ? (
        <Modal
          title={
            batch.phase === 'confirm'
              ? batch.mode === 'games'
                ? t('Games Uninstall', 'إزالة الألعاب')
                : t('Deep Uninstall selected programs?', 'إزالة البرامج المحددة إزالة عميقة؟')
              : batch.phase === 'running'
                ? t('Uninstalling selected programs…', 'جارٍ إزالة البرامج المحددة…')
                : t('Batch removal finished', 'انتهت الإزالة الجماعية')
          }
          subtitle={t(`${batch.programs.length} programs`, `${batch.programs.length} برامج`)}
          icon="trash"
          size="md"
          dismissable={batch.phase !== 'running'}
          onClose={batch.phase === 'running' ? undefined : () => setBatch(null)}
          footer={
            batch.phase === 'confirm' ? (
              <>
                <button className="btn btn-secondary" onClick={() => setBatch(null)}>{t('Cancel', 'إلغاء')}</button>
                <button className="btn btn-primary" onClick={runBatch}>
                  <Icon name="trash" size={16} />
                  <span>
                    {batch.mode === 'games'
                      ? t('Uninstall selected games', 'إزالة الألعاب المحددة')
                      : t('Deep Uninstall selected', 'إزالة المحدد إزالة عميقة')}
                  </span>
                </button>
              </>
            ) : batch.phase === 'done' ? (
              <button className="btn btn-primary" onClick={() => setBatch(null)}>{t('Done', 'تم')}</button>
            ) : undefined
          }
        >
          {batch.phase === 'confirm' ? (
            <div className="batch-panel">
              <p className="batch-note">
                {t(
                  'Selected programs are removed one after another with their own uninstallers. Keep the computer on until the batch finishes.',
                  'تُزال البرامج المحددة واحدًا تلو الآخر باستخدام أدوات إزالتها. أبقِ الجهاز قيد التشغيل حتى تنتهي العملية.',
                )}
              </p>
              <ul className="batch-list">
                {batch.programs.map((program) => (
                  <li key={program.id}>
                    <ProgramIcon program={program} size={30} />
                    <span>{program.name}</span>
                    <span className="batch-size">
                      <bdi dir="ltr">{sizeOf(program) !== null ? formatBytes(sizeOf(program), ar) : '-'}</bdi>
                    </span>
                  </li>
                ))}
              </ul>
            </div>
          ) : (
            <div className="batch-panel">
              <div className="batch-progress">
                <Spinner size={16} />
                <span>
                  {batch.phase === 'running'
                    ? t(
                        `Removing ${batch.current}… (${batch.results.length} of ${batch.programs.length})`,
                        `جارٍ إزالة ${batch.current}… (${batch.results.length} من ${batch.programs.length})`,
                      )
                    : t(
                        `${batch.results.filter((r) => r.verified).length} of ${batch.results.length} removed and verified.`,
                        `تمت إزالة ${batch.results.filter((r) => r.verified).length} من ${batch.results.length} والتحقق منها.`,
                      )}
                </span>
              </div>
              <ul className="batch-list">
                {batch.results.map((result, index) => (
                  <li key={`${result.program.id}-${index}`}>
                    <ProgramIcon program={result.program} size={30} />
                    <span>{result.program.name}</span>
                    <span className={`batch-status ${result.verified ? 'ok' : 'warn'}`}>
                      {result.verified
                        ? t(`Removed · ${result.leftovers} leftover(s)`, `تمت الإزالة · ${result.leftovers} متبقٍ`)
                        : t('Needs attention', 'تحتاج إلى متابعة')}
                    </span>
                  </li>
                ))}
              </ul>
            </div>
          )}
        </Modal>
      ) : null}

      {op?.phase === 'result' && op.outcome ? (
        <UninstallResult
          op={op}
          ar={ar}
          t={t}
          selected={selected}
          setSelected={setSelected}
          quarantineCopy={quarantineCopy}
          setQuarantineCopy={setQuarantineCopy}
          onClose={() => {
            setOp(null);
            refreshQuarantineCount();
          }}
          onClean={cleanLeftovers}
          onRecheck={recheck}
          onRetry={() => runUninstall(op.program)}
          onCloseProcesses={closeProcesses}
          onScanLeftovers={scanLeftoversNow}
          onOpenLocation={() => api.openPath(op.program.location).catch((e) => toast(String(e.message ?? e), 'error'))}
        />
      ) : null}
    </div>
  );
}

/* ==========================================================================
   Result modal — preserved from the existing Tauri build
   ========================================================================== */

function UninstallResult({
  op,
  ar,
  t,
  selected,
  setSelected,
  quarantineCopy,
  setQuarantineCopy,
  onClose,
  onClean,
  onRecheck,
  onRetry,
  onCloseProcesses,
  onScanLeftovers,
  onOpenLocation,
}: {
  op: OperationState;
  ar: boolean;
  t: (en: string, ar: string) => string;
  selected: Set<string>;
  setSelected: (value: Set<string>) => void;
  quarantineCopy: boolean;
  setQuarantineCopy: (value: boolean) => void;
  onClose: () => void;
  onClean: () => void;
  onRecheck: () => void;
  onRetry: () => void;
  onCloseProcesses: () => void;
  onScanLeftovers: () => void;
  onOpenLocation: () => void;
}) {
  const outcome = op.outcome!;
  const items = outcome.leftovers.items;
  const cleanup = op.cleanup;
  const verified = outcome.verified;
  const busy = Boolean(op.busy);
  const rechecking = Boolean(op.rechecking);
  const selectedItems = items.filter((item) => selected.has(item.id));
  const selectedBytes = selectedItems.reduce((sum, item) => sum + item.sizeBytes, 0);
  const allSelected = items.length > 0 && selectedItems.length === items.length;
  const toggle = (id: string) => {
    const next = new Set(selected);
    if (next.has(id)) next.delete(id);
    else next.add(id);
    setSelected(next);
  };
  const kindIcon = (kind: string) => (kind.startsWith('registry') ? 'database' : kind === 'folder' ? 'folder' : 'file');
  const failed = cleanup?.items.filter((r) => !r.success) ?? [];

  return (
    <Modal
      title={verified ? t('Application removed', 'تمت إزالة التطبيق') : t('Removal needs attention', 'الإزالة تحتاج إلى متابعة')}
      subtitle={op.program.name}
      icon={verified ? 'check' : 'warning'}
      size="lg"
      onClose={busy || rechecking ? undefined : onClose}
      dismissable={!(busy || rechecking)}
      footer={
        verified ? (
          <>
            <button className="btn btn-secondary" onClick={onClose} disabled={busy}>
              {cleanup || items.length === 0 ? t('Done', 'تم') : t('Finish', 'إنهاء')}
            </button>
            {items.length > 0 ? (
              <button className="btn btn-primary" onClick={onClean} disabled={busy || selectedItems.length === 0}>
                {busy ? <Spinner size={16} /> : <Icon name="sparkles" size={16} />}
                <span>{t(`Clean selected (${selectedItems.length})`, `نظّف المحدد (${selectedItems.length})`)}</span>
              </button>
            ) : null}
          </>
        ) : (
          <>
            <button className="btn btn-secondary" onClick={onClose} disabled={busy || rechecking}>{t('Close', 'إغلاق')}</button>
            {op.program.location ? (
              <button className="btn btn-secondary" onClick={onOpenLocation}>
                <Icon name="folderOpen" size={16} />
                <span>{t('Open location', 'فتح الموقع')}</span>
              </button>
            ) : null}
            {outcome.status !== 'unavailable' ? (
              <button className="btn btn-secondary" onClick={onRetry} disabled={busy || rechecking}>
                <Icon name="refresh" size={16} />
                <span>{t('Run uninstaller again', 'تشغيل أداة الإزالة مجددًا')}</span>
              </button>
            ) : null}
            {outcome.status === 'unavailable' || op.scanned ? (
              <button className="btn btn-secondary" onClick={onScanLeftovers} disabled={busy || rechecking}>
                {busy ? <Spinner size={16} /> : <Icon name="search" size={16} />}
                <span>{t('Scan remaining items', 'فحص العناصر المتبقية')}</span>
              </button>
            ) : null}
            <button className="btn btn-primary" onClick={onRecheck} disabled={busy || rechecking}>
              {rechecking ? <Spinner size={16} /> : <Icon name="restore" size={16} />}
              <span>{t('Re-check removal', 'إعادة فحص الإزالة')}</span>
            </button>
          </>
        )
      }
    >
      {verified ? (
        <div className="result-banner success">
          <span className="result-icon"><Icon name="check" size={22} /></span>
          <div>
            <strong>{t('Verified: the application is gone.', 'تم التحقق: التطبيق لم يعد موجودًا.')}</strong>
            <span>
              {outcome.sizeBytes > 0
                ? t(
                    `${formatBytes(outcome.sizeBytes, ar)} reclaimed from the installation.`,
                    `تم تحرير ${formatBytes(outcome.sizeBytes, ar)} من مساحة التثبيت.`,
                  )
                : t('The removal was confirmed by Windows.', 'تم تأكيد الإزالة من ويندوز.')}
            </span>
            {outcome.directRemoval ? (
              <span className="result-code">
                {t(
                  'The verified installation files were removed directly.',
                  'حُذفت ملفات التثبيت المتحقق منها مباشرة.',
                )}
              </span>
            ) : null}
            {outcome.closedProcesses && outcome.closedProcesses.length > 0 ? (
              <span className="result-code">
                {t(
                  `${outcome.closedProcesses.length} running process(es) were closed automatically.`,
                  `تم إغلاق ${outcome.closedProcesses.length} عملية قيد التشغيل تلقائيًا.`,
                )}
              </span>
            ) : null}
          </div>
        </div>
      ) : (
        <div className="result-banner warning">
          <span className="result-icon"><Icon name="warning" size={22} /></span>
          <div>
            <strong>
              {outcome.status === 'unavailable'
                ? t('The uninstaller could not be started.', 'تعذر تشغيل أداة الإزالة.')
                : t('We could not verify that the application is fully removed.', 'تعذر التحقق من إزالة التطبيق بالكامل.')}
            </strong>
            <span dir="ltr" className="result-detail">{outcome.message}</span>
            {outcome.exitCode !== null && outcome.exitCode !== undefined ? (
              <span className="result-code">
                {t('Uninstaller exit code', 'رمز خروج أداة الإزالة')}: {outcome.exitCode}
              </span>
            ) : null}
          </div>
        </div>
      )}

      {!verified && op.processes && op.processes.length > 0 ? (
        <div className="blocker-panel">
          <div className="blocker-head">
            <div>
              <strong>{t('Processes still running from the installation folder', 'عمليات ما زالت تعمل من مجلد التثبيت')}</strong>
              <span>
                {t(
                  'These may lock files and prevent removal. Close them, then re-check.',
                  'قد تقفل هذه العمليات الملفات وتمنع الإزالة. أغلقها ثم أعد الفحص.',
                )}
              </span>
            </div>
            <button className="btn btn-danger btn-sm" onClick={onCloseProcesses} disabled={op.closingProcesses}>
              {op.closingProcesses ? <Spinner size={14} /> : <Icon name="close" size={14} />}
              <span>{t('Close processes', 'إغلاق العمليات')}</span>
            </button>
          </div>
          <ul className="blocker-list">
            {op.processes.map((proc) => (
              <li key={proc.id}>
                <Icon name="cpu" size={15} />
                <strong>{proc.name}</strong>
                <span className="mono">{t('PID', 'معرّف')} {proc.id}</span>
                <span className="mono dim-cell ellipsis" dir="ltr">{proc.path}</span>
              </li>
            ))}
          </ul>
        </div>
      ) : null}

      {!verified && outcome.status !== 'unavailable' ? (
        <ul className="confirm-points compact">
          <li>
            <Icon name="info" size={15} />
            <span>
              {t(
                'If the uninstaller is still open or waiting for an answer, finish it first. Then press Re-check removal.',
                'إذا كانت أداة الإزالة ما زالت مفتوحة أو تنتظر إجابة، أكملها أولًا ثم اضغط إعادة فحص الإزالة.',
              )}
            </span>
          </li>
          <li>
            <Icon name="info" size={15} />
            <span>
              {t(
                'For Microsoft Store apps, make sure the package finished uninstalling in Settings if Windows asked for confirmation.',
                'لتطبيقات المتجر، تأكد من انتهاء إزالة الحزمة في الإعدادات إذا طلب ويندوز التأكيد.',
              )}
            </span>
          </li>
        </ul>
      ) : null}

      {verified || cleanup || (op.scanned && items.length > 0) ? (
        <>
          {cleanup ? (
            <div className="cleanup-summary">
              <div className="result-banner success">
                <span className="result-icon"><Icon name="sparkles" size={20} /></span>
                <div>
                  <strong>
                    {outcome.cleanup && outcome.cleanup === cleanup
                      ? t('Automatic leftover cleanup finished', 'اكتمل التنظيف التلقائي للمخلفات')
                      : t('Leftover cleanup finished', 'اكتمل تنظيف المخلفات')}
                  </strong>
                  <span>
                    {cleanup.quarantined > 0
                      ? t(
                          `${formatBytes(cleanup.freedBytes, ar)} processed · ${cleanup.quarantined} item(s) kept in Polar Quarantine.`,
                          `تمت معالجة ${formatBytes(cleanup.freedBytes, ar)} · الاحتفاظ بـ ${cleanup.quarantined} عنصرًا في حجر Polar.`,
                        )
                      : t(
                          `${formatBytes(cleanup.freedBytes, ar)} processed · ${cleanup.items.filter((r) => r.success).length} forced cleanup item(s) handled (no file data).`,
                          `تمت معالجة ${formatBytes(cleanup.freedBytes, ar)} · التعامل مع ${cleanup.items.filter((r) => r.success).length} عنصر تنظيف (بدون بيانات ملفات).`,
                        )}
                  </span>
                </div>
              </div>
              {failed.length > 0 ? (
                <div className="cleanup-failures">
                  <strong>{t(`${failed.length} item(s) could not be removed`, `تعذرت إزالة ${failed.length} عنصرًا`)}</strong>
                  <ul>
                    {failed.map((r: ActionResult) => (
                      <li key={r.path}>
                        <span className="mono wrap" dir="ltr">{r.path}</span>
                        <span>{r.error}</span>
                      </li>
                    ))}
                  </ul>
                </div>
              ) : null}
            </div>
          ) : null}
          {items.length === 0 ? (
            cleanup ? null : (
              <div className="no-leftovers">
                <Icon name="shield" size={20} />
                <div>
                  <strong>{t('No leftovers found', 'لم يتم العثور على مخلفات')}</strong>
                  <span>
                    {t(
                      'No remaining files, folders or registry keys were detected for this application.',
                      'لم يتم العثور على ملفات أو مجلدات أو مفاتيح تسجيل متبقية لهذا التطبيق.',
                    )}
                  </span>
                </div>
              </div>
            )
          ) : (
            <div className="leftovers-panel">
              <div className="leftovers-head">
                <div>
                  <strong>
                    {cleanup
                      ? t(`Remaining items for review (${items.length})`, `عناصر متبقية للمراجعة (${items.length})`)
                      : t(`Leftover items (${items.length})`, `العناصر المتبقية (${items.length})`)}
                  </strong>
                  <span>
                    {cleanup
                      ? t(
                          'Eligible registry entries, shortcuts and application-data folders were cleaned automatically. Only items that need your review remain; uncheck anything you want to keep.',
                          'نُظّفت مفاتيح التسجيل والاختصارات ومجلدات بيانات التطبيقات المؤهلة تلقائيًا. لم تبقَ إلا العناصر التي تحتاج إلى مراجعتك؛ أزل التحديد عن أي عنصر تريد الاحتفاظ به.',
                        )
                      : t(
                          'Review the list and uncheck anything you want to keep.',
                          'راجع القائمة وأزل التحديد عن أي عنصر تريد الاحتفاظ به.',
                        )}
                  </span>
                </div>
                <div className="leftovers-head-actions">
                  <span className="size-chip">{formatBytes(selectedBytes, ar)}</span>
                  <button
                    className="btn btn-ghost btn-sm"
                    onClick={() => setSelected(allSelected ? new Set() : new Set(items.map((i) => i.id)))}
                  >
                    {allSelected ? t('Deselect All', 'إلغاء التحديد') : t('Select all', 'تحديد الكل')}
                  </button>
                </div>
              </div>
              <ul className="leftover-list">
                {items.map((item) => (
                  <li key={item.id} className={selected.has(item.id) ? 'selected' : ''}>
                    <label>
                      <input type="checkbox" checked={selected.has(item.id)} onChange={() => toggle(item.id)} />
                      <span className="checkbox-box"><Icon name="check" size={12} /></span>
                      <span className="leftover-icon"><Icon name={kindIcon(item.kind)} size={17} /></span>
                      <span className="leftover-text">
                        <strong>
                          {item.label}
                          {item.preserved ? (
                            <span className="leftover-kept"> · {t('Preserved personal data', 'بيانات شخصية محفوظة')}</span>
                          ) : null}
                        </strong>
                        <span className="mono" dir="ltr">{item.path}</span>
                      </span>
                      <span className="leftover-size">{item.sizeBytes > 0 ? formatBytes(item.sizeBytes, ar) : '—'}</span>
                    </label>
                  </li>
                ))}
              </ul>
              <ToggleRow
                checked={quarantineCopy}
                onChange={setQuarantineCopy}
                label={t('Keep a restorable copy in Polar Quarantine', 'الاحتفاظ بنسخة قابلة للاستعادة في حجر Polar')}
                description={t(
                  'Files are moved to Quarantine instead of being deleted. Registry keys get a .reg backup first. You can restore or permanently delete them later.',
                  'تُنقل الملفات إلى الحجر بدل حذفها، وتُنسخ مفاتيح التسجيل احتياطيًا بصيغة .reg أولًا. يمكنك استعادتها أو حذفها نهائيًا لاحقًا.',
                )}
              />
            </div>
          )}
        </>
      ) : null}
    </Modal>
  );
}
