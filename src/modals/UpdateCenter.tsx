import { useCallback, useEffect, useMemo, useState } from 'react';
import { listen } from '@tauri-apps/api/event';
import { api } from '../api';
import { useApp } from '../context';
import { formatBytes, formatDate } from '../format';
import { Icon, PolarLogo } from '../icons';
import { Modal, Spinner } from '../ui';
import type { UpdateAsset, UpdateProgress, UpdateResult } from '../types';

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
  const standalone = assets.find((a) => /^polaruninstaller\.exe$/i.test(a.name));
  const setup = assets.find((a) => /setup/i.test(a.name) && /\.exe$/i.test(a.name));
  return standalone ?? setup ?? assets.find((a) => /\.exe$/i.test(a.name)) ?? assets[0];
}

function updateErrorText(raw: string, arabic: boolean): string {
  const code = raw.trim();
  const key = code.toLowerCase();
  if (key.startsWith('download_failed') || key.startsWith('download_start_failed')) {
    return arabic
      ? 'تعذر تنزيل التحديث. تحقق من اتصالك بالإنترنت وحاول مجددًا.'
      : 'Could not download the update. Check your internet connection and try again.';
  }
  if (key.startsWith('helper_exit_')) {
    return arabic
      ? 'توقف مساعد التحديث قبل تجهيز الاستبدال. لم يتغير أي ملف.'
      : 'The update helper stopped before preparing the replacement. No files were changed.';
  }
  if (key.startsWith('helper_wait_failed') || key.startsWith('helper_start_failed')) {
    return arabic
      ? 'تعذر تشغيل مساعد التحديث. حاول مجددًا.'
      : 'The update helper could not be started. Please try again.';
  }
  if (key.startsWith('curl') || key.startsWith('http_') || key === 'invalid_json') {
    return arabic
      ? 'تعذر الوصول إلى خدمة التحديث على GitHub. تحقق من اتصالك وحاول مجددًا.'
      : 'The update service on GitHub could not be reached. Check your internet connection and try again.';
  }
  const messages: Record<string, [string, string]> = {
    already_up_to_date: ['Polar Uninstaller is already up to date.', 'Polar Uninstaller محدّث بالفعل.'],
    update_in_progress: ['An update is already in progress.', 'هناك تحديث قيد التنفيذ بالفعل.'],
    not_published: ['This update is not published on GitHub.', 'هذا التحديث غير منشور على GitHub.'],
    missing_checksum: ['The published update has no SHA-256 checksum.', 'لا يحتوي التحديث المنشور على بصمة SHA-256.'],
    invalid_size: ['The published update size is invalid.', 'حجم التحديث المنشور غير صالح.'],
    invalid_url: ['The update download link is not an official Polar release link.', 'رابط تنزيل التحديث ليس رابطًا رسميًا لإصدارات Polar.'],
    invalid_version: ['The update version is invalid.', 'إصدار التحديث غير صالح.'],
    insufficient_space: ['There is not enough free disk space to install the update.', 'لا توجد مساحة قرص كافية لتثبيت التحديث.'],
    size_mismatch: ['The downloaded update size does not match the published file.', 'حجم التحديث المنزّل لا يطابق الملف المنشور.'],
    checksum_mismatch: ['The downloaded update failed SHA-256 verification.', 'فشل التحقق من بصمة SHA-256 للتحديث المنزّل.'],
    invalid_executable: ['The downloaded update is not a valid Polar Uninstaller executable.', 'التحديث المنزّل ليس ملف Polar Uninstaller صالحًا.'],
    version_mismatch: ['The downloaded update version does not match this release.', 'إصدار التحديث المنزّل لا يطابق هذا الإصدار.'],
    missing_update_file: ['The downloaded update file is missing.', 'ملف التحديث المنزّل مفقود.'],
    missing_file: ['The update helper could not find the running application or the staged update.', 'تعذر على مساعد التحديث العثور على التطبيق قيد التشغيل أو التحديث المجهّز.'],
    invalid_name: ['The update helper rejected a file name.', 'رفض مساعد التحديث اسم ملف.'],
    same_path: ['The update source and target are the same file.', 'ملف التحديث المصدر والهدف هو الملف نفسه.'],
    invalid_pid: ['The running application could not be identified for the update.', 'تعذر التعرف على التطبيق قيد التشغيل لإجراء التحديث.'],
    invalid_checksum: ['The update checksum is not valid.', 'بصمة التحقق من التحديث غير صالحة.'],
    invalid_pe: ['The downloaded update is not a valid Windows x64 application.', 'التحديث المنزّل ليس تطبيق Windows x64 صالحًا.'],
    temp_dir_failed: ['The temporary update folder could not be created.', 'تعذر إنشاء مجلد التحديث المؤقت.'],
    elevation_required: ['Administrator permission is required to replace the application.', 'يلزم تشغيل البرنامج بصلاحيات المسؤول لاستبدال التطبيق.'],
    elevation_denied: ['Administrator permission was not granted.', 'لم يتم منح صلاحيات المسؤول.'],
    access_denied: ['Windows denied access to the application file.', 'رفض Windows الوصول إلى ملف التطبيق.'],
    replacement_failed: ['The old executable could not be replaced. No files were changed.', 'تعذر استبدال الملف التنفيذي القديم. لم يتغير أي ملف.'],
    staged_checksum: ['The staged update failed verification.', 'فشل التحقق من التحديث المجهّز.'],
    replacement_checksum: ['The replaced executable failed verification and was restored.', 'فشل التحقق من الملف التنفيذي المستبدل وتمت استعادته.'],
    published_check_failed: ['GitHub could not be reached to verify the published update.', 'تعذر الوصول إلى GitHub للتحقق من التحديث المنشور.'],
    published_mismatch: ['The update does not match the published GitHub file.', 'التحديث لا يطابق الملف المنشور على GitHub.'],
    downgrade: ['The installed version is newer than this update.', 'الإصدار المثبت أحدث من هذا التحديث.'],
    invalid_target: ['This copy of Polar Uninstaller cannot update itself automatically.', 'لا يمكن لهذه النسخة من Polar Uninstaller تحديث نفسها تلقائيًا.'],
    invalid_source: ['The downloaded update file has an unexpected name.', 'اسم ملف التحديث المنزّل غير متوقع.'],
    missing_source: ['The downloaded update file is missing.', 'ملف التحديث المنزّل مفقود.'],
    missing_target: ['The running Polar Uninstaller file could not be found.', 'تعذر العثور على ملف Polar Uninstaller قيد التشغيل.'],
    target_mismatch: ['The running application does not match the update target.', 'التطبيق قيد التشغيل لا يطابق هدف التحديث.'],
    helper_timeout: ['The update helper did not respond in time. Try again.', 'لم يستجب مساعد التحديث في الوقت المحدد. حاول مجددًا.'],
    helper_rejected: ['The update helper rejected the update. No files were changed.', 'رفض مساعد التحديث التحديث. لم يتغير أي ملف.'],
    rate_or_access: ['GitHub is temporarily limiting update checks. Try again shortly.', 'يقيد GitHub فحوص التحديث مؤقتًا. حاول بعد قليل.'],
  };
  const entry = messages[key];
  if (entry) return arabic ? entry[1] : entry[0];
  return code;
}

export default function UpdateCenter({ onClose, onResult }: { onClose: () => void; onResult?: (result: UpdateResult) => void }) {
  const { t, ar, log, toast } = useApp();
  const [result, setResult] = useState<UpdateResult | null>(null);
  const [checking, setChecking] = useState(true);
  const [installing, setInstalling] = useState(false);
  const [finishing, setFinishing] = useState(false);
  const [installError, setInstallError] = useState<string | null>(null);
  const [progress, setProgress] = useState<UpdateProgress | null>(null);

  const check = useCallback(
    async (announce = false) => {
      setChecking(true);
      setInstallError(null);
      setProgress(null);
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
    [log, toast, result?.currentVersion, onResult, t],
  );

  useEffect(() => {
    check(false);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    let alive = true;
    let unlisten: (() => void) | null = null;
    listen<UpdateProgress>('update-progress', (event) => {
      if (alive) setProgress(event.payload);
    })
      .then((fn) => {
        if (alive) unlisten = fn;
        else fn();
      })
      .catch(() => undefined);
    return () => {
      alive = false;
      unlisten?.();
    };
  }, []);

  const available = result?.status === 'available';
  const latest = result?.latestVersion;
  const primary = useMemo(() => pickPrimaryAsset(result?.assets ?? []), [result]);
  const busy = checking || installing || finishing;

  const startUpdate = useCallback(async () => {
    if (!latest || installing || finishing) return;
    setInstalling(true);
    setFinishing(false);
    setInstallError(null);
    setProgress({ stage: 'preparing', downloaded: 0, total: null, percent: null });
    log('INFO', `Self-update started: v${latest} (installed v${result?.currentVersion ?? 'unknown'}).`);
    try {
      await api.installUpdate(latest);
      log('INFO', `Update v${latest} verified; replacing the old executable and restarting.`);
      setProgress({ stage: 'restarting', downloaded: 0, total: null, percent: 100 });
      setInstalling(false);
      setFinishing(true);
      window.setTimeout(() => {
        api.quitApp().catch(() => undefined);
      }, 900);
    } catch (e) {
      const code = e instanceof Error ? e.message : String(e);
      setInstalling(false);
      setFinishing(false);
      setInstallError(code);
      log('WARNING', `Self-update failed: ${code}`);
      toast(updateErrorText(code, ar), 'error');
    }
  }, [latest, installing, finishing, log, toast, ar, result?.currentVersion]);

  const heading = available
    ? t('Update Available', 'يتوفر تحديث جديد')
    : result?.status === 'up_to_date'
      ? t('Polar Uninstaller is up to date', 'Polar Uninstaller محدّث')
      : t('Polar Update Center', 'مركز تحديث Polar');

  const subtitle = available
    ? t('A new version of Polar Uninstaller is ready to install automatically.', 'إصدار جديد من Polar Uninstaller جاهز للتثبيت تلقائيًا.')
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

  const installStage = progress?.stage ?? 'preparing';
  const installPercent = progress?.percent ?? null;
  const installStageText = (stage: string) => {
    switch (stage) {
      case 'preparing':
        return t('Preparing the official update…', 'جارٍ تجهيز التحديث الرسمي…');
      case 'downloading':
        return t('Downloading the official standalone EXE from GitHub…', 'جارٍ تنزيل ملف EXE الرسمي المستقل من GitHub…');
      case 'verifying':
        return t('Checking size, version and SHA-256…', 'جارٍ التحقق من الحجم والإصدار وبصمة SHA-256…');
      case 'launching':
        return t('Preparing to replace the old executable and restart…', 'جارٍ تجهيز استبدال الملف التنفيذي القديم وإعادة التشغيل…');
      case 'restarting':
        return t('Update verified. Polar Uninstaller will restart to finish.', 'تم التحقق من التحديث. سيُعاد تشغيل Polar Uninstaller لإكمال التثبيت.');
      default:
        return t('Updating…', 'جارٍ التحديث…');
    }
  };

  const current = result?.currentVersion ?? '…';

  return (
    <Modal
      title={heading}
      subtitle={subtitle}
      icon="download"
      size="lg"
      onClose={busy ? undefined : onClose}
      dismissable={!busy}
      footer={
        <>
          <button className="btn btn-secondary" onClick={() => check(true)} disabled={busy}>
            {checking ? <Spinner size={15} /> : <Icon name="refresh" size={15} />}
            <span>{t('Check again', 'افحص مجددًا')}</span>
          </button>
          <span className="grow" />
          {available ? (
            <button className="btn btn-primary" onClick={startUpdate} disabled={busy}>
              {installing || finishing ? <Spinner size={16} /> : <Icon name="download" size={16} />}
              <span>
                {finishing
                  ? t('Restarting…', 'جارٍ إعادة التشغيل…')
                  : installing
                    ? t('Updating…', 'جارٍ التحديث…')
                    : t('Update Now', 'تحديث الآن')}
              </span>
            </button>
          ) : (
            <button className="btn btn-primary" onClick={onClose} disabled={busy}>{t('Close', 'إغلاق')}</button>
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
        <span className={`update-pill ${available ? 'available' : result?.status === 'error' || installError ? 'error' : ''}`}>
          {checking && !result ? <Spinner size={13} /> : installing || finishing ? <Spinner size={13} /> : <Icon name={available ? 'download' : result?.status === 'error' ? 'warning' : 'check'} size={14} />}
          <span>
            {finishing
              ? t('Restarting', 'إعادة التشغيل')
              : installing
                ? t('Updating', 'جارٍ التحديث')
                : statusPill(result, checking, t)}
          </span>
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

      {installing || finishing || installError ? (
        <div className={`update-install-panel ${installError ? 'is-error' : ''}`}>
          <div className="update-install-head">
            <strong>
              {installError
                ? t('Update could not be installed', 'تعذر تثبيت التحديث')
                : t('Self-update', 'التحديث الذاتي')}
            </strong>
            {!installError && installPercent !== null ? (
              <span className="update-install-percent" dir="ltr">{installPercent}%</span>
            ) : null}
          </div>
          {installError ? (
            <div className="update-error-box">
              <Icon name="warning" size={20} />
              <div>
                <strong>{t('The update was not installed', 'لم يتم تثبيت التحديث')}</strong>
                <span>{updateErrorText(installError, ar)}</span>
              </div>
            </div>
          ) : (
            <>
              <div
                className="update-progress-track"
                role="progressbar"
                aria-valuemin={0}
                aria-valuemax={100}
                aria-valuenow={installPercent ?? undefined}
              >
                <div
                  className={`update-progress-fill ${installPercent === null ? 'indeterminate' : ''}`}
                  style={installPercent !== null ? { width: `${installPercent}%` } : undefined}
                />
              </div>
              <div className="update-install-meta">
                <span>{installStageText(installStage)}</span>
                {installStage === 'downloading' && progress?.total ? (
                  <span dir="ltr">{formatBytes(progress.downloaded, ar)} / {formatBytes(progress.total, ar)}</span>
                ) : null}
              </div>
            </>
          )}
        </div>
      ) : null}
    </Modal>
  );
}
