import { useEffect, useMemo, useState } from 'react';
import { api } from '../api';
import { useApp } from '../context';
import { Icon } from '../icons';
import { Spinner } from '../ui';
import type { ReleaseNote } from '../types';

interface ReleaseChange {
  fix: boolean;
  title: string;
  body: string;
}

const DIACRITICS = /[\u0640\u064B-\u065F\u0670\u06D6-\u06ED]/g;

/** WPF ReleaseNotesService.NormalizeArabic */
function normalizeArabic(value: string): string {
  return value
    .replace(DIACRITICS, '')
    .replace(/[أإآٱٲٳ]/g, 'ا')
    .replace(/[ىئ]/g, 'ي')
    .replace(/ؤ/g, 'و')
    .replace(/ة/g, 'ه');
}

/** WPF ReleaseNotesService.DisplayEntry: strip a leading category label ("Fixes: ", "Improvements: ", ...). */
function displayEntry(entry: string): string {
  const text = (entry || '').trim();
  const colon = text.search(/[:：]/);
  if (colon <= 0 || colon > 34) return text;
  const prefix = normalizeArabic(text.slice(0, colon)).toLowerCase();
  const markers = [
    'fix', 'bug', 'improv', 'feat', 'new', 'add', 'performance', 'stability', 'compat',
    'change', 'update', 'note', 'enhanc', 'polish',
    'اصلاح', 'تصحيح', 'تحسين', 'اضاف', 'جديد', 'ميز', 'اداء', 'استقرار', 'توافق', 'تغيير', 'ملاحظ', 'تحسينات',
  ];
  if (markers.some((marker) => prefix.includes(marker))) return text.slice(colon + 1).trimStart();
  return text;
}

/** WPF ReleaseNotesService.IsFix */
function isFixEntry(entry: string): boolean {
  const text = normalizeArabic(entry || '').toLowerCase();
  return (
    ['fix', 'bug', 'issue', 'اصلاح', 'تصحيح', 'مشكل', 'عطل', 'خلل', 'خطا'].some((marker) => text.includes(marker))
  );
}

/** WPF ReleaseNotesService.FirstSentenceTitle: concise title from the first sentence, about 60 characters. */
function firstSentenceTitle(text: string): string {
  const plain = displayEntry(text || '').trim();
  if (!plain) return '';
  let end = plain.length;
  for (let index = 0; index < plain.length; index += 1) {
    const c = plain[index];
    if (c !== '.' && c !== '!' && c !== '?' && c !== '؟' && c !== '۔' && c !== '。') continue;
    if (index === plain.length - 1 || /\s/.test(plain[index + 1])) {
      end = index;
      break;
    }
  }
  let sentence = plain.slice(0, end).trim().replace(/[.!?؟۔。]+$/, '').trim();
  if (!sentence) sentence = plain;
  const LIMIT = 60;
  if (sentence.length <= LIMIT) return sentence;
  let cut = LIMIT - 1;
  const space = sentence.lastIndexOf(' ', Math.min(cut, sentence.length - 1));
  if (space >= 24) cut = space;
  return sentence.slice(0, cut).trimEnd() + '.';
}

/** WPF ReleaseNotesService.LegacyChanges */
function legacyChanges(entries: string[]): ReleaseChange[] {
  const changes: ReleaseChange[] = [];
  for (const entry of entries) {
    if (!entry || !entry.trim()) continue;
    const body = displayEntry(entry).trim();
    if (!body) continue;
    changes.push({ fix: isFixEntry(entry), title: firstSentenceTitle(body), body });
  }
  return changes;
}

function normalizeVersion(value: string | null | undefined): string {
  return (value || '').trim().replace(/^[vV]+/, '').trim();
}

/** WPF ReleaseNotesView.CreateSnowflake — 340px six-armed crystal. */
function snowflakePath(): string {
  const size = 340;
  const center = size / 2;
  const radius = 158;
  const parts: string[] = [];
  const arg = (deg: number) => (deg * Math.PI) / 180;
  for (let arm = 0; arm < 6; arm += 1) {
    const angle = arg(-90 + arm * 60);
    const dx = Math.cos(angle);
    const dy = Math.sin(angle);
    parts.push(
      `M${(center).toFixed(1)} ${(center).toFixed(1)}L${(center + dx * radius).toFixed(1)} ${(center + dy * radius).toFixed(1)}`,
    );
    for (const fraction of [0.44, 0.7]) {
      const distance = radius * fraction;
      const ox = center + dx * distance;
      const oy = center + dy * distance;
      const branchLength = radius * (1 - fraction) * 0.44;
      for (const sign of [-1, 1]) {
        const branchAngle = angle + arg(sign * 42);
        parts.push(
          `M${ox.toFixed(1)} ${oy.toFixed(1)}L${(ox + Math.cos(branchAngle) * branchLength).toFixed(1)} ${(oy + Math.sin(branchAngle) * branchLength).toFixed(1)}`,
        );
      }
    }
  }
  return parts.join('');
}

function ChangeCard({ change, t }: { change: ReleaseChange; t: (en: string, ar: string) => string }) {
  return (
    <article className={`wn-card${change.fix ? '' : ' wn-card-change'}`}>
      <div className="wn-card-head">
        <span className="wn-card-icon">
          <Icon name={change.fix ? 'wrench' : 'trendUp'} size={22} strokeWidth={1.9} />
        </span>
        <span className="wn-card-kind">{change.fix ? t('Fixed', 'مُصلَح').toUpperCase() : t('Change', 'تغيير').toUpperCase()}</span>
      </div>
      <h3 className="wn-card-title" dir="auto">{change.title}</h3>
      <p className="wn-card-body" dir="auto">{change.body}</p>
    </article>
  );
}

export default function WhatsNew() {
  const { t, ar, appInfo, log } = useApp();
  const [notes, setNotes] = useState<ReleaseNote[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [filter, setFilter] = useState<'all' | 'improvement' | 'fix'>('all');
  const [expanded, setExpanded] = useState(false);

  useEffect(() => {
    let alive = true;
    api
      .getReleaseNotes()
      .then((list) => {
        if (!alive) return;
        setNotes(list);
      })
      .catch((e) => {
        if (!alive) return;
        const message = e instanceof Error ? e.message : String(e);
        setError(message);
        log('ERROR', `Release notes failed to load: ${message}`);
      });
    return () => {
      alive = false;
    };
  }, [log]);

  const entriesFor = (note: ReleaseNote) => (ar ? (note.ar && note.ar.length ? note.ar : note.en) : note.en) || [];

  const current = useMemo(() => {
    if (!notes || notes.length === 0) return null;
    const target = normalizeVersion(appInfo?.version || '');
    const match = notes.find((n) => normalizeVersion(n.version).toLowerCase() === target.toLowerCase());
    return match ?? notes[0];
  }, [notes, appInfo?.version]);

  const currentIndex = useMemo(() => {
    if (!notes || !current) return -1;
    return notes.findIndex((n) => n.version === current.version);
  }, [notes, current]);

  const earlier = useMemo(() => {
    if (!notes || currentIndex < 0) return [];
    return notes.slice(currentIndex + 1);
  }, [notes, currentIndex]);

  const changes = useMemo(() => (current ? legacyChanges(entriesFor(current)) : []), [current, ar]);
  const fixCount = changes.filter((c) => c.fix).length;
  const improvementCount = changes.length - fixCount;
  const visible = changes.filter((c) => (filter === 'fix' ? c.fix : filter === 'improvement' ? !c.fix : true));
  const hasEarlier = earlier.some((note) => legacyChanges(entriesFor(note)).length > 0);
  const snowflake = useMemo(() => snowflakePath(), []);

  return (
    <div className="whatsnew-scroll">
    <div className="page whatsnew-page">
      <h1 className="wn-title">{t("What's New in Polar", 'ما الجديد في Polar')}</h1>
      <p className="wn-subtitle">{t('Discover the latest changes and fixes.', 'تعرّف على أحدث التغييرات والإصلاحات.')}</p>

      {!notes && !error ? (
        <div className="wn-loading"><Spinner size={22} /><span>{t('Loading release notes…', 'جارٍ تحميل ملاحظات الإصدار…')}</span></div>
      ) : error ? (
        <div className="wn-missing"><Icon name="warning" size={18} /><span>{error}</span></div>
      ) : !current ? (
        <p className="wn-missing-text">{t(`No release notes are available for v${appInfo?.version ?? ''}.`, `لا توجد ملاحظات إصدار متاحة للإصدار v${appInfo?.version ?? ''}.`)}</p>
      ) : (
        <>
          <section className="wn-hero">
            <svg className="wn-snowflake" viewBox="0 0 340 340" width="340" height="340" aria-hidden="true">
              <path d={snowflake} fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" />
            </svg>
            <div className="wn-hero-content">
              <div className="wn-pills">
                <span className="wn-pill wn-pill-current">{t('Current version', 'الإصدار الحالي').toUpperCase()}</span>
                {improvementCount > 0 ? (
                  <span className="wn-pill">
                    <Icon name="trendUp" size={15} strokeWidth={1.9} />
                    <b>{improvementCount}</b>
                    <span>{t('Changes', 'تغيير')}</span>
                  </span>
                ) : null}
                {fixCount > 0 ? (
                  <span className="wn-pill">
                    <Icon name="wrench" size={15} strokeWidth={1.9} />
                    <b>{fixCount}</b>
                    <span>{t('Fixes', 'الإصلاحات')}</span>
                  </span>
                ) : null}
              </div>
              <div className="wn-version" dir="ltr">v{current.version}</div>
            </div>
          </section>

          <div className="wn-changes-head">
            <h2 className="wn-changes-title">{t(`Changes in v${current.version}`, `التغييرات في v${current.version}`)}</h2>
            <div className="wn-tabs" role="tablist">
              <button
                type="button"
                role="tab"
                aria-selected={filter === 'all'}
                className={`wn-tab${filter === 'all' ? ' active' : ''}`}
                onClick={() => setFilter('all')}
              >
                <span>{t('All changes', 'كل التغييرات')}</span>
                <span className="wn-tab-badge">{changes.length}</span>
              </button>
              {improvementCount > 0 ? (
                <button
                  type="button"
                  role="tab"
                  aria-selected={filter === 'improvement'}
                  className={`wn-tab wn-tab-change${filter === 'improvement' ? ' active' : ''}`}
                  onClick={() => setFilter('improvement')}
                >
                  <span>{t('Changes', 'تغيير')}</span>
                  <span className="wn-tab-badge">{improvementCount}</span>
                </button>
              ) : null}
              {fixCount > 0 ? (
                <button
                  type="button"
                  role="tab"
                  aria-selected={filter === 'fix'}
                  className={`wn-tab${filter === 'fix' ? ' active' : ''}`}
                  onClick={() => setFilter('fix')}
                >
                  <span>{t('Bug fixes', 'إصلاحات الأخطاء')}</span>
                  <span className="wn-tab-badge">{fixCount}</span>
                </button>
              ) : null}
            </div>
          </div>

          {visible.length > 0 ? (
            <div className="wn-grid">
              {visible.map((change, index) => (
                <ChangeCard key={`${index}-${change.title}`} change={change} t={t} />
              ))}
            </div>
          ) : (
            <p className="wn-missing-text">{t(`No release notes are available for v\${current.version}.`, `لا توجد ملاحظات إصدار متاحة للإصدار v\${current.version}.`)}</p>
          )}

          {hasEarlier ? (
            <>
              <div className="wn-footer">
                <button type="button" className="wn-showall" onClick={() => setExpanded((v) => !v)} aria-expanded={expanded}>
                  <span className={`wn-chevron${expanded ? ' open' : ''}`}>
                    <Icon name="chevronDown" size={14} strokeWidth={1.9} />
                  </span>
                  <span>{t('Show all changes', 'عرض جميع التغييرات')}</span>
                </button>
                <span className="wn-footer-caption">{t('See what changed in earlier versions', 'اطّلع على ما تغيّر في الإصدارات السابقة')}</span>
              </div>
              {expanded ? (
                <div className="wn-earlier">
                  {earlier.map((note) => {
                    const items = legacyChanges(entriesFor(note));
                    if (items.length === 0) return null;
                    return (
                      <section key={note.version} className="wn-earlier-section">
                        <h3 className="wn-earlier-title">{t(`Changes in v${note.version}`, `التغييرات في v${note.version}`)}</h3>
                        <div className="wn-grid">
                          {items.map((change, index) => (
                            <ChangeCard key={`${note.version}-${index}-${change.title}`} change={change} t={t} />
                          ))}
                        </div>
                      </section>
                    );
                  })}
                </div>
              ) : null}
            </>
          ) : null}
        </>
      )}
    </div>
    </div>
  );
}
