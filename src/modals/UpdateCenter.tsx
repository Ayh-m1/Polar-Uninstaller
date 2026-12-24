import { useCallback, useEffect, useMemo, useState } from 'react';
import { api } from '../api';
import { useApp } from '../context';
import { formatBytes, formatDate } from '../format';
import { Icon, PolarLogo } from '../icons';
import { Modal, Spinner } from '../ui';
import type { UpdateAsset, UpdateResult } from '../types';

function cleanInline(text: string): string {
  return text
    .replace(/\*\*(.+?)\*\*/g, '$1')
    .replace(/__(.+?)__/g, '$1')
    .replace(/`([^`]+)`/g, '$1')
    .replace(/\[([^\]]+)\]\((https?:[^)]+)\)/g, '$1');
}

// Mirrors the WPF ReleaseNotesTextService: when a GitHub release body has
// separate English and Arabic sections, show only the section for the
// interface language. Bodies without such headings are shown as published.
function selectNotesForLanguage(notes: string, arabic: boolean): string {
  const lines = notes.replace(/\r\n/g, '\n').replace(/\r/g, '\n').split('\n');
  const heading = /^(#{1,6})[ \t]+(.+?)[ \t#]*$/;
  const arabicHeading = /العربية|عربي|Arabic|ما الجديد/i;
  const englishHeading = /English|what'?s new|whats new/i;
  const find = (test: (title: string) => boolean): { start: number; end: number } | null => {
    for (let i = 0; i < lines.length; i++) {
      const match = heading.exec(lines[i]);
      if (!match || !test(match[2])) continue;
      const level = match[1].length;
      let end = lines.length;
      for (let j = i + 1; j < lines.length; j++) {
        const next = heading.exec(lines[j]);
        if (next && next[1].length <= level) {
          end = j;
          break;
        }
      }
      return { start: i + 1, end };
    }
    return null;
  };
  const selected = find(arabic ? (title) => arabicHeading.test(title) : (title) => englishHeading.test(title));
  const other = find(arabic ? (title) => englishHeading.test(title) : (title) => arabicHeading.test(title));
  let relevant: string[];
  if (selected) relevant = lines.slice(selected.start, selected.end);
  else if (other) relevant = [...lines.slice(0, Math.max(0, other.start - 1)), ...lines.slice(other.end)];
  else relevant = lines;
  const containsArabic = (line: string) => /[\u0600-\u06FF\u0750-\u077F\uFB50-\uFDFF\uFE70-\uFEFF]/.test(line);
  const filtered = relevant.filter(
    (line) => !line.trim() || (containsArabic(line) === arabic && /\p{L}/u.test(line)),
  );
  const text = (filtered.length > 0 ? filtered : relevant).join('\n').trim();
  return text || notes;
}

function NotesBody({ notes, arabic }: { notes: string; arabic: boolean }) {
  const blocks = useMemo(() => {
    const lines = selectNotesForLanguage(notes, arabic).split('\n');
    const out: { kind: 'heading' | 'bullet' | 'text' | 'code'; text: string }[] = [];
    let inCode = false;
    for (const raw of lines) {
      const line = raw.trimEnd();
      const trimmed = line.trim();
      if (trimmed.startsWith('```')) {
        inCode = !inCode;
        continue;
      }
      if (inCode) {
        out.push({ kind: 'code', text: line });
        continue;
      }
      if (!trimmed) continue;
      if (/^#{1,6}\s+/.test(trimmed)) {
        out.push({ kind: 'heading', text: cleanInline(trimmed.replace(/^#{1,6}\s+/, '')) });
      } else if (/^[-*+]\s+/.test(trimmed)) {
        out.push({ kind: 'bullet', text: cleanInline(trimmed.replace(/^[-*+]\s+/, '')) });
      } else {
        out.push({ kind: 'text', text: cleanInline(trimmed) });
      }
    }
    return out;
  }, [notes, arabic]);

  if (blocks.length === 0) return null;
  return (
    <div className="update-notes-rich">
      {blocks.map((block, i) => {
        if (block.kind === 'heading') return <h4 key={i}>{block.text}</h4>;
        if (block.kind === 'bullet') return <p key={i} className="update-note-bullet"><span>•</span><span>{block.text}</span></p>;
        if (block.kind === 'code') return <pre key={i}>{block.text}</pre>;
        return <p key={i}>{block.text}</p>;
      })}
    </div>
  );
}

function statusPill(result: UpdateResult | null, checking: boolean, t: (en: string, ar: string) => string) {
  if (checking && !result) return t('Checking', 'جارٍ الفحص');
  const status = result?.status;
  if (status === 'available') return t('Update available', 'يتوفر تحديث');
  if (status === 'up_to_date') return t('Up to date', 'محدّث');
  if (status === 'error') return t('Check failed', 'تعذر الفحص');
  return t('Checking', 'جارٍ الفحص');
}

function pickPrimaryAsset(assets: UpdateAsset[]): UpdateAsset | null {
  if (assets.length === 0) return null;
  const setup = assets.find((a) => /setup/i.test(a.name) && /\.exe$/i.test(a.name));
  const standalone = assets.find((a) => /^polaruninstaller\.exe$/i.test(a.name));
  return setup ?? standalone ?? assets.find((a) => /\.exe$/i.test(a.name)) ?? assets[0];
}

export default function UpdateCenter({ onClose, onResult }: { onClose: () => void; onResult?: (result: UpdateResult) => void }) {
  const { t, ar, log, toast } = useApp();
  const [result, setResult] = useState<UpdateResult | null>(null);
  const [checking, setChecking] = useState(true);

  const check = useCallback(
    async (announce = false) => {
      setChecking(true);
      try {
        const next = await api.checkUpdate();
        setResult(next);
        onResult?.(next);
        if (next.status === 'available') {
          log('INFO', `Update available: v${next.latestVersion} (installed v${next.currentVersion}).`);
        } else if (next.status === 'up_to_date') {
          log('INFO', `Update check: v${next.currentVersion} is up to date.`);
        } else {
          log('WARNING', `Update check failed: ${next.message ?? 'unknown error'}`);
        }
        if (announce) {
          if (next.status === 'available') toast(t(`Version ${next.latestVersion} is available.`, `الإصدار ${next.latestVersion} متاح.`), 'success');
          else if (next.status === 'up_to_date') toast(t('Polar Uninstaller is up to date.', 'Polar Uninstaller محدّث.'), 'success');
          else toast(next.message ?? t('The update service could not be reached.', 'تعذر الوصول إلى خدمة التحديث.'), 'error');
        }
      } catch (e) {
        const message = e instanceof Error ? e.message : String(e);
        setResult({
          status: 'error',
          currentVersion: result?.currentVersion ?? '',
          latestVersion: null,
          releaseName: null,
          releaseUrl: 'https://github.com/Ayh-m1/Polar-Uninstaller/releases',
          notes: null,
          publishedAt: null,
          assets: [],
          message,
        });
        onResult?.({
          status: 'error',
          currentVersion: result?.currentVersion ?? '',
          latestVersion: null,
          releaseName: null,
          releaseUrl: 'https://github.com/Ayh-m1/Polar-Uninstaller/releases',
          notes: null,
          publishedAt: null,
          assets: [],
          message,
        });
        if (announce) toast(message, 'error');
        log('WARNING', `Update check failed: ${message}`);
      } finally {
        setChecking(false);
      }
    },
    [log, toast, result?.currentVersion, onResult],
  );

  useEffect(() => {
    check(false);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const available = result?.status === 'available';
  const latest = result?.latestVersion;
  const primary = useMemo(() => pickPrimaryAsset(result?.assets ?? []), [result]);

  const openLink = async (url: string, label: string) => {
    try {
      await api.openUrl(url);
      log('INFO', `Opened update link: ${label}`);
    } catch (e) {
      toast(e instanceof Error ? e.message : String(e), 'error');
    }
  };

  const downloadPrimary = () => {
    if (primary) {
      openLink(primary.url, primary.name);
    } else if (result?.releaseUrl) {
      openLink(result.releaseUrl, 'release page');
    } else {
      openLink('https://github.com/Ayh-m1/Polar-Uninstaller/releases', 'releases page');
    }
  };

  const heading = available
    ? t('Update Available', 'يتوفر تحديث جديد')
    : result?.status === 'up_to_date'
      ? t('Polar Uninstaller is up to date', 'Polar Uninstaller محدّث')
      : t('Polar Update Center', 'مركز تحديث Polar');

  const subtitle = available
    ? t('A new version of Polar Uninstaller is ready to install.', 'إصدار جديد من Polar Uninstaller جاهز للتثبيت.')
    : result?.status === 'up_to_date'
      ? t('You are using the newest published version.', 'أنت تستخدم أحدث إصدار منشور.')
      : result?.status === 'error'
        ? t('The update service could not be checked right now.', 'تعذر فحص خدمة التحديث الآن.')
        : t('Polar Uninstaller checks GitHub for official releases.', 'يتحقق Polar Uninstaller من الإصدارات الرسمية على GitHub.');

  const metaParts = useMemo(() => {
    const parts: string[] = [];
    if (result?.releaseName) parts.push(result.releaseName);
    if (result?.publishedAt) parts.push(formatDate(result.publishedAt, ar));
    if (primary && primary.size > 0) parts.push(formatBytes(primary.size, ar));
    return parts;
  }, [result, primary, ar]);

  const current = result?.currentVersion ?? '…';

  return (
    <Modal
      title={heading}
      subtitle={subtitle}
      icon="download"
      size="lg"
      onClose={checking ? undefined : onClose}
      dismissable={!checking}
      footer={
        <>
          <button className="btn btn-secondary" onClick={() => check(true)} disabled={checking}>
            {checking ? <Spinner size={15} /> : <Icon name="refresh" size={15} />}
            <span>{t('Check again', 'افحص مجددًا')}</span>
          </button>
          <span className="grow" />
          {result?.releaseUrl ? (
            <button className="btn btn-secondary" onClick={() => openLink(result.releaseUrl!, 'release page')}>
              <Icon name="external" size={15} />
              <span>{t('Release page', 'صفحة الإصدار')}</span>
            </button>
          ) : null}
          {available ? (
            <button className="btn btn-primary" onClick={downloadPrimary} disabled={checking}>
              <Icon name="download" size={16} />
              <span>{t('Download Update', 'تنزيل التحديث')}</span>
            </button>
          ) : (
            <button className="btn btn-primary" onClick={onClose} disabled={checking}>{t('Close', 'إغلاق')}</button>
          )}
        </>
      }
    >
      <div className="update-hero">
        <div className="update-brand">
          <PolarLogo size={52} />
          <div>
            <span className="update-brand-eyebrow">POLAR UNINSTALLER</span>
            <strong>{t('Secure official updates from GitHub', 'تحديثات رسمية آمنة من GitHub')}</strong>
          </div>
        </div>
        <span className={`update-pill ${available ? 'available' : result?.status === 'error' ? 'error' : ''}`}>
          {checking && !result ? <Spinner size={13} /> : <Icon name={available ? 'download' : result?.status === 'error' ? 'warning' : 'check'} size={14} />}
          <span>{statusPill(result, checking, t)}</span>
        </span>
      </div>

      <div className="update-versions">
        <div className="update-version-side">
          <span>{t('Installed version', 'الإصدار المثبت')}</span>
          <strong dir="ltr">v{current}</strong>
        </div>
        <span className="update-version-arrow"><Icon name={ar ? 'arrowLeft' : 'arrowRight'} size={22} /></span>
        <div className="update-version-side latest">
          <span>{t('Available version', 'الإصدار المتاح')}</span>
          <strong dir="ltr">{latest ? `v${latest}` : '—'}</strong>
        </div>
      </div>

      {metaParts.length > 0 ? (
        <div className="update-meta">
          {metaParts.map((part, i) => (
            <span key={i}>
              {i > 0 ? <span className="dot-sep">·</span> : null}
              {part}
            </span>
          ))}
        </div>
      ) : null}

      <div className="update-notes-panel">
        <div className="update-notes-head">
          <Icon name="star" size={16} />
          <strong>{t("What's New", 'ما الجديد')}</strong>
        </div>
        {checking && !result ? (
          <div className="update-notes-state"><Spinner size={22} /><span>{t('Checking for updates…', 'جارٍ البحث عن تحديثات…')}</span></div>
        ) : result?.status === 'error' ? (
          <div className="update-error-box">
            <Icon name="warning" size={20} />
            <div>
              <strong>{t('The update check failed', 'تعذر فحص التحديثات')}</strong>
              <span>{result.message ?? t('Check your internet connection and try again.', 'تحقق من اتصالك بالإنترنت وحاول مجددًا.')}</span>
            </div>
          </div>
        ) : result?.notes ? (
          <div className="update-notes-scroll">
            <NotesBody notes={result.notes} arabic={ar} />
          </div>
        ) : (
          <div className="update-notes-state">
            <Icon name={result?.status === 'up_to_date' ? 'shield' : 'info'} size={20} />
            <span>
              {result?.status === 'up_to_date'
                ? t('There are no newer releases to install. Release notes appear here when an update is available.', 'لا توجد إصدارات أحدث للتثبيت. تظهر ملاحظات الإصدار هنا عند توفر تحديث.')
                : t('No release notes were published with this release.', 'لم تُنشر ملاحظات إصدار مع هذا الإصدار.')}
            </span>
          </div>
        )}
      </div>

      {available && result ? (
        <div className="update-assets">
          <div className="update-assets-head">
            <strong>{t('Official download files', 'ملفات التنزيل الرسمية')}</strong>
            <span>{t('Opens in your browser from GitHub. Verify the published checksum before running.', 'تُفتح في متصفحك من GitHub. تحقق من البصمة المنشورة قبل التشغيل.')}</span>
          </div>
          {result.assets.length === 0 ? (
            <div className="update-asset-row muted">
              <Icon name="info" size={16} />
              <span className="mono" dir="ltr">{result.releaseUrl ?? ''}</span>
              <button className="btn btn-secondary btn-sm" onClick={() => result.releaseUrl && openLink(result.releaseUrl, 'release page')}>
                <Icon name="external" size={14} /><span>{t('Open release page', 'فتح صفحة الإصدار')}</span>
              </button>
            </div>
          ) : (
            result.assets.map((asset) => (
              <div key={asset.name} className="update-asset-row">
                <span className="update-asset-icon"><Icon name="download" size={16} /></span>
                <div className="update-asset-info">
                  <strong className="mono" dir="ltr">{asset.name}</strong>
                  <span>{asset.size > 0 ? formatBytes(asset.size, ar) : t('Size not reported', 'الحجم غير مذكور')}</span>
                </div>
                <button className="btn btn-secondary btn-sm" onClick={() => openLink(asset.url, asset.name)}>
                  <Icon name="external" size={14} />
                  <span>{t('Download', 'تنزيل')}</span>
                </button>
              </div>
            ))
          )}
        </div>
      ) : null}
    </Modal>
  );
}
