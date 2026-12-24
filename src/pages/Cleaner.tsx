import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { api } from '../api';
import { useApp } from '../context';
import { burstAt, playEnter } from '../effects';
import { formatNumber, formatBytes } from '../format';
import { Icon, type IconName } from '../icons';
import { Gauge, Modal, Spinner } from '../ui';
import type { CleanerCategoryResult, CleanerCleanResult, CleanerScanResult, ShortcutCandidate } from '../types';

interface CategoryMeta {
  key: string;
  icon: IconName;
  en: string;
  ar: string;
  descEn: string;
  descAr: string;
}

const CATEGORIES: CategoryMeta[] = [
  {
    key: 'UserTemp', icon: 'icoUserTemp', en: 'User Temp', ar: 'ملفات المستخدم المؤقتة',
    descEn: 'Temporary files created by your programs in your user profile.',
    descAr: 'الملفات المؤقتة التي تنشئها برامجك في ملف المستخدم.',
  },
  {
    key: 'SystemTemp', icon: 'icoSystemTemp', en: 'System Temp', ar: 'ملفات النظام المؤقتة',
    descEn: 'System-wide temporary files that Windows and services leave behind.',
    descAr: 'الملفات المؤقتة على مستوى النظام التي يتركها ويندوز والخدمات.',
  },
  {
    key: 'Prefetch', icon: 'icoPrefetch', en: 'Windows Prefetch', ar: 'ملفات Prefetch',
    descEn: 'Optional. Windows uses these traces to speed up app launches; cleaning them is generally unnecessary.',
    descAr: 'اختياري. يستخدم ويندوز هذه السجلات لتسريع فتح التطبيقات، وتنظيفها غير ضروري عادةً.',
  },
  {
    key: 'RecycleBin', icon: 'icoRecycleBin', en: 'Recycle Bin', ar: 'سلة المحذوفات',
    descEn: 'Emptying the Recycle Bin permanently deletes its contents.',
    descAr: 'إفراغ سلة المحذوفات يحذف محتوياتها نهائيًا.',
  },
  {
    key: 'BrokenShortcuts', icon: 'icoBrokenShortcuts', en: 'Broken Shortcuts', ar: 'الاختصارات المعطّلة',
    descEn: 'Start menu and desktop shortcuts whose target no longer exists. You review each shortcut before removal.',
    descAr: 'اختصارات قائمة ابدأ وسطح المكتب التي لم يعد هدفها موجودًا. تراجع كل اختصار قبل حذفه.',
  },
  {
    key: 'RamCache', icon: 'icoRamCache', en: 'RAM Cache (Standby Memory)', ar: 'ذاكرة الرام المؤقتة (ذاكرة الاستعداد)',
    descEn: 'Windows manages cached memory automatically. Frequent cleaning is unnecessary and needs administrator rights.',
    descAr: 'يدير ويندوز الذاكرة المخزّنة تلقائيًا. التنظيف المتكرر غير ضروري ويتطلب صلاحيات المسؤول.',
  },
];

const DEFAULT_SELECTION = ['UserTemp', 'SystemTemp'];

export default function Cleaner() {
  const { t, ar, settings, updateSettings, log, toast, setOperationActive } = useApp();
  const [scan, setScan] = useState<CleanerScanResult | null>(null);
  const [scanning, setScanning] = useState(true);
  const [cleaning, setCleaning] = useState(false);
  const [cancelling, setCancelling] = useState(false);
  const [result, setResult] = useState<CleanerCleanResult | null>(null);
  const [confirmOpen, setConfirmOpen] = useState(false);
  const [shortcutChoice, setShortcutChoice] = useState<Set<string>>(new Set());
  const cancelledRef = useRef(false);
  const ringRef = useRef<HTMLDivElement | null>(null);
  const summaryRef = useRef<HTMLElement | null>(null);
  const rowRefs = useRef<Array<HTMLDivElement | null>>([]);
  const enteredRef = useRef(false);

  // WPF Cleaner page construction: rows enter with 60 + index * 45 ms delay, summary at 160 ms.
  useEffect(() => {
    if (enteredRef.current) return;
    enteredRef.current = true;
    rowRefs.current.forEach((row, index) => playEnter(row, 16, 60 + index * 45, 340));
    playEnter(summaryRef.current, 16, 160, 340);
  }, []);

  // WPF cleanerOperationActive: no page change or periodic notice while scanning or cleaning.
  useEffect(() => {
    const active = scanning || cleaning;
    setOperationActive(active);
    return () => setOperationActive(false);
  }, [scanning, cleaning, setOperationActive]);

  const selectedKeys = useMemo(() => {
    const saved = settings.cleanerCategories ?? DEFAULT_SELECTION;
    return saved.filter((key) => CATEGORIES.some((c) => c.key === key));
  }, [settings.cleanerCategories]);

  const scanCategories = useCallback(
    async (silent = false) => {
      if (!silent) setScanning(true);
      try {
        const data = await api.scanCleaner();
        setScan(data);
      } catch (e) {
        const message = e instanceof Error ? e.message : String(e);
        toast(message, 'error');
        log('ERROR', `Quick Cleaner scan failed: ${message}`);
      } finally {
        if (!silent) setScanning(false);
      }
    },
    [log, toast],
  );

  useEffect(() => {
    scanCategories(false);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const resultByKey = useMemo(() => {
    const map = new Map<string, CleanerCategoryResult>();
    for (const category of scan?.categories ?? []) map.set(category.key, category);
    return map;
  }, [scan]);

  const candidates: ShortcutCandidate[] = resultByKey.get('BrokenShortcuts')?.candidates ?? [];

  const toggleCategory = (key: string, checked: boolean) => {
    const next = new Set(selectedKeys);
    if (checked) next.add(key);
    else next.delete(key);
    updateSettings({ cleanerCategories: CATEGORIES.map((c) => c.key).filter((k) => next.has(k)) });
  };

  const selectAll = () => updateSettings({ cleanerCategories: CATEGORIES.map((c) => c.key) });
  const clearAll = () => updateSettings({ cleanerCategories: [] });

  const foundBytes = useMemo(() => {
    let total = 0;
    for (const category of scan?.categories ?? []) {
      if (category.key !== 'RamCache' && !category.error) total += category.bytes;
    }
    return total;
  }, [scan]);

  const selectedBytes = useMemo(() => {
    let total = 0;
    for (const key of selectedKeys) {
      if (key === 'RamCache') continue;
      const category = resultByKey.get(key);
      if (category && !category.error) total += category.bytes;
    }
    return total;
  }, [selectedKeys, resultByKey]);

  const includesDisk = selectedKeys.some((key) => key !== 'RamCache');
  const canClean = !scanning && !cleaning && selectedKeys.length > 0;
  const allSelected = selectedKeys.length === CATEGORIES.length;

  const categoryLabel = (key: string) => {
    const meta = CATEGORIES.find((c) => c.key === key);
    return meta ? t(meta.en, meta.ar) : key;
  };

  const summaryText = (category: CleanerCategoryResult | undefined): React.ReactNode => {
    if (!category) return t('Not scanned', 'لم يُفحص');
    if (category.error) return t('Unavailable or access denied', 'غير متاح أو تعذر الوصول');
    const files = <bdi dir="ltr">{formatNumber(category.files, ar)}</bdi>;
    const dirs = <bdi dir="ltr">{formatNumber(category.directories, ar)}</bdi>;
    const bytes = <bdi dir="ltr">{formatBytes(category.bytes, ar)}</bdi>;
    if (category.key === 'RamCache') {
      return ar ? <>الذاكرة المخزّنة التقديرية: {bytes}</> : <>Estimated cached memory: {bytes}</>;
    }
    if (category.key === 'BrokenShortcuts') {
      return ar ? <>{files} اختصارًا معطّلًا</> : <>{files} broken shortcuts</>;
    }
    if (category.key === 'RecycleBin') {
      return ar ? <>{files} عنصرًا · {bytes}</> : <>{files} items · {bytes}</>;
    }
    return (
      <>
        {ar ? (
          <>{files} ملفًا · {dirs} مجلدًا · {bytes}</>
        ) : (
          <>{files} files · {dirs} folders · {bytes}</>
        )}
        {category.skipped > 0 ? (
          ar ? (
            <> · تم تخطي <bdi dir="ltr">{formatNumber(category.skipped, ar)}</bdi></>
          ) : (
            <> · <bdi dir="ltr">{formatNumber(category.skipped, ar)}</bdi> skipped</>
          )
        ) : null}
      </>
    );
  };

  const openConfirm = () => {
    const sc = candidates;
    setShortcutChoice(new Set(selectedKeys.includes('BrokenShortcuts') && sc.length > 0 ? sc.map((c) => c.path) : []));
    setConfirmOpen(true);
  };

  const doClean = async () => {
    setConfirmOpen(false);
    setCleaning(true);
    setCancelling(false);
    cancelledRef.current = false;
    setResult(null);
    let keys = [...selectedKeys];
    let shortcutPaths: string[] = [];
    if (keys.includes('BrokenShortcuts')) {
      shortcutPaths = candidates.filter((c) => shortcutChoice.has(c.path)).map((c) => c.path);
      if (shortcutPaths.length === 0) keys = keys.filter((k) => k !== 'BrokenShortcuts');
    }
    if (keys.length === 0) {
      setCleaning(false);
      toast(t('No categories were selected for cleaning.', 'لم تُحدد أي فئة للتنظيف.'), 'info');
      return;
    }
    log('INFO', 'Quick cleanup started.');
    try {
      const outcome = await api.cleanCleaner(keys, shortcutPaths);
      setResult(outcome);
      // WPF Decor.Burst at the gauge when anything was really cleaned.
      if (!outcome.cancelled && (outcome.files > 0 || outcome.freedBytes > 0)) {
        const rect = ringRef.current?.getBoundingClientRect();
        if (rect) burstAt(rect.left + rect.width / 2, rect.top + rect.height / 2);
      }
      if (outcome.cancelled) {
        log('INFO', 'Quick Cleaner cancelled.');
      } else {
        const summary = `Quick cleanup finished: ${outcome.files} files, ${outcome.freedBytes} bytes, ${outcome.skipped} skipped, ${outcome.failedCategories} unavailable categories.`;
        log(outcome.failedCategories > 0 || outcome.skipped > 0 ? 'WARNING' : outcome.files > 0 || outcome.freedBytes > 0 ? 'SUCCESS' : 'INFO', summary);
      }
      await scanCategories(true);
    } catch (e) {
      const message = e instanceof Error ? e.message : String(e);
      log('ERROR', `Quick Cleaner failed: ${message}`);
      toast(message, 'error');
    } finally {
      setCleaning(false);
      setCancelling(false);
    }
  };

  const cancelCleaning = async () => {
    setCancelling(true);
    try {
      await api.cancelCleaner();
    } catch {
      // ignore
    }
  };

  const scanComplete = Boolean(scan) && !scanning;
  const percent = scanComplete && foundBytes > 0 ? (selectedBytes / foundBytes) * 100 : 0;
  const ringText = !scanComplete && !cleaning
    ? '...'
    : includesDisk
      ? formatBytes(selectedBytes, ar)
      : '—';

  const diskOutcome: React.ReactNode = result
    ? ar ? (
        <>
          تم تنظيف <bdi dir="ltr">{formatBytes(result.freedBytes, ar)}</bdi> · <bdi dir="ltr">{formatNumber(result.files, ar)}</bdi> ملفًا · <bdi dir="ltr">{formatNumber(result.directories, ar)}</bdi> مجلدًا
          {result.skipped > 0 ? <> · تم تخطي <bdi dir="ltr">{formatNumber(result.skipped, ar)}</bdi></> : null}
          {result.failedCategories > 0 ? <> · <bdi dir="ltr">{formatNumber(result.failedCategories, ar)}</bdi> فئات غير متاحة</> : null}
        </>
      ) : (
        <>
          <bdi dir="ltr">{formatBytes(result.freedBytes, ar)}</bdi> cleaned · <bdi dir="ltr">{formatNumber(result.files, ar)}</bdi> files · <bdi dir="ltr">{formatNumber(result.directories, ar)}</bdi> folders
          {result.skipped > 0 ? <> · <bdi dir="ltr">{formatNumber(result.skipped, ar)}</bdi> skipped</> : null}
          {result.failedCategories > 0 ? <> · <bdi dir="ltr">{formatNumber(result.failedCategories, ar)}</bdi> categories unavailable</> : null}
        </>
      )
    : '';

  return (
    <div className="page cleaner-page">
      <header className="page-head">
        <h1 className="page-title">{t('Quick Cleaner', 'التنظيف السريع')}</h1>
      </header>
      <p className="page-intro">
        <span>{t('Scans temporary files of all ages. Locked and inaccessible items are skipped. Prefetch cleanup is optional and generally unnecessary.', 'يشمل الفحص الملفات المؤقتة بجميع أعمارها، مع تجاوز الملفات المقفلة أو التي يتعذر الوصول إليها. تنظيف Prefetch اختياري وغير ضروري عادةً.')}</span>
      </p>

      <div className="cleaner-layout">
        <section className="cleaner-list-panel">
          <div className="cleaner-categories">
            {CATEGORIES.map((meta, rowIndex) => {
              const checked = selectedKeys.includes(meta.key);
              const category = resultByKey.get(meta.key);
              const label = t(meta.en, meta.ar);
              let status: React.ReactNode = summaryText(category);
              if (scanning && !scan) status = t('Scanning…', 'جارٍ الفحص…');
              else if (meta.key === 'RecycleBin' && category && !category.error) {
                status = (
                  <>
                    <bdi dir="ltr">{formatNumber(category.files, ar)}</bdi>
                    {ar ? ' عنصرًا · ' : ' items · '}
                    <bdi dir="ltr">{formatBytes(category.bytes, ar)}</bdi>
                    {ar ? ' · 0 تم تخطيه' : ' · 0 skipped'}
                  </>
                );
              }
              return (
                <div
                  key={meta.key}
                  ref={(el) => {
                    rowRefs.current[rowIndex] = el;
                  }}
                  className={`cleaner-row ${checked ? 'checked' : ''} ${category?.error ? 'unavailable' : ''}`}
                >
                  <span className="cleaner-row-icon"><Icon name={meta.icon} size={24} strokeWidth={1.6} /></span>
                  <div className="cleaner-row-main">
                    <div className="cleaner-row-title">{label}</div>
                    <div className={`cleaner-summary ${category?.error ? 'error-text' : ''}`}>
                      {meta.key === 'RamCache' && (!category || (!category.error && category.bytes <= 0) || category.error)
                        ? t('Not scanned', 'لم يُفحص')
                        : status}
                    </div>
                    {meta.key === 'RamCache' ? (
                      <div className="cleaner-row-note">
                        {t(
                          'Windows manages cached memory automatically. Frequent RAM cache cleaning is unnecessary and may temporarily reduce system performance.',
                          'يدير ويندوز ذاكرة التخزين المؤقت تلقائيًا. لا يُنصح بتنظيف ذاكرة الرام بشكل متكرر، فقد يؤدي ذلك إلى انخفاض مؤقت في أداء النظام.',
                        )}
                      </div>
                    ) : null}
                  </div>
                  <label
                    className="cleaner-switch"
                    title={meta.key === 'RecycleBin' ? t('Emptying the Recycle Bin permanently deletes its contents.', 'إفراغ سلة المحذوفات يحذف محتوياتها نهائيًا.') : undefined}
                  >
                    <input
                      type="checkbox"
                      checked={checked}
                      disabled={cleaning}
                      onChange={(event) => toggleCategory(meta.key, event.target.checked)}
                      aria-label={label}
                    />
                    <span className="cleaner-switch-track"><span className="cleaner-switch-thumb" /></span>
                  </label>
                </div>
              );
            })}
          </div>

          <div className="cleaner-list-actions">
            <button className="btn btn-secondary cleaner-bulk-btn" onClick={selectAll} disabled={cleaning || allSelected}>
              {t('Select All', 'تحديد الكل')}
            </button>
            <button className="btn btn-secondary cleaner-bulk-btn" onClick={clearAll} disabled={cleaning || selectedKeys.length === 0}>
              {t('Clear All', 'إلغاء الكل')}
            </button>
          </div>
        </section>

        <aside className="card cleaner-summary-card" ref={summaryRef}>
          <div className="cleaner-ring-wrap" ref={ringRef}>
            <Gauge percent={cleaning ? 100 : scanComplete ? percent : 0} size={248} spinning={cleaning || (scanning && !scan)}>
              <div className="cleaner-ring-text">
                <strong><bdi dir="ltr">{ringText}</bdi></strong>
                <span>{cleaning ? t('Cleaning selected items', 'جارٍ تنظيف العناصر المحددة') : t('Selected for cleaning', 'المحدد للتنظيف')}</span>
              </div>
            </Gauge>
          </div>
          <button className="btn btn-primary cleaner-clean-btn" onClick={openConfirm} disabled={!canClean}>
            {cleaning ? <Spinner size={18} /> : null}
            <span>{cleaning ? t('Cleaning…', 'جارٍ التنظيف…') : t('Clean selected', 'نظّف المحدد')}</span>
          </button>
          <p className="cleaner-status-text">
            {cleaning
              ? t('Cleaning selected items…', 'جارٍ تنظيف العناصر المحددة…')
              : result && !result.cancelled && diskOutcome
                ? diskOutcome
                : !scanComplete
                  ? t('Scanning…', 'جارٍ الفحص…')
                  : selectedKeys.length === 0
                    ? t('Select at least one category.', 'اختر فئة واحدة على الأقل.')
                    : ''}
          </p>
          {cleaning ? (
            <button className="btn btn-secondary btn-sm cleaner-cancel-btn" onClick={cancelCleaning} disabled={cancelling}>
              {cancelling ? <Spinner size={14} /> : <Icon name="close" size={14} />}
              <span>{cancelling ? t('Cancelling…', 'جارٍ الإلغاء…') : t('Cancel', 'إلغاء')}</span>
            </button>
          ) : null}

          {result && (result.cancelled || result.freedBytes <= 0) ? (
            <div className={`cleaner-result ${result.cancelled ? 'cancelled' : 'neutral'}`}>
              <div className="cleaner-result-title">
                <Icon name={result.cancelled ? 'info' : 'shield'} size={17} />
                <strong>
                  {result.cancelled
                    ? t('Cancelled; completed deletions cannot be undone.', 'أُلغي العمل؛ لا يمكن التراجع عن الملفات التي حُذفت بالفعل.')
                    : t('Nothing needed cleaning', 'لا شيء يحتاج إلى تنظيف')}
                </strong>
              </div>
              {result.messages.length > 0 && !result.cancelled ? (
                <ul className="cleaner-result-lines">
                  {result.messages.filter((m) => m.toLowerCase().includes('recycle') || m.toLowerCase().includes('standby') || m.toLowerCase().includes('shortcut')).map((m) => <li key={m}>{m}</li>)}
                </ul>
              ) : null}
            </div>
          ) : null}
          {result && !result.cancelled && result.categories.some((c) => c.error) ? (
            <div className="cleaner-warnings">
              {result.categories.filter((c) => c.error).map((c) => (
                <p key={c.key}><Icon name="warning" size={14} /><span><strong>{categoryLabel(c.key)}:</strong> {c.error}</span></p>
              ))}
            </div>
          ) : null}
        </aside>
      </div>

      {confirmOpen ? (
        <Modal
          title={t('Confirm Quick Cleanup', 'تأكيد التنظيف السريع')}
          subtitle={t('Review what will be cleaned before continuing.', 'راجع ما سيتم تنظيفه قبل المتابعة.')}
          icon="sparkles"
          size="md"
          onClose={() => setConfirmOpen(false)}
          footer={
            <>
              <button className="btn btn-secondary" onClick={() => setConfirmOpen(false)}>{t('Cancel', 'إلغاء')}</button>
              <button className="btn btn-primary" onClick={doClean}>
                <Icon name="sparkles" size={16} />
                <span>{t('Clean selected', 'نظّف المحدد')}</span>
              </button>
            </>
          }
        >
          <ul className="confirm-list">
            {selectedKeys.map((key) => {
              const category = resultByKey.get(key);
              return (
                <li key={key}>
                  <Icon name={CATEGORIES.find((c) => c.key === key)?.icon ?? 'folder'} size={17} />
                  <div>
                    <strong>{categoryLabel(key)}</strong>
                    <span>{summaryText(category)}</span>
                  </div>
                </li>
              );
            })}
          </ul>
          {selectedKeys.includes('RecycleBin') ? (
            <div className="confirm-warning"><Icon name="warning" size={17} /><span>{t('Emptying the Recycle Bin permanently deletes its contents.', 'إفراغ سلة المحذوفات يحذف محتوياتها نهائيًا.')}</span></div>
          ) : null}
          {selectedKeys.includes('RamCache') ? (
            <div className="confirm-warning"><Icon name="warning" size={17} /><span>{t('Release standby memory now. Windows may rebuild this cache, and administrator rights are required.', 'تحرير ذاكرة الاستعداد الآن. قد يعيد ويندوز بناء هذه الذاكرة، وتلزم صلاحيات المسؤول.')}</span></div>
          ) : null}
          {selectedKeys.includes('Prefetch') ? (
            <div className="confirm-info"><Icon name="info" size={17} /><span>{t('Prefetch traces help Windows launch apps faster. Cleaning them is optional and generally unnecessary.', 'تساعد سجلات Prefetch ويندوز على فتح التطبيقات أسرع. تنظيفها اختياري وغير ضروري عادةً.')}</span></div>
          ) : null}
          {selectedKeys.includes('BrokenShortcuts') && candidates.length > 0 ? (
            <div className="shortcut-review">
              <div className="shortcut-review-head">
                <strong>{t(`Review broken shortcuts (${candidates.length})`, `راجع الاختصارات المعطّلة (${candidates.length})`)}</strong>
                <button
                  className="btn btn-ghost btn-sm"
                  onClick={() => setShortcutChoice(shortcutChoice.size === candidates.length ? new Set() : new Set(candidates.map((c) => c.path)))}
                >
                  {shortcutChoice.size === candidates.length ? t('Deselect All', 'إلغاء التحديد') : t('Select all', 'تحديد الكل')}
                </button>
              </div>
              <ul>
                {candidates.map((candidate) => (
                  <li key={candidate.path}>
                    <label>
                      <input
                        type="checkbox"
                        checked={shortcutChoice.has(candidate.path)}
                        onChange={() => {
                          const next = new Set(shortcutChoice);
                          if (next.has(candidate.path)) next.delete(candidate.path);
                          else next.add(candidate.path);
                          setShortcutChoice(next);
                        }}
                      />
                      <span className="checkbox-box"><Icon name="check" size={12} /></span>
                      <span className="shortcut-text">
                        <strong>{candidate.name}.lnk</strong>
                        <span className="mono" dir="ltr">{candidate.target}</span>
                      </span>
                    </label>
                  </li>
                ))}
              </ul>
            </div>
          ) : null}
          {selectedKeys.includes('BrokenShortcuts') && candidates.length === 0 ? (
            <p className="muted-note">{t('No broken shortcuts were found.', 'لم يتم العثور على اختصارات معطّلة.')}</p>
          ) : null}
        </Modal>
      ) : null}
    </div>
  );
}
