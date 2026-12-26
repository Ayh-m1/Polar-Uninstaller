import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { getCurrentWindow } from '@tauri-apps/api/window';
import { api } from './api';
import { AppContext, type AppContextValue, type ModalName, type PageKey, type Severity } from './context';
import { burstFromElement, MARK_FIGURES, playEnter, playPop, playThemeReveal } from './effects';
import { Icon, POLAR_MARK_FIGURES, PolarLogo, type IconName } from './icons';
import Feedback from './modals/Feedback';
import Quarantine from './modals/Quarantine';
import RustNotice, { RUST_NOTICE_KEY } from './modals/RustNotice';
import Shortcuts from './modals/Shortcuts';
import SupportDonate from './modals/SupportDonate';
import ThemeGallery from './modals/ThemeGallery';
import UpdateCenter from './modals/UpdateCenter';
import Cleaner from './pages/Cleaner';
import Dashboard from './pages/Dashboard';
import FileBrowser, { type FilesRequest } from './pages/FileBrowser';
import Home from './pages/Home';
import Uninstaller from './pages/Uninstaller';
import WhatsNew from './pages/WhatsNew';
import { applyTheme, hexRgb, isSceneLightTheme, resolveTheme, THEMES } from './themes';
import type { AppInfo, AppSettings, UpdateResult } from './types';

const DEFAULT_SETTINGS: AppSettings = {
  theme: 'Obsidian Gold',
  arabic: false,
  sidebarCollapsed: false,
  cleanerCategories: null,
  deepUninstallerSort: null,
  fileBrowserSort: null,
  fileBrowserSortDirection: null,
  duplicateSort: null,
  duplicateSortAscending: false,
  selectionTipDismissed: false,
  showHiddenItems: false,
  lastSeenVersion: null,
  logCollapsed: true,
  effects: true,
  programCards: true,
  windowWidth: null,
  windowHeight: null,
  windowLeft: null,
  windowTop: null,
  windowMaximized: false,
};

interface LogEntry {
  id: number;
  severity: Severity;
  message: string;
  time: Date;
}

interface ToastItem {
  id: number;
  message: string;
  kind: 'success' | 'error' | 'info';
}

interface BannerState {
  id: number;
  choices: boolean;
  leaving: boolean;
}

const PAGES: { key: PageKey; icon: IconName; en: string; ar: string }[] = [
  { key: 'home', icon: 'navHome', en: 'Home', ar: 'الرئيسية' },
  { key: 'uninstall', icon: 'navUninstall', en: 'Deep Uninstaller', ar: 'الإزالة العميقة' },
  { key: 'cleaner', icon: 'navCleaner', en: 'Quick Cleaner', ar: 'التنظيف السريع' },
  { key: 'dashboard', icon: 'navDashboard', en: 'Dashboard', ar: 'لوحة المعلومات' },
  { key: 'files', icon: 'navFiles', en: 'File Browser', ar: 'متصفح الملفات' },
  { key: 'whatsnew', icon: 'navWhatsNew', en: "What's New", ar: 'ما الجديد' },
];

const PAGE_KEYS: PageKey[] = ['home', 'uninstall', 'cleaner', 'dashboard', 'files', 'whatsnew'];

/* ==========================================================================
   WPF opening intro (MainWindow.ShowOpening / Decor.DrawRing)
   ========================================================================== */

function IntroOverlay({ leaving, onClose }: { leaving: boolean; onClose: () => void }) {
  const marks = useMemo(
    () =>
      Array.from({ length: 72 }, (_, index) => {
        const angle = ((135 + (270 * index) / 71) * Math.PI) / 180;
        return {
          x1: 180 + 136 * Math.cos(angle),
          y1: 180 + 136 * Math.sin(angle),
          x2: 180 + 164 * Math.cos(angle),
          y2: 180 + 164 * Math.sin(angle),
          delay: 80 + index * 17,
        };
      }),
    [],
  );
  return (
    <div
      className={`opening-cover ${leaving ? 'is-leaving' : ''}`}
      dir="ltr"
      onMouseDown={() => {
        if (!leaving) onClose();
      }}
    >
      <svg className="opening-ring" width="360" height="360" viewBox="0 0 360 360" aria-hidden="true">
        {marks.map((mark, index) => (
          <line key={`b${index}`} className="opening-mark-base" x1={mark.x1} y1={mark.y1} x2={mark.x2} y2={mark.y2} />
        ))}
        {marks.map((mark, index) => (
          <line
            key={`l${index}`}
            className="opening-mark-lit"
            x1={mark.x1}
            y1={mark.y1}
            x2={mark.x2}
            y2={mark.y2}
            style={{ animationDelay: `${mark.delay}ms` }}
          />
        ))}
      </svg>
      <div className="opening-mark">
        <svg width="132" height="132" viewBox="0 0 100 100" aria-hidden="true">
          {/* WPF PolarMark.Outline joins all figures into one geometry with the
              default EvenOdd rule, so the P counter stays hollow. */}
          <path
            className="opening-fill"
            d={POLAR_MARK_FIGURES.join(' ')}
            fill="var(--wpf-text)"
            fillRule="evenodd"
          />
          {MARK_FIGURES.map((figure) => {
            const total = figure.len + 1.1;
            return (
              <path
                key={`stroke-${figure.len}`}
                d={figure.d}
                className="opening-stroke"
                fill="none"
                stroke="var(--wpf-accent)"
                strokeWidth="1.1"
                strokeLinejoin="round"
                strokeDasharray={`${total} ${total}`}
                style={{ ['--dash-from' as string]: `${total}`, ['--dash-to' as string]: '0' }}
              />
            );
          })}
        </svg>
      </div>
    </div>
  );
}

/* ==========================================================================
   WPF LampScene (Decor.cs) — lattice, honeycomb wave, pointer pool, embers
   ========================================================================== */

const HEX_STEP = 150;
const HEX_RADIUS = 56;
const HEX_ROW = (HEX_STEP * Math.sqrt(3)) / 2;
const HEX_EDGE = HEX_RADIUS * Math.cos(Math.PI / 6);

function hexPoints(cx: number, cy: number): string {
  return Array.from({ length: 6 }, (_, k) => {
    const angle = ((k * 60 - 90) * Math.PI) / 180;
    return `${(cx + HEX_RADIUS * Math.cos(angle)).toFixed(2)},${(cy + HEX_RADIUS * Math.sin(angle)).toFixed(2)}`;
  }).join(' ');
}

interface Ember {
  id: number;
  left: number;
  size: number;
  seconds: number;
  begin: number;
  sway: number;
  peak: number;
}

function makeEmbers(width: number, height: number, seed: number): Ember[] {
  if (width < 50 || height < 50) return [];
  return Array.from({ length: 28 }, (_, index) => {
    const seconds = 13 + Math.random() * 15;
    return {
      id: seed * 100 + index,
      left: Math.random() * width,
      size: 1.6 + Math.random() * 3.2,
      seconds,
      begin: Math.random() * seconds,
      sway: 3 + Math.random() * 4,
      peak: 0.2 + Math.random() * 0.4,
    };
  });
}

function BackgroundDecor({
  running,
  accentHex,
  lightTheme,
}: {
  running: boolean;
  accentHex: string;
  lightTheme: boolean;
}) {
  const poolRef = useRef<HTMLDivElement | null>(null);
  const runningRef = useRef(running);
  runningRef.current = running;
  const shownRef = useRef(false);
  const seedRef = useRef(0);
  const [sceneSize, setSceneSize] = useState(() => ({
    w: typeof window === 'undefined' ? 1300 : window.innerWidth,
    h: typeof window === 'undefined' ? 850 : window.innerHeight,
  }));
  const [embers, setEmbers] = useState<Ember[]>([]);

  // LampScene.SizeChanged: the honeycomb wave is rebuilt for the current window size after 350 ms.
  useEffect(() => {
    let timer = 0;
    const onResize = () => {
      window.clearTimeout(timer);
      timer = window.setTimeout(() => {
        const w = window.innerWidth;
        const h = window.innerHeight;
        setSceneSize({ w, h });
        if (runningRef.current) {
          seedRef.current += 1;
          setEmbers(makeEmbers(w, h, seedRef.current));
        }
      }, 350);
    };
    window.addEventListener('resize', onResize);
    return () => {
      window.removeEventListener('resize', onResize);
      window.clearTimeout(timer);
    };
  }, []);

  // LampScene.SetRunning(true): fresh embers each time the scene starts.
  useEffect(() => {
    if (running) {
      seedRef.current += 1;
      setEmbers(makeEmbers(window.innerWidth, window.innerHeight, seedRef.current));
    } else {
      setEmbers([]);
    }
  }, [running]);

  // LampScene.SetRunning(false) resets the pool.
  useEffect(() => {
    if (!running) {
      shownRef.current = false;
      poolRef.current?.classList.remove('visible');
    }
  }, [running]);

  // LampScene.PointTo: the pool follows the pointer directly while running.
  useEffect(() => {
    const onMove = (event: PointerEvent) => {
      if (!runningRef.current) return;
      const el = poolRef.current;
      if (!el) return;
      el.style.transform = `translate(${event.clientX - 310}px, ${event.clientY - 310}px)`;
      if (!shownRef.current) {
        shownRef.current = true;
        el.classList.add('visible');
      }
    };
    window.addEventListener('pointermove', onMove, { passive: true });
    return () => window.removeEventListener('pointermove', onMove);
  }, []);

  const [ar, ag, ab] = hexRgb(accentHex).split(',').map((v) => parseInt(v.trim(), 10));
  const rgba = (alpha: number) => `rgba(${ar},${ag},${ab},${alpha})`;
  const latticeColour = rgba((lightTheme ? 27 : 17) / 255);
  const waveLine = rgba((lightTheme ? 120 : 96) / 255);
  const waveFill = rgba((lightTheme ? 34 : 26) / 255);
  const poolColour = (lightTheme ? 18 : 13) / 255;

  const tileCells: { cx: number; cy: number }[] = [];
  for (let row = -1; row <= 3; row += 1) {
    for (let col = -1; col <= 2; col += 1) {
      tileCells.push({ cx: col * HEX_STEP + (row % 2 === 0 ? 0 : HEX_STEP / 2), cy: row * HEX_ROW });
    }
  }

  // LampScene.StartWave: one slow swell per visible cell, bent so the crest never reads as a ruler.
  const waveCells: { x: number; y: number; peak: number; delay: number }[] = [];
  if (running && sceneSize.w >= 50 && sceneSize.h >= 50) {
    for (let row = 0; row * HEX_ROW < sceneSize.h; row += 1) {
      for (let col = 0; col * HEX_STEP < sceneSize.w + HEX_STEP; col += 1) {
        const x = col * HEX_STEP + (row % 2 === 0 ? 0 : HEX_STEP / 2);
        const y = row * HEX_ROW;
        const across = (x / sceneSize.w - 0.5) / 0.6;
        const down = y / sceneSize.h / 0.75;
        const shade = Math.max(0, 1 - Math.sqrt(across * across + down * down));
        if (shade < 0.05) continue;
        const raw = (sceneSize.w - x) / 210 + y / 420 + Math.sin(y / 190) * 0.5;
        const delay = ((raw % 9) + 9) % 9;
        waveCells.push({ x, y, peak: shade * 0.3, delay });
      }
    }
  }

  const accentStyle = { ['--scene-accent' as string]: accentHex };

  return (
    <div className="app-bg" aria-hidden="true" style={accentStyle}>
      <svg className="bg-lattice" width="100%" height="100%" preserveAspectRatio="none">
        <defs>
          <pattern id="polar-lattice" width={HEX_STEP} height={HEX_ROW * 2} patternUnits="userSpaceOnUse">
            {tileCells.map(({ cx, cy }, index) => (
              <g key={index}>
                <polygon points={hexPoints(cx, cy)} fill="none" stroke={latticeColour} strokeWidth="1.1" />
                {[0, 1, 2].map((turn) => {
                  const ux = Math.cos((turn * Math.PI) / 3);
                  const uy = Math.sin((turn * Math.PI) / 3);
                  return (
                    <line
                      key={turn}
                      x1={cx + ux * HEX_EDGE}
                      y1={cy + uy * HEX_EDGE}
                      x2={cx + ux * (HEX_STEP - HEX_EDGE)}
                      y2={cy + uy * (HEX_STEP - HEX_EDGE)}
                      stroke={latticeColour}
                      strokeWidth="1.1"
                    />
                  );
                })}
                <g transform={`translate(${cx - 23} ${cy - 23}) scale(0.46)`}>
                  {POLAR_MARK_FIGURES.map((d) => (
                    <path
                      key={d.slice(0, 10)}
                      d={d}
                      fill="none"
                      stroke={latticeColour}
                      strokeWidth={1 / 0.46}
                      strokeLinejoin="round"
                    />
                  ))}
                </g>
              </g>
            ))}
          </pattern>
          <radialGradient
            id="polar-lattice-fade"
            cx="0.5"
            cy="0"
            r="1"
            gradientUnits="objectBoundingBox"
            gradientTransform="matrix(0.6 0 0 0.75 0.2 0)"
          >
            <stop offset="0" stopColor="#ffffff" stopOpacity="1" />
            <stop offset="1" stopColor="#ffffff" stopOpacity="0" />
          </radialGradient>
          <mask id="polar-lattice-mask" maskContentUnits="objectBoundingBox">
            <rect width="1" height="1" fill="url(#polar-lattice-fade)" />
          </mask>
        </defs>
        <rect width="100%" height="100%" fill="url(#polar-lattice)" mask="url(#polar-lattice-mask)" />
      </svg>

      {running ? (
        <div className="bg-wave">
          {waveCells.map((cell, index) => (
            <svg
              key={index}
              className="bg-wave-cell"
              width={130}
              height={130}
              viewBox="0 0 130 130"
              style={{
                left: `${cell.x - 65}px`,
                top: `${cell.y - 65}px`,
                ['--wave-peak' as string]: cell.peak.toFixed(4),
                ['--wave-delay' as string]: `${(cell.delay - 9).toFixed(3)}s`,
              }}
            >
              <polygon points={hexPoints(65, 65)} fill="none" stroke={waveLine} strokeWidth="1.1" strokeLinejoin="round" />
              <g transform="translate(42 42) scale(0.46)">
                <path
                  d={POLAR_MARK_FIGURES.join(' ')}
                  fill={waveFill}
                  fillRule="evenodd"
                  stroke={waveLine}
                  strokeWidth={1 / 0.46}
                  strokeLinejoin="round"
                />
              </g>
            </svg>
          ))}
        </div>
      ) : null}

      <div
        className="bg-pool"
        ref={poolRef}
        style={{
          // WPF RadialGradientBrush on a 620x620 Ellipse: alpha fades from the
          // centre linearly to 0 exactly at the circle's edge (radius 310).
          // "closest-side" keeps that radius; the default farthest-corner
          // stopped short of 0 at the clipped border and left a visible disc.
          background: `radial-gradient(circle closest-side, rgba(${ar},${ag},${ab},${poolColour.toFixed(4)}) 0%, rgba(${ar},${ag},${ab},0) 100%)`,
        }}
      />

      {running ? (
        <div className="bg-embers">
          {embers.map((ember) => (
            <span
              key={ember.id}
              style={{
                left: `${ember.left.toFixed(2)}px`,
                width: `${ember.size.toFixed(2)}px`,
                height: `${ember.size.toFixed(2)}px`,
                background: accentHex,
                ['--ember-life' as string]: `${ember.seconds.toFixed(2)}s`,
                ['--ember-begin' as string]: `-${ember.begin.toFixed(2)}s`,
                ['--ember-sway' as string]: `${ember.sway.toFixed(2)}s`,
                ['--ember-peak' as string]: ember.peak.toFixed(3),
                ['--ember-y0' as string]: `${sceneSize.h + 12}px`,
                ['--ember-y1' as string]: `${(sceneSize.h * 0.08).toFixed(1)}px`,
              }}
            />
          ))}
        </div>
      ) : null}
    </div>
  );
}

/* ==========================================================================
   WPF ContactGlyph (MainWindow.Contact.cs)
   ========================================================================== */

const BUBBLE_SHAPE =
  'M12 3 C6.5 3 2.5 6.6 2.5 11 C2.5 13.4 3.7 15.5 5.6 17 L5 21 L9.2 18.7 C10.1 18.9 11 19 12 19 C17.5 19 21.5 15.4 21.5 11 C21.5 6.6 17.5 3 12 3 Z';
const HEART_SHAPE = 'M12 14.8 L8.9 11.7 A2.05 2.05 0 0 1 12 9.1 A2.05 2.05 0 0 1 15.1 11.7 Z';

function ContactGlyph({ open, size = 28 }: { open: boolean; size?: number }) {
  return (
    <svg width={size} height={size} viewBox="0 0 24 24" aria-hidden="true" style={{ display: 'block', overflow: 'visible' }}>
      {open ? (
        <path
          d="M6 6 L18 18 M18 6 L6 18"
          fill="none"
          stroke="currentColor"
          strokeWidth={2.4}
          strokeLinecap="round"
          strokeLinejoin="round"
        />
      ) : (
        <>
          <path
            d={BUBBLE_SHAPE}
            fill="none"
            stroke="currentColor"
            strokeWidth={1.9}
            strokeLinecap="round"
            strokeLinejoin="round"
          />
          <path d={HEART_SHAPE} fill="currentColor" stroke="none" />
        </>
      )}
    </svg>
  );
}

function systemPrefersArabic(): boolean {
  try {
    const lang = (navigator.language || '').toLowerCase();
    return lang === 'ar' || lang.startsWith('ar-');
  } catch {
    return false;
  }
}

function formatLogTime(date: Date): string {
  try {
    return date.toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit', second: '2-digit', hour12: false });
  } catch {
    return date.toTimeString().slice(0, 8);
  }
}

function rustNoticeAlreadySeen(): boolean {
  try {
    return Boolean(localStorage.getItem(RUST_NOTICE_KEY));
  } catch {
    return false;
  }
}

function logLine(entry: LogEntry): string {
  return `[${formatLogTime(entry.time)}] [${entry.severity}] ${entry.message}`;
}

const CONTACT_ROWS: { key: string; icon: IconName; en: string; ar: string; noteEn: string; noteAr: string }[] = [
  { key: 'report', icon: 'icoReport', en: 'Report a problem', ar: 'أبلغ عن مشكلة', noteEn: 'Or suggest an idea', noteAr: 'أو اقترح فكرة' },
  { key: 'support', icon: 'icoSupport', en: 'Support the project', ar: 'ادعم المشروع', noteEn: 'Goes to the original developer', noteAr: 'يصل إلى المطوّر الأصلي' },
  { key: 'discord', icon: 'discord', en: 'Discord', ar: 'ديسكورد', noteEn: "The original project's server", noteAr: 'سيرفر المشروع الأصلي' },
];

export default function App() {
  const [settings, setSettings] = useState<AppSettings>(DEFAULT_SETTINGS);
  const settingsRef = useRef<AppSettings>(DEFAULT_SETTINGS);
  const [appInfo, setAppInfo] = useState<AppInfo | null>(null);
  const [ready, setReady] = useState(false);
  const [page, setPage] = useState<PageKey>('home');
  const [modal, setModal] = useState<ModalName>(null);
  const [refreshKey, setRefreshKey] = useState(0);
  const [filesRequest, setFilesRequest] = useState<FilesRequest | null>(null);
  const [logs, setLogs] = useState<LogEntry[]>([]);
  const [toasts, setToasts] = useState<ToastItem[]>([]);
  const [updateResult, setUpdateResult] = useState<UpdateResult | null>(null);
  const [updateChecking, setUpdateChecking] = useState(true);
  const [maximized, setMaximized] = useState(false);
  const [contactOpen, setContactOpen] = useState(false);
  const [knocking, setKnocking] = useState(false);
  const [glyphKey, setGlyphKey] = useState(0);
  const [glyphPopped, setGlyphPopped] = useState(false);
  const bumpGlyph = useCallback(() => {
    setGlyphPopped(true);
    setGlyphKey((value) => value + 1);
  }, []);
  const [feedbackSuggestion, setFeedbackSuggestion] = useState(false);
  const [replaySignal, setReplaySignal] = useState(0);
  const [, setOperationActiveState] = useState(false);
  const [active, setActive] = useState(true);
  const [intro, setIntro] = useState<{ leaving: boolean } | null>(null);
  const [rustNoticeOpen, setRustNoticeOpen] = useState(false);
  const [rustNoticePending, setRustNoticePending] = useState(false);
  const [banner, setBanner] = useState<BannerState | null>(null);
  const [pill, setPill] = useState<{ left: number; width: number; ready: boolean }>({ left: 0, width: 0, ready: false });

  const logId = useRef(0);
  const toastId = useRef(0);
  const nonce = useRef(0);
  const saveTimer = useRef<number | null>(null);
  const pendingSave = useRef<AppSettings | null>(null);
  const contentRef = useRef<HTMLDivElement | null>(null);
  const logListRef = useRef<HTMLDivElement | null>(null);
  const followLog = useRef(true);
  const navListRef = useRef<HTMLDivElement | null>(null);
  const navButtonRefs = useRef<Array<HTMLButtonElement | null>>([]);
  const contactRef = useRef<HTMLDivElement | null>(null);
  const contactFabRef = useRef<HTMLButtonElement | null>(null);
  const effectsBtnRef = useRef<HTMLButtonElement | null>(null);
  const themeBtnRef = useRef<HTMLButtonElement | null>(null);
  const prevPageRef = useRef<PageKey>('home');
  const navPlacedRef = useRef(false);
  const activeRef = useRef(true);
  const operationActiveRef = useRef(false);
  const introRef = useRef(false);
  const contactOpenRef = useRef(false);
  const modalRef = useRef<ModalName>(null);

  const knockTimerRef = useRef<number | null>(null);
  const knockingRef = useRef(false);

  const ar = settings.arabic;
  const t = useCallback((en: string, answerAr: string) => (settingsRef.current.arabic ? answerAr : en), []);

  const pushLog = useCallback((severity: Severity, message: string) => {
    const entry: LogEntry = { id: ++logId.current, severity, message, time: new Date() };
    setLogs((prev) => [...prev.slice(-399), entry]);
  }, []);

  const log = useCallback((severity: Severity, message: string) => pushLog(severity, message), [pushLog]);

  const pushToast = useCallback((message: string, kind: 'success' | 'error' | 'info' = 'info') => {
    const id = ++toastId.current;
    setToasts((prev) => [...prev.slice(-3), { id, message, kind }]);
    window.setTimeout(() => {
      setToasts((prev) => prev.filter((item) => item.id !== id));
    }, 4600);
  }, []);

  const persistSettings = useCallback(
    (next: AppSettings, immediate: boolean) => {
      pendingSave.current = next;
      if (saveTimer.current) window.clearTimeout(saveTimer.current);
      saveTimer.current = window.setTimeout(
        () => {
          const value = pendingSave.current;
          if (!value) return;
          pendingSave.current = null;
          api
            .saveSettings(value)
            .then((saved) => {
              settingsRef.current = saved;
            })
            .catch((e) => {
              pushLog('WARNING', `Settings could not be saved: ${e instanceof Error ? e.message : String(e)}`);
            });
        },
        immediate ? 0 : 250,
      );
    },
    [pushLog],
  );

  const updateSettings = useCallback(
    (patch: Partial<AppSettings>, immediate = false) => {
      const next = { ...settingsRef.current, ...patch };
      settingsRef.current = next;
      setSettings(next);
      persistSettings(next, immediate);
    },
    [persistSettings],
  );

  const navigate = useCallback((next: PageKey, options?: { filesReveal?: string; filesPath?: string; filesDuplicates?: boolean }) => {
    if (operationActiveRef.current) {
      const message = settingsRef.current.arabic
        ? 'أكمل العملية الحالية أو ألغها قبل مغادرة هذه الصفحة.'
        : 'Finish or cancel the current operation before leaving this page.';
      pushLog('WARNING', message);
      pushToast(message, 'info');
      return;
    }
    setContactOpen(false);
    setPage((current) => {
      if (current === next) setRefreshKey((value) => value + 1);
      return next;
    });
    if (next === 'files') {
      if (options && (options.filesPath || options.filesReveal !== undefined || options.filesDuplicates)) {
        setFilesRequest({
          nonce: ++nonce.current,
          path: options.filesPath ?? options.filesReveal,
          reveal: options.filesReveal,
          duplicates: options.filesDuplicates,
        });
      } else {
        // Opening File Browser from the sidebar starts at its default home
        // instead of reusing a folder requested earlier by another page.
        setFilesRequest(null);
      }
    }
    window.requestAnimationFrame(() => {
      contentRef.current?.scrollTo({ top: 0, behavior: 'auto' });
    });
  }, [pushLog, pushToast]);

  const openModal = useCallback((next: ModalName) => {
    setContactOpen(false);
    setModal(next);
  }, []);

  const setOperationActive = useCallback((value: boolean) => {
    operationActiveRef.current = value;
    setOperationActiveState(value);
  }, []);

  const checkUpdates = useCallback(
    async (announce = false) => {
      setUpdateChecking(true);
      try {
        const result = await api.checkUpdate();
        setUpdateResult(result);
        if (result.status === 'available') {
          pushLog('INFO', `Update available: v${result.latestVersion} (installed v${result.currentVersion}).`);
          if (announce) pushToast(t(`Version ${result.latestVersion} is available.`, `الإصدار ${result.latestVersion} متاح.`), 'success');
        } else if (result.status === 'up_to_date') {
          pushLog('INFO', `Update check: v${result.currentVersion} is up to date.`);
          if (announce) pushToast(t('Polar Uninstaller is up to date.', 'Polar Uninstaller محدّث.'), 'success');
        } else {
          pushLog('WARNING', `Update check failed: ${result.message ?? 'unknown error'}`);
          if (announce) pushToast(result.message ?? t('The update service could not be reached.', 'تعذر الوصول إلى خدمة التحديث.'), 'error');
        }
      } catch (e) {
        const message = e instanceof Error ? e.message : String(e);
        setUpdateResult({
          status: 'error',
          currentVersion: appInfo?.version ?? '',
          latestVersion: null,
          releaseName: null,
          releaseUrl: 'https://github.com/Ayh-m1/Polar-Uninstaller/releases',
          notes: null,
          publishedAt: null,
          assets: [],
          message,
        });
        pushLog('WARNING', `Update check failed: ${message}`);
        if (announce) pushToast(message, 'error');
      } finally {
        setUpdateChecking(false);
      }
    },
    [appInfo?.version, pushLog, pushToast, t],
  );

  // Initial load: settings + application info.
  // StrictMode runs effects twice in dev; keep the effect re-runnable and
  // ignore the result of the first (cleaned up) run instead of gating it.
  useEffect(() => {
    let alive = true;
    (async () => {
      const [settingsOutcome, infoOutcome, upgradeOutcome] = await Promise.allSettled([
        api.loadSettings(),
        api.getAppInfo(),
        api.isUpgradeUser(),
      ]);
      if (!alive) return;

      let info: AppInfo | null = null;
      if (infoOutcome.status === 'fulfilled') {
        info = infoOutcome.value;
        setAppInfo(info);
      }

      let loaded: AppSettings = { ...DEFAULT_SETTINGS };
      let hadStored = false;
      let loadError: string | null = null;
      if (settingsOutcome.status === 'fulfilled') {
        loaded = { ...DEFAULT_SETTINGS, ...settingsOutcome.value.settings };
        hadStored = settingsOutcome.value.hadStored;
        loadError = settingsOutcome.value.loadError;
        if (!hadStored && systemPrefersArabic()) {
          loaded = { ...loaded, arabic: true };
        }
      } else {
        loadError = settingsOutcome.reason instanceof Error ? settingsOutcome.reason.message : String(settingsOutcome.reason);
      }

      // Keep the selected theme valid and remember the running version silently.
      loaded = { ...loaded, theme: resolveTheme(loaded.theme) };
      const patch: Partial<AppSettings> = {};
      if (settingsOutcome.status === 'fulfilled' && (!hadStored || loaded.theme !== settingsOutcome.value.settings.theme)) {
        patch.theme = loaded.theme;
      }
      if (info && loaded.lastSeenVersion !== info.version) {
        loaded = { ...loaded, lastSeenVersion: info.version };
        patch.lastSeenVersion = info.version;
      }
      settingsRef.current = loaded;
      applyTheme(loaded.theme);
      setSettings(loaded);
      setReady(true);

      // WPF: InitializeEffects(settings.Effects) mounts the opening only when effects are on.
      if (loaded.effects) {
        introRef.current = true;
        setIntro({ leaving: false });
      }

      // One-time notice for people upgrading from the C#/WPF edition. It waits
      // for the opening intro to finish, like WPF ShowUpdateNotice does.
      if (upgradeOutcome.status === 'fulfilled' && upgradeOutcome.value) {
        setRustNoticePending(true);
      }

      if (Object.keys(patch).length > 0) {
        api.saveSettings(loaded).catch((e) => pushLog('WARNING', `Settings could not be saved: ${e instanceof Error ? e.message : String(e)}`));
      }

      if (loadError) pushLog('WARNING', `Settings could not be loaded: ${loadError}`);
      pushLog('INFO', `Polar Uninstaller v${info?.version ?? '1.1.3'} started.`);

      api
        .recordActivity(true)
        .catch(() => undefined);

      // Startup update check runs in the background.
      checkUpdates(false);
    })();
    return () => {
      alive = false;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // Theme, language and direction.
  useEffect(() => {
    applyTheme(settings.theme);
    document.documentElement.lang = settings.arabic ? 'ar' : 'en';
    document.documentElement.dir = settings.arabic ? 'rtl' : 'ltr';
    document.title = 'Polar Uninstaller';
  }, [settings.theme, settings.arabic]);

  // Keep synchronous mirrors for timers and event handlers.
  useEffect(() => {
    activeRef.current = active;
  }, [active]);
  useEffect(() => {
    contactOpenRef.current = contactOpen;
  }, [contactOpen]);
  useEffect(() => {
    modalRef.current = modal;
  }, [modal]);

  // Window active state (WPF IsActive).
  useEffect(() => {
    const onFocus = () => setActive(true);
    const onBlur = () => setActive(false);
    const onVisibility = () => setActive(document.visibilityState === 'visible' && document.hasFocus());
    window.addEventListener('focus', onFocus);
    window.addEventListener('blur', onBlur);
    document.addEventListener('visibilitychange', onVisibility);
    return () => {
      window.removeEventListener('focus', onFocus);
      window.removeEventListener('blur', onBlur);
      document.removeEventListener('visibilitychange', onVisibility);
    };
  }, []);

  // Custom window caption: track the maximized state so the restore glyph stays in sync.
  useEffect(() => {
    let alive = true;
    let unlisten: (() => void) | undefined;
    try {
      const win = getCurrentWindow();
      win
        .isMaximized()
        .then((value) => {
          if (alive) setMaximized(value);
        })
        .catch(() => undefined);
      win
        .onResized(() => {
          win
            .isMaximized()
            .then((value) => {
              if (alive) setMaximized(value);
            })
            .catch(() => undefined);
        })
        .then((fn) => {
          unlisten = fn;
        })
        .catch(() => undefined);
    } catch {
      // Not running inside Tauri (plain browser preview).
    }
    return () => {
      alive = false;
      unlisten?.();
    };
  }, []);

  // Global keyboard shortcuts: Ctrl+1..6 switch pages, F1 opens the shortcut guide.
  useEffect(() => {
    const handler = (event: KeyboardEvent) => {
      if (rustNoticeOpen) return;
      const target = event.target as HTMLElement | null;
      const tag = target?.tagName;
      const typing = tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || target?.isContentEditable;
      if (event.key === 'F1') {
        event.preventDefault();
        setModal((current) => current ?? 'shortcuts');
        return;
      }
      if (event.key === 'Escape' && contactOpenRef.current) {
        setContactOpen(false);
        setGlyphKey((value) => value + 1);
        contactFabRef.current?.focus();
        return;
      }
      if (typing) return;
      if ((event.ctrlKey || event.metaKey) && !event.shiftKey && !event.altKey) {
        const index = ['1', '2', '3', '4', '5', '6'].indexOf(event.key);
        if (index >= 0) {
          event.preventDefault();
          navigate(PAGE_KEYS[index]);
        }
      }
    };
    window.addEventListener('keydown', handler);
    return () => window.removeEventListener('keydown', handler);
  }, [navigate, rustNoticeOpen]);

  // Close the contact menu when clicking outside of it.
  useEffect(() => {
    if (!contactOpen) return;
    const handler = (event: MouseEvent) => {
      if (contactRef.current && !contactRef.current.contains(event.target as Node)) {
        setContactOpen(false);
        setGlyphKey((value) => value + 1);
      }
    };
    document.addEventListener('mousedown', handler);
    return () => document.removeEventListener('mousedown', handler);
  }, [contactOpen]);

  // Keep the activity log scrolled to the newest entry when it is open and it is following it.
  useEffect(() => {
    if (settings.logCollapsed) return;
    const list = logListRef.current;
    if (!list || !followLog.current) return;
    list.scrollTop = list.scrollHeight;
  }, [logs, settings.logCollapsed]);

  // ----- Opening intro lifecycle (WPF ShowOpening / PlayOpeningAsync / CloseOpening) -----
  const closeIntro = useCallback(() => {
    if (!introRef.current) return;
    introRef.current = false;
    setIntro((current) => (current ? { leaving: true } : current));
    setReplaySignal((value) => value + 1);
    window.setTimeout(() => setIntro(null), 500);
  }, []);

  useEffect(() => {
    if (!intro || intro.leaving) return;
    const timer = window.setTimeout(closeIntro, 2100);
    return () => window.clearTimeout(timer);
  }, [intro, closeIntro]);

  // Show the upgrade notice once the opening intro is gone (or immediately when
  // effects are off). The Rust command only reports upgrades from the C# app.
  useEffect(() => {
    if (!ready || !rustNoticePending || intro) return;
    setRustNoticePending(false);
    if (!rustNoticeAlreadySeen()) setRustNoticeOpen(true);
  }, [ready, rustNoticePending, intro]);

  // ----- Periodic notice (WPF MainWindow.Banner.cs) -----
  const bannerRef = useRef<BannerState | null>(null);
  bannerRef.current = banner;
  const bannerHoverRef = useRef(false);
  const showHideRef = useRef(true);
  const bannerApiRef = useRef<{
    hide: () => void;
    openChoices: () => void;
    stopForever: () => void;
  } | null>(null);

  const bannerMustWait = useCallback(() => {
    return (
      !activeRef.current ||
      document.visibilityState === 'hidden' ||
      introRef.current ||
      bannerRef.current !== null ||
      contactOpenRef.current ||
      modalRef.current === 'themes' ||
      operationActiveRef.current
    );
  }, []);

  useEffect(() => {
    if (!ready) return;
    let timer = 0;
    let hideTimer = 0;
    let stopped = false;
    let shownId = 0;

    const hideBanner = () => {
      if (hideTimer) {
        window.clearTimeout(hideTimer);
        hideTimer = 0;
      }
      const current = bannerRef.current;
      if (!current || current.leaving) {
        if (!stopped) {
          window.clearInterval(timer);
          timer = window.setInterval(showBanner, 53000);
        }
        return;
      }
      const id = current.id;
      showHideRef.current = false;
      setBanner({ ...current, leaving: true });
      window.setTimeout(() => {
        setBanner((value) => (value && value.id === id ? null : value));
      }, 220);
      if (!stopped) {
        // 53 seconds of rest and 7 on screen: one a minute.
        window.clearInterval(timer);
        timer = window.setInterval(showBanner, 53000);
      }
    };

    const hideTick = () => {
      if (bannerRef.current && bannerHoverRef.current) {
        hideTimer = window.setTimeout(hideTick, 2000);
        return;
      }
      hideBanner();
    };

    const showBanner = () => {
      if (bannerMustWait()) return;
      if (hideTimer) window.clearTimeout(hideTimer);
      shownId += 1;
      showHideRef.current = true;
      setBanner({ id: shownId, choices: false, leaving: false });
      hideTimer = window.setTimeout(hideTick, 7000);
    };

    bannerApiRef.current = {
      hide: hideBanner,
      openChoices: () => {
        if (hideTimer) {
          window.clearTimeout(hideTimer);
          hideTimer = 0;
        }
        setBanner((current) => {
          if (!current || current.choices || current.leaving) return current;
          return { ...current, choices: true };
        });
      },
      stopForever: () => {
        stopped = true;
        window.clearInterval(timer);
        hideBanner();
      },
    };

    // First tick after 5 seconds, then every 53 seconds.
    timer = window.setInterval(showBanner, 53000);
    const first = window.setTimeout(() => {
      window.clearInterval(timer);
      timer = window.setInterval(showBanner, 53000);
      showBanner();
    }, 5000);

    return () => {
      window.clearTimeout(first);
      window.clearInterval(timer);
      if (hideTimer) window.clearTimeout(hideTimer);
      bannerApiRef.current = null;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [ready]);

  // WPF PreviewMouseDown: a click outside the notice hides it.
  useEffect(() => {
    const onDown = () => {
      if (bannerRef.current && showHideRef.current && !bannerHoverRef.current) bannerApiRef.current?.hide();
    };
    document.addEventListener('mousedown', onDown, true);
    return () => document.removeEventListener('mousedown', onDown, true);
  }, []);

  // ----- Contact knock timer (35 s first, then every 60 s) -----
  const knock = useCallback(() => {
    if (!settingsRef.current.effects || knockingRef.current) return;
    if (bannerMustWait()) return;
    knockingRef.current = true;
    setKnocking(true);
    if (knockTimerRef.current) window.clearTimeout(knockTimerRef.current);
    // WPF: button taps end at 640 ms and the ripple ends at 110 + 2 * 300 = 710 ms.
    knockTimerRef.current = window.setTimeout(() => {
      knockingRef.current = false;
      setKnocking(false);
    }, 720);
  }, [bannerMustWait]);

  useEffect(() => {
    if (!ready) return;
    let interval = 35000;
    let timer = 0;
    const tick = () => {
      interval = 60000;
      knock();
      timer = window.setTimeout(tick, interval);
    };
    timer = window.setTimeout(tick, interval);
    return () => {
      window.clearTimeout(timer);
      if (knockTimerRef.current) window.clearTimeout(knockTimerRef.current);
    };
  }, [ready, knock]);

  // ----- Navigation pill (WPF NavPill glide) -----
  const activeIndex = PAGES.findIndex((item) => item.key === page);
  const placePill = useCallback(() => {
    const list = navListRef.current;
    const button = navButtonRefs.current[activeIndex];
    if (!list || !button) return;
    const left = button.offsetLeft;
    const width = button.offsetWidth;
    setPill((current) => {
      if (Math.abs(current.left - left) < 0.5 && Math.abs(current.width - width) < 0.5) return current;
      return { left, width, ready: current.ready };
    });
  }, [activeIndex]);

  useLayoutEffect(() => {
    placePill();
    const id = window.requestAnimationFrame(placePill);
    if (!navPlacedRef.current) {
      navPlacedRef.current = true;
      window.setTimeout(() => setPill((current) => (current.ready ? current : { ...current, ready: true })), 80);
    }
    return () => window.cancelAnimationFrame(id);
  }, [placePill, ar, settings.theme]);

  useEffect(() => {
    const list = navListRef.current;
    if (!list) return;
    const schedule = () => window.requestAnimationFrame(placePill);
    let observer: ResizeObserver | undefined;
    if (typeof ResizeObserver !== 'undefined') {
      observer = new ResizeObserver(schedule);
      observer.observe(list);
    }
    window.addEventListener('resize', schedule);
    document.fonts?.ready.then(schedule).catch(() => undefined);
    return () => {
      observer?.disconnect();
      window.removeEventListener('resize', schedule);
    };
  }, [placePill]);

  // WPF NavigateTo: non-home pages rise in; the active nav icon pops on navigation.
  useLayoutEffect(() => {
    if (!ready) return;
    const previous = prevPageRef.current;
    if (previous === page) return;
    prevPageRef.current = page;
    if (page !== 'home') {
      const host = contentRef.current?.firstElementChild;
      playEnter(host, 18, 0, 340);
    }
    const icon = navButtonRefs.current[PAGES.findIndex((item) => item.key === page)]?.querySelector('svg');
    playPop(icon, 420);
  }, [page, ready]);

  const toggleEffects = () => {
    const next = !settingsRef.current.effects;
    if (next) burstFromElement(effectsBtnRef.current, true);
    updateSettings({ effects: next });
    pushLog('INFO', `Effects ${next ? 'enabled' : 'disabled'}.`);
    pushToast(
      next ? t('Effects enabled.', 'تم تشغيل التأثيرات.') : t('Effects disabled.', 'تم إيقاف التأثيرات.'),
      'info',
    );
  };

  const toggleLanguage = () => {
    const next = !settingsRef.current.arabic;
    updateSettings({ arabic: next }, true);
    pushLog('INFO', `Language changed to ${next ? 'Arabic' : 'English'}.`);
  };

  // WPF ChangeTheme: snapshot the old window look, apply the theme, then open a circular reveal.
  const applyThemeWithReveal = useCallback((name: string, originX?: number, originY?: number) => {
    const resolved = resolveTheme(name);
    const rootEl = document.documentElement;
    const oldTheme = rootEl.dataset.theme ?? '';
    const oldMode = rootEl.dataset.mode ?? '';
    const oldRootStyle = rootEl.style.cssText;
    const effectsOn = settingsRef.current.effects;
    let snapshot: HTMLElement | null = null;
    if (effectsOn) {
      // WPF Decor.Snapshot(WindowSurface) runs before Render(false): clone the shell while it still
      // carries the old theme's inline colours. The gallery dialog closes before the snapshot in WPF,
      // so it is stripped from the copy.
      const shell = document.querySelector<HTMLElement>('.app-shell');
      if (shell) {
        snapshot = shell.cloneNode(true) as HTMLElement;
        snapshot.querySelectorAll('.modal-overlay, .toast-stack').forEach((el) => el.remove());
      }
    }
    let x = originX;
    let y = originY;
    if (x === undefined || y === undefined) {
      const rect = themeBtnRef.current?.getBoundingClientRect();
      x = rect ? rect.left + rect.width / 2 : window.innerWidth / 2;
      y = rect ? rect.top + rect.height / 2 : 28;
    }
    const ox = x;
    const oy = y;
    applyTheme(resolved);
    if (!effectsOn) return;
    // Wait for the gallery to unmount and the new theme to commit, then lay the old look over it.
    window.requestAnimationFrame(() => {
      const liveShell = document.querySelector<HTMLElement>('.app-shell');
      playThemeReveal(oldTheme, oldMode, oldRootStyle, snapshot, liveShell, ox, oy);
    });
  }, []);

  const clearLogs = () => setLogs([]);

  const minimizeWindow = () => {
    try {
      getCurrentWindow().minimize().catch(() => undefined);
    } catch {
      // ignore
    }
  };
  const toggleMaximizeWindow = () => {
    try {
      getCurrentWindow().toggleMaximize().catch(() => undefined);
    } catch {
      // ignore
    }
  };
  const closeWindow = () => {
    try {
      getCurrentWindow().close().catch(() => undefined);
    } catch {
      // ignore
    }
  };
  const startDraggingWindow = (event: React.MouseEvent<HTMLElement>) => {
    if (event.button !== 0) return;
    if ((event.target as HTMLElement).closest('button')) return;
    try {
      getCurrentWindow().startDragging().catch(() => undefined);
    } catch {
      // ignore
    }
  };
  const toggleMaximizeFromTitle = (event: React.MouseEvent<HTMLElement>) => {
    if ((event.target as HTMLElement).closest('button')) return;
    toggleMaximizeWindow();
  };

  const openFeedback = useCallback((suggestion: boolean) => {
    setFeedbackSuggestion(suggestion);
    setContactOpen(false);
    bumpGlyph();
    setModal('feedback');
  }, [bumpGlyph]);

  const closeRustNotice = useCallback(() => {
    try {
      localStorage.setItem(RUST_NOTICE_KEY, '1');
    } catch {
      // The notice still closes even if local storage is unavailable.
    }
    setRustNoticeOpen(false);
  }, []);

  const openRustNoticeFeedback = useCallback(() => {
    closeRustNotice();
    openFeedback(true);
  }, [closeRustNotice, openFeedback]);

  const contactAction = (key: string) => {
    setContactOpen(false);
    bumpGlyph();
    if (key === 'report') openFeedback(false);
    else if (key === 'support') setModal('support');
    else api.openUrl('https://discord.gg/plr').catch((e) => pushToast(String(e.message ?? e), 'error'));
  };

  const bannerChoice = (kind: 'report' | 'suggestion' | 'support') => {
    bannerApiRef.current?.hide();
    if (kind === 'report') openFeedback(false);
    else if (kind === 'suggestion') openFeedback(true);
    else setModal('support');
  };

  const contextValue = useMemo<AppContextValue>(
    () => ({
      t,
      ar,
      settings,
      updateSettings,
      log,
      navigate,
      openModal,
      toast: pushToast,
      appInfo,
      refreshKey,
      replaySignal,
      setOperationActive,
      applyThemeWithReveal,
      toggleEffects,
    }),
    [t, ar, settings, updateSettings, log, navigate, openModal, pushToast, appInfo, refreshKey, replaySignal, setOperationActive, applyThemeWithReveal],
  );

  const logCollapsed = settings.logCollapsed;
  const latestLog = logs.length > 0 ? logs[logs.length - 1] : null;
  const resolved = resolveTheme(settings.theme);
  const palette = THEMES[resolved];
  const accentHex = palette.accent;
  const lightScene = isSceneLightTheme(resolved);

  const updateLabel = () => {
    if (updateChecking && !updateResult) return t('◌  Checking…', '◌  جارٍ التحقق…');
    const status = updateResult?.status;
    if (status === 'available') return t(`↓  Update available · ${updateResult?.latestVersion}`, `↓  تحديث متاح · ${updateResult?.latestVersion}`);
    if (status === 'up_to_date') return t('✓  Up to date', '✓  أحدث إصدار');
    if (status === 'error') return t('⚠  Check failed', '⚠ تعذر الفحص');
    return t('Checking…', 'جارٍ التحقق…');
  };

  if (!ready) {
    return (
      <div className="splash-screen" dir="ltr">
        <div className="splash-ring" />
        <div className="splash-logo">
          <PolarLogo size={104} />
        </div>
      </div>
    );
  }

  const bannerVisible = banner !== null;

  return (
    <AppContext.Provider value={contextValue}>
      <div className={`app-shell ${ar ? 'is-rtl' : ''}`} data-effects={settings.effects ? 'on' : 'off'}>
        <BackgroundDecor running={settings.effects && active} accentHex={accentHex} lightTheme={lightScene} />

        <header
          className="titlebar"
          dir="ltr"
          onMouseDown={startDraggingWindow}
          onDoubleClick={toggleMaximizeFromTitle}
        >
          <div className="titlebar-brand">
            <img src="/polar-icon.png" width={16} height={16} alt="" draggable={false} />
            <span>Polar Uninstaller</span>
          </div>
          <div className="titlebar-right">
            <div className="titlebar-commands">
              <button
                type="button"
                className={`tb-update ${updateResult?.status === 'available' ? 'available' : ''}`}
                onClick={() => openModal('update')}
                title={t('Open Update Center', 'افتح مركز التحديث')}
              >
                {updateLabel()}
              </button>
              <button
                type="button"
                className="tb-link"
                ref={themeBtnRef}
                onClick={() => openModal('themes')}
                title={t('Appearance', 'المظهر')}
              >
                <Icon name="palette" size={14} strokeWidth={1.6} />
                <span>{t('Theme ▾', 'المظهر ▾')}</span>
              </button>
              <button type="button" className="tb-link" onClick={toggleLanguage} title={t('Switch language', 'تبديل اللغة')}>
                <span>{ar ? 'English' : 'العربية'}</span>
              </button>
              <button
                type="button"
                ref={effectsBtnRef}
                className={`tb-effect ${settings.effects ? 'on' : ''}`}
                onClick={toggleEffects}
                title={settings.effects ? t('Turn effects off', 'إيقاف المؤثرات') : t('Turn effects on', 'تشغيل المؤثرات')}
                aria-label={t('Toggle effects', 'تبديل المؤثرات')}
              >
                <Icon name="spark" size={17} strokeWidth={1.6} />
              </button>
            </div>
            <div className="caption-buttons">
              <button type="button" className="caption-btn" onClick={minimizeWindow} title={t('Minimize', 'تصغير')} aria-label={t('Minimize', 'تصغير')}>
                <svg width="12" height="12" viewBox="0 0 12 12" aria-hidden="true"><path d="M1 6h10" /></svg>
              </button>
              <button
                type="button"
                className="caption-btn"
                onClick={toggleMaximizeWindow}
                title={maximized ? t('Restore', 'استعادة الحجم') : t('Maximize', 'تكبير')}
                aria-label={maximized ? t('Restore', 'استعادة الحجم') : t('Maximize', 'تكبير')}
              >
                {maximized ? (
                  <svg width="12" height="12" viewBox="0 0 12 12" aria-hidden="true"><path d="M2 4h6v6H2zM4 4V2h6v6H8" /></svg>
                ) : (
                  <svg width="12" height="12" viewBox="0 0 12 12" aria-hidden="true"><path d="M1 1h10v10H1z" /></svg>
                )}
              </button>
              <button type="button" className="caption-btn close" onClick={closeWindow} title={t('Close', 'إغلاق')} aria-label={t('Close', 'إغلاق')}>
                <svg width="12" height="12" viewBox="0 0 12 12" aria-hidden="true"><path d="M1 1l10 10M11 1L1 11" /></svg>
              </button>
            </div>
          </div>
        </header>

        <div className="app-frame">
          <nav className="top-nav" aria-label={t('Main navigation', 'التنقل الرئيسي')}>
            <div className="nav-track">
              <div className="nav-host" ref={navListRef}>
                <span
                  className={`nav-pill ${pill.ready ? 'ready' : ''}`}
                  style={{ transform: `translateX(${pill.left}px)`, width: pill.width }}
                  aria-hidden="true"
                />
                {PAGES.map((item, index) => {
                  const isActive = page === item.key;
                  return (
                    <button
                      key={item.key}
                      ref={(el) => {
                        navButtonRefs.current[index] = el;
                      }}
                      type="button"
                      className={`nav-tab ${isActive ? 'active' : ''}`}
                      onClick={() => navigate(item.key)}
                      title={`${t(item.en, item.ar)}  (Ctrl+${index + 1})`}
                      aria-current={isActive ? 'page' : undefined}
                    >
                      <span className="nav-tab-icon"><Icon name={item.icon} size={20} strokeWidth={1.6} /></span>
                      <span className="nav-tab-label">{t(item.en, item.ar)}</span>
                    </button>
                  );
                })}
              </div>
            </div>
          </nav>

          <main className="app-content" ref={contentRef}>
            {page === 'home' ? <Home /> : null}
            {page === 'uninstall' ? <Uninstaller /> : null}
            {page === 'cleaner' ? <Cleaner /> : null}
            {page === 'dashboard' ? <Dashboard /> : null}
            {page === 'files' ? <FileBrowser request={filesRequest} /> : null}
            {page === 'whatsnew' ? <WhatsNew /> : null}
          </main>

          <footer className={`activity-log ${logCollapsed ? 'collapsed' : ''}`}>
            <div className="activity-head">
              <span className="activity-title">{t('Activity Log', 'سجل النشاط')}</span>
              {logCollapsed && latestLog ? (
                <span className={`activity-latest sev-${latestLog.severity}`} title={logLine(latestLog)}>{logLine(latestLog)}</span>
              ) : (
                <span className="activity-latest" />
              )}
              <div className="activity-actions">
                <button type="button" className="activity-btn" onClick={clearLogs} disabled={logs.length === 0}>
                  {t('Clear', 'مسح')}
                </button>
                <button
                  type="button"
                  className="activity-btn icon-only"
                  onClick={() => updateSettings({ logCollapsed: !logCollapsed }, true)}
                  title={logCollapsed ? t('Expand log', 'توسيع السجل') : t('Collapse log', 'طي السجل')}
                  aria-label={logCollapsed ? t('Expand log', 'توسيع السجل') : t('Collapse log', 'طي السجل')}
                >
                  <Icon name={logCollapsed ? 'chevronUp' : 'chevronDown'} size={13} />
                </button>
                <span className="activity-version" dir="ltr">v{appInfo?.version ?? '1.1.3'} · Polar</span>
              </div>
            </div>
            {!logCollapsed ? (
              <div
                className="activity-list"
                ref={logListRef}
                onScroll={(event) => {
                  const el = event.currentTarget;
                  followLog.current = el.scrollHeight - el.scrollTop - el.clientHeight < 24;
                }}
              >
                {logs.length === 0 ? (
                  <div className="activity-empty">{t('No activity recorded yet.', 'لم يُسجَّل أي نشاط بعد.')}</div>
                ) : (
                  logs.map((entry) => (
                    <div key={entry.id} className={`activity-entry sev-${entry.severity}`}>
                      {logLine(entry)}
                    </div>
                  ))
                )}
              </div>
            ) : null}
          </footer>

          <div className={`contact-layer ${contactOpen ? 'open' : ''}`} ref={contactRef}>
            {contactOpen ? (
              <div className="contact-menu">
                {CONTACT_ROWS.map((row, index) => (
                  <button
                    key={row.key}
                    type="button"
                    className="contact-row"
                    style={{ animationDelay: `${(CONTACT_ROWS.length - 1 - index) * 50}ms` }}
                    onClick={() => contactAction(row.key)}
                  >
                    <span className="contact-badge"><Icon name={row.icon} size={21} strokeWidth={1.6} /></span>
                    <span className="contact-words">
                      <strong>{t(row.en, row.ar)}</strong>
                      <small>{t(row.noteEn, row.noteAr)}</small>
                    </span>
                  </button>
                ))}
              </div>
            ) : null}
            <div className="contact-corner">
              <span className={`contact-ripple ${knocking ? 'knocking' : ''}`} aria-hidden="true" />
              <button
                type="button"
                ref={contactFabRef}
                className={`contact-fab ${knocking ? 'knocking' : ''}`}
                onClick={() => {
                  setContactOpen((value) => !value);
                  bumpGlyph();
                }}
                title={t('Help and support', 'المساعدة والدعم')}
                aria-label={t('Help and support', 'المساعدة والدعم')}
                aria-expanded={contactOpen}
              >
                <span className={glyphPopped ? 'contact-glyph-pop' : 'contact-glyph-static'} key={glyphKey}>
                  <ContactGlyph open={contactOpen} size={28} />
                </span>
              </button>
            </div>
          </div>
        </div>

        {modal === 'themes' ? <ThemeGallery onClose={() => setModal(null)} /> : null}
        {modal === 'update' ? (
          <UpdateCenter
            onClose={() => setModal(null)}
            onResult={(result) => {
              setUpdateResult(result);
              setUpdateChecking(false);
            }}
          />
        ) : null}
        {modal === 'support' ? <SupportDonate onClose={() => setModal(null)} /> : null}
        {modal === 'feedback' ? <Feedback suggestion={feedbackSuggestion} onClose={() => setModal(null)} /> : null}
        {modal === 'quarantine' ? <Quarantine onClose={() => { setModal(null); setRefreshKey((v) => v + 1); }} /> : null}
        {modal === 'shortcuts' ? <Shortcuts onClose={() => setModal(null)} /> : null}

        {bannerVisible && banner ? (
          <div
            className={`notice-banner ${banner.leaving ? 'is-leaving' : ''}`}
            dir={ar ? 'rtl' : 'ltr'}
            role="status"
            aria-live="polite"
            onMouseEnter={() => {
              bannerHoverRef.current = true;
            }}
            onMouseLeave={() => {
              bannerHoverRef.current = false;
            }}
          >
            <div className="notice-top">
              <button
                type="button"
                className="notice-open"
                onClick={() => bannerApiRef.current?.openChoices()}
                aria-label={t(
                  'Want to support the app, suggest something or report a problem? Tap here',
                  'ودك تدعم البرنامج، أو عندك اقتراح أو بلاغ؟ اضغط هنا',
                )}
              >
                <span className="notice-badge"><ContactGlyph open={false} size={28} /></span>
                <span className="notice-words">
                  <span className="notice-title" dir="ltr">Polar Uninstaller</span>
                  <span className="notice-message">
                    {t(
                      'Want to support the app, suggest something or report a problem? Tap here',
                      'ودك تدعم البرنامج، أو عندك اقتراح أو بلاغ؟ اضغط هنا',
                    )}
                  </span>
                </span>
              </button>
              <button
                type="button"
                className="notice-close"
                onClick={() => bannerApiRef.current?.stopForever()}
                title={t('Hide until the next launch', 'إخفاء حتى التشغيل القادم')}
                aria-label={t('Hide until the next launch', 'إخفاء حتى التشغيل القادم')}
              >
                ×
              </button>
            </div>
            {banner.choices ? (
              <div className="notice-choices">
                {(
                  [
                    { key: 'report', label: t('Report', 'بلاغ'), primary: true },
                    { key: 'suggestion', label: t('Suggestion', 'اقتراح'), primary: false },
                    { key: 'support', label: t('Support', 'دعم'), primary: false },
                  ] as const
                ).map((choice, index) => (
                  <button
                    key={choice.key}
                    type="button"
                    className={`notice-choice ${choice.primary ? 'is-primary' : ''}`}
                    style={{ animationDelay: `${index * 50}ms` }}
                    onClick={() => bannerChoice(choice.key)}
                  >
                    {choice.label}
                  </button>
                ))}
              </div>
            ) : null}
          </div>
        ) : null}

        {intro ? <IntroOverlay leaving={intro.leaving} onClose={closeIntro} /> : null}

        <div className="toast-stack" aria-live="polite">
          {toasts.map((toast) => (
            <div key={toast.id} className={`toast toast-${toast.kind}`}>
              <Icon name={toast.kind === 'success' ? 'check' : toast.kind === 'error' ? 'warning' : 'info'} size={16} />
              <span>{toast.message}</span>
              <button type="button" className="toast-close" onClick={() => setToasts((prev) => prev.filter((item) => item.id !== toast.id))} aria-label={t('Dismiss', 'إغلاق')}>
                <Icon name="close" size={13} />
              </button>
            </div>
          ))}
        </div>
      </div>

      <RustNotice open={rustNoticeOpen} onClose={closeRustNotice} onFeedback={openRustNoticeFeedback} />
    </AppContext.Provider>
  );
}
