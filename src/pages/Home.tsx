import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { api } from '../api';
import { useApp } from '../context';
import { countUp, playEnter } from '../effects';
import { formatNumber } from '../format';
import { Icon, type IconName } from '../icons';
import type { HomeSummary } from '../types';

/** Compact binary size matching WPF DisplayFormat.Size: "#,##0.## UNIT". */
function compactSize(bytes: number): string {
  if (!Number.isFinite(bytes)) return '—';
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let value = Math.abs(bytes);
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit += 1;
  }
  const formatted = new Intl.NumberFormat('en-US', {
    maximumFractionDigits: unit === 0 ? 0 : 2,
  }).format(bytes < 0 ? -value : value);
  return `${formatted} ${units[unit]}`;
}

function Dial({ used, low }: { used: number; low: boolean }) {
  const marks = 72;
  const centre = 180;
  const inner = 136;
  const outer = 164;
  const fraction = Math.max(0, Math.min(1, used));
  const lit = Math.min(marks, Math.max(fraction > 0 ? 1 : 0, Math.round(fraction * marks)));
  return (
    <svg className="home-dial-svg" width="360" height="360" viewBox="0 0 360 360" aria-hidden="true">
      {Array.from({ length: marks }, (_, index) => {
        const angle = ((135 + (270 * index) / (marks - 1)) * Math.PI) / 180;
        const x1 = centre + inner * Math.cos(angle);
        const y1 = centre + inner * Math.sin(angle);
        const x2 = centre + outer * Math.cos(angle);
        const y2 = centre + outer * Math.sin(angle);
        return (
          <g key={index}>
            <line className="dial-track" x1={x1} y1={y1} x2={x2} y2={y2} />
            {index < lit ? (
              <line
                className={`dial-lit ${low ? 'low' : ''}`}
                x1={x1}
                y1={y1}
                x2={x2}
                y2={y2}
                style={{ animationDelay: `${80 + index * 13}ms` }}
              />
            ) : null}
          </g>
        );
      })}
    </svg>
  );
}

export default function Home() {
  const { t, ar, settings, navigate, log, refreshKey, replaySignal, toggleEffects } = useApp();
  const [summary, setSummary] = useState<HomeSummary | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [driveLetter, setDriveLetter] = useState<string | null>(null);
  const [shownCount, setShownCount] = useState<number | null>(null);
  const [shownFree, setShownFree] = useState<number | null>(null);
  const introRef = useRef<HTMLDivElement | null>(null);
  const actionRefs = useRef<Array<HTMLButtonElement | null>>([]);
  const countedRef = useRef(false);
  const countCancelRef = useRef<(() => void) | null>(null);
  const freeCancelRef = useRef<(() => void) | null>(null);

  useEffect(() => {
    let alive = true;
    setLoading(true);
    setError(null);
    api
      .homeSummary()
      .then((value) => {
        if (!alive) return;
        setSummary(value);
      })
      .catch((e) => {
        if (!alive) return;
        setError(String(e.message ?? e));
        log('ERROR', `Home summary failed: ${String(e.message ?? e)}`);
      })
      .finally(() => {
        if (alive) setLoading(false);
      });
    return () => {
      alive = false;
    };
  }, [refreshKey, log]);

  const drives = summary?.drives ?? [];
  const drive = useMemo(() => {
    if (!summary) return null;
    if (driveLetter) {
      const picked = summary.drives.find((d) => d.letter.toUpperCase() === driveLetter.toUpperCase());
      if (picked) return picked;
    }
    const sys = summary.drives.find((d) => d.letter.toUpperCase() === summary.systemDrive.replace(':', '').toUpperCase());
    return sys ?? summary.drives[0] ?? null;
  }, [summary, driveLetter]);

  const hour = new Date().getHours();
  const greeting = hour >= 4 && hour < 12
    ? t('Good morning', 'صباح الخير')
    : hour >= 12 && hour < 17
      ? t('Good afternoon', 'مساء الخير')
      : t('Good evening', 'مساء الخير');
  const day = hour >= 5 && hour < 17;

  const used = drive ? Math.max(0, Math.min(drive.total, drive.total - drive.free)) : 0;
  const low = drive ? drive.free < drive.total / 10 : false;

  // WPF HomeView.PlayEntrance: intro rises 18 over 340 ms; actions rise 22, 140 + 60 * order.
  const playEntrance = useCallback(() => {
    playEnter(introRef.current, 18, 0, 340);
    actionRefs.current.forEach((el, index) => playEnter(el, 22, 140 + 60 * index, 340));
  }, []);

  // WPF ShowDrive: free space counts up from 0 over 1100 ms; Replay counts it again.
  const playDriveCount = useCallback((free: number) => {
    freeCancelRef.current?.();
    freeCancelRef.current = countUp(0, free, 1100, (value) => setShownFree(value));
  }, []);

  useEffect(() => {
    playEntrance();
    return () => {
      countCancelRef.current?.();
      freeCancelRef.current?.();
    };
  }, [playEntrance]);

  // WPF Replay after the opening clears: entrance again and the drive counter again.
  useEffect(() => {
    if (replaySignal === 0) return;
    playEntrance();
    if (drive) playDriveCount(drive.free);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [replaySignal]);

  // First verified snapshot: program count counts up 0 -> total over 900 ms (WPF Motion.Count).
  useEffect(() => {
    if (!summary) return;
    if (!countedRef.current) {
      countedRef.current = true;
      countCancelRef.current?.();
      countCancelRef.current = countUp(0, summary.programs, 900, (value) => setShownCount(Math.round(value)));
    } else {
      countCancelRef.current?.();
      setShownCount(summary.programs);
    }
  }, [summary]);

  useEffect(() => {
    if (!drive) {
      freeCancelRef.current?.();
      setShownFree(null);
      return;
    }
    playDriveCount(drive.free);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [drive?.letter, drive?.free]);

  const cards: { key: 'uninstall' | 'cleaner' | 'dashboard' | 'files'; icon: IconName; title: string; desc: string }[] = [
    { key: 'uninstall', icon: 'navUninstall', title: t('Deep Uninstaller', 'الإزالة العميقة'), desc: t('Remove an app or game and the files it leaves behind.', 'احذف برنامجًا أو لعبة مع الملفات التي تبقى بعدها.') },
    { key: 'cleaner', icon: 'navCleaner', title: t('Quick Cleaner', 'التنظيف السريع'), desc: t('Scan temporary files and delete the ones you pick.', 'افحص الملفات المؤقتة واحذف ما تختاره منها.') },
    { key: 'dashboard', icon: 'navDashboard', title: t('Dashboard', 'لوحة المعلومات'), desc: t('See what is filling your drives.', 'اعرف ما الذي يملأ أقراصك.') },
    { key: 'files', icon: 'navFiles', title: t('File Browser', 'متصفح الملفات'), desc: t('Browse folders by size and find duplicates.', 'تصفّح مجلداتك وأحجامها وابحث عن المكرر.') },
  ];

  return (
    <div className="home-wpf">
      <div className="home-top">
        <div className="home-intro" ref={introRef}>
          <div className="home-greeting">
            <Icon name={day ? 'sun' : 'moon'} size={19} strokeWidth={1.7} />
            <span>{greeting}</span>
          </div>
          <h1 className="home-heading">{t('A cleaner PC starts here', 'نظافة جهازك تبدأ من هنا')}</h1>
          <p className="home-subtitle">
            {t('Remove apps with their leftovers, or free up space from temporary files.', 'احذف البرامج مع بقاياها، أو أخلِ مساحة من الملفات المؤقتة.')}
          </p>
          <div className="home-actions">
            <button type="button" className="wpf-btn wpf-primary home-cta" onClick={() => navigate('uninstall')}>
              {t('Show programs', 'عرض البرامج')}
            </button>
            <button type="button" className="wpf-btn home-cta" onClick={() => navigate('cleaner')}>
              {t('Quick clean', 'تنظيف سريع')}
            </button>
            <button
              type="button"
              className={`wpf-btn home-cta ${settings.effects ? 'wpf-primary' : ''}`}
              onClick={toggleEffects}
              title={settings.effects ? t('Turn effects off', 'إيقاف المؤثرات') : t('Turn effects on', 'تشغيل المؤثرات')}
            >
              {settings.effects ? t('Effects: On', 'المؤثرات: مفعّلة') : t('Effects: Off', 'المؤثرات: متوقفة')}
            </button>
          </div>
          <div className="home-count">
            {error ? (
              <>
                <strong>-</strong>
                <span>{t('Scan unavailable', 'تعذر الفحص')}</span>
              </>
            ) : loading && !summary ? (
              <>
                <strong>.</strong>
                <span>{t('Loading programs.', 'جارٍ تحميل البرامج…')}</span>
              </>
            ) : summary ? (
              <>
                <strong>{formatNumber(Math.round(shownCount ?? summary.programs), ar)}</strong>
                <span>{t('programs installed', 'برنامج مثبّت')}</span>
              </>
            ) : null}
          </div>
        </div>

        <div className="home-dial">
          <Dial used={drive ? used / drive.total : 0} low={low} />
          {drive ? (
            <>
              <div className="home-dial-core">
                <strong><bdi dir="ltr">{compactSize(shownFree ?? drive.free)}</bdi></strong>
                <span>
                  {t('free on', 'فارغة على')} <bdi dir="ltr">{drive.letter.includes(':') ? drive.letter : `${drive.letter}:`}</bdi>
                  {low ? t(' (almost full)', ' (قاربت على الامتلاء)') : ''}
                </span>
              </div>
              {drives.length >= 2 ? (
                <div className="home-drive-chips" dir="ltr">
                  {drives.slice(0, 5).map((item) => {
                    const active = drive.letter.toUpperCase() === item.letter.toUpperCase();
                    return (
                      <button
                        key={item.letter}
                        type="button"
                        className={`wpf-btn home-drive-chip ${active ? 'wpf-primary' : ''}`}
                        onClick={() => setDriveLetter(item.letter)}
                      >
                        {item.letter}
                      </button>
                    );
                  })}
                </div>
              ) : null}
              <div className="home-dial-used">
                {ar ? (
                  <>
                    المستخدم <bdi dir="ltr">{compactSize(used)}</bdi> من <bdi dir="ltr">{compactSize(drive.total)}</bdi>
                  </>
                ) : (
                  `${compactSize(used)} used of ${compactSize(drive.total)}`
                )}
              </div>
            </>
          ) : (
            <div className="home-dial-core home-dial-empty">
              <strong>-</strong>
              <span>{t('The drive could not be read', 'تعذرت قراءة القرص')}</span>
            </div>
          )}
        </div>
      </div>

      <div className="home-divider" />

      <div className="home-action-grid">
        {cards.map((card, index) => (
          <button
            key={card.key}
            type="button"
            ref={(el) => {
              actionRefs.current[index] = el;
            }}
            className="home-action"
            onClick={() => navigate(card.key)}
          >
            <span className="home-action-wash" aria-hidden="true" />
            <span className="home-action-inner">
              <span className="home-action-icon"><Icon name={card.icon} size={26} strokeWidth={1.6} /></span>
              <strong>{card.title}</strong>
              <span className="home-action-desc">{card.desc}</span>
            </span>
          </button>
        ))}
      </div>
    </div>
  );
}
