import { useCallback, useEffect, useMemo, useState } from 'react';
import { api } from '../api';
import { useApp } from '../context';
import { formatBytes, formatDate, formatNumber } from '../format';
import { Icon } from '../icons';
import { EmptyState, Modal, Spinner } from '../ui';
import type { ActionResult, QuarantineEntry } from '../types';

type Confirm = { kind: 'delete' | 'empty'; ids: string[]; label: string };

export default function Quarantine({ onClose }: { onClose: () => void }) {
  const { t, ar, log, toast } = useApp();
  const [entries, setEntries] = useState<QuarantineEntry[] | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [status, setStatus] = useState<{ kind: 'success' | 'error' | 'info'; text: string } | null>(null);
  const [confirm, setConfirm] = useState<Confirm | null>(null);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const list = await api.listQuarantine();
      list.sort((a, b) => (b.quarantinedAt || '').localeCompare(a.quarantinedAt || ''));
      setEntries(list);
    } catch (e) {
      const message = e instanceof Error ? e.message : String(e);
      setError(message);
      log('ERROR', `Quarantine list failed: ${message}`);
    } finally {
      setLoading(false);
    }
  }, [log]);

  useEffect(() => {
    load();
  }, [load]);

  const totals = useMemo(() => {
    const list = entries ?? [];
    return {
      count: list.length,
      bytes: list.reduce((sum, entry) => sum + Math.max(0, entry.sizeBytes), 0),
    };
  }, [entries]);

  const applyResults = (results: ActionResult[], verbEn: string, verbAr: string) => {
    const ok = results.filter((r) => r.success);
    const failed = results.filter((r) => !r.success);
    if (ok.length > 0 && failed.length === 0) {
      const text = t(`${verbEn} ${formatNumber(ok.length, ar)} item(s).`, `تم ${verbAr} ${formatNumber(ok.length, ar)} عنصر.`);
      setStatus({ kind: 'success', text });
      toast(text, 'success');
    } else if (ok.length > 0) {
      const text = t(
        `${verbEn} ${ok.length} item(s); ${failed.length} failed: ${failed[0].error ?? ''}`,
        `تم ${verbAr} ${ok.length} عنصرًا؛ تعذر ${failed.length}: ${failed[0].error ?? ''}`,
      );
      setStatus({ kind: 'error', text });
      toast(text, 'error');
    } else if (failed.length > 0) {
      const text = t(`Could not ${verbEn.toLowerCase()} the item: ${failed[0].error ?? ''}`, `تعذر ${verbAr} العنصر: ${failed[0].error ?? ''}`);
      setStatus({ kind: 'error', text });
      toast(text, 'error');
    }
    results.filter((r) => !r.success).forEach((r) => log('WARNING', `Quarantine ${verbEn.toLowerCase()} failed: ${r.path} — ${r.error ?? ''}`));
  };

  const restore = async (entry: QuarantineEntry) => {
    setBusy(entry.id);
    setStatus(null);
    try {
      const results = await api.restoreQuarantine([entry.id]);
      applyResults(results, 'Restored', 'استعادة');
      log(results.some((r) => r.success) ? 'SUCCESS' : 'WARNING', `Quarantine restore: ${entry.originalPath}`);
      await load();
    } catch (e) {
      const message = e instanceof Error ? e.message : String(e);
      setStatus({ kind: 'error', text: message });
      toast(message, 'error');
    } finally {
      setBusy(null);
    }
  };

  const doDelete = async () => {
    if (!confirm) return;
    const current = confirm;
    setConfirm(null);
    setBusy(current.kind === 'empty' ? '__all__' : current.ids[0]);
    setStatus(null);
    try {
      const results = await api.deleteQuarantine(current.ids);
      const freed = results.filter((r) => r.success).reduce((sum, r) => sum + r.freedBytes, 0);
      if (results.some((r) => r.success)) {
        const text = t(
          `Permanently deleted ${results.filter((r) => r.success).length} item(s)${freed > 0 ? ` · ${formatBytes(freed, ar)} freed` : ''}.`,
          `تم حذف ${results.filter((r) => r.success).length} عنصرًا نهائيًا${freed > 0 ? ` · تحرير ${formatBytes(freed, ar)}` : ''}.`,
        );
        setStatus({ kind: 'success', text });
        toast(text, 'success');
        log('SUCCESS', `Quarantine delete: ${results.filter((r) => r.success).length} item(s), ${freed} bytes.`);
      }
      applyResults(results.filter((r) => !r.success), 'Deleted', 'حذف');
      await load();
    } catch (e) {
      const message = e instanceof Error ? e.message : String(e);
      setStatus({ kind: 'error', text: message });
      toast(message, 'error');
    } finally {
      setBusy(null);
    }
  };

  const openFolder = async () => {
    try {
      await api.openQuarantineFolder();
    } catch (e) {
      toast(e instanceof Error ? e.message : String(e), 'error');
    }
  };

  const askDelete = (entry: QuarantineEntry) => setConfirm({ kind: 'delete', ids: [entry.id], label: entry.label || entry.originalPath });
  const askEmpty = () => {
    if (!entries || entries.length === 0) return;
    setConfirm({ kind: 'empty', ids: entries.map((e) => e.id), label: '' });
  };

  return (
    <>
      <Modal
        title={t('Polar Quarantine', 'حجر Polar')}
        subtitle={t(
          'Quarantined items were moved, not permanently deleted. Restore puts an item back in its original path only when that path is free. Registry entries remain Registry backups and are not restored from here.',
          'نُقلت العناصر المحجورة ولم تُحذف نهائيًا. تُعيد الاستعادة العنصر إلى مساره الأصلي فقط إذا كان المسار متاحًا. إدخالات الريجستري تبقى نسخًا احتياطية ولا تُستعاد من هنا.',
        )}
        icon="shield"
        size="lg"
        onClose={busy ? undefined : onClose}
        dismissable={!busy}
        footer={
          <>
            <button className="btn btn-secondary" onClick={load} disabled={loading || Boolean(busy)}>
              {loading ? <Spinner size={15} /> : <Icon name="refresh" size={15} />}
              <span>{t('Refresh', 'تحديث')}</span>
            </button>
            <button className="btn btn-secondary" onClick={openFolder}>
              <Icon name="folderOpen" size={15} />
              <span>{t('Open folder', 'فتح المجلد')}</span>
            </button>
            <span className="grow" />
            <button className="btn btn-danger" onClick={askEmpty} disabled={!entries || entries.length === 0 || Boolean(busy)}>
              <Icon name="trash" size={15} />
              <span>{t('Empty quarantine', 'إفراغ الحجر')}</span>
            </button>
            <button className="btn btn-primary" onClick={onClose} disabled={Boolean(busy)}>{t('Close', 'إغلاق')}</button>
          </>
        }
      >
        <div className="quarantine-summary">
          <div className="quarantine-summary-item">
            <span className="quarantine-summary-icon"><Icon name="shield" size={18} /></span>
            <div>
              <strong>{entries ? formatNumber(totals.count, ar) : '…'}</strong>
              <span>{t('quarantined items', 'عناصر محجورة')}</span>
            </div>
          </div>
          <div className="quarantine-summary-item">
            <span className="quarantine-summary-icon"><Icon name="database" size={18} /></span>
            <div>
              <strong>{entries ? formatBytes(totals.bytes, ar) : '…'}</strong>
              <span>{t('total quarantined size', 'إجمالي حجم المحجور')}</span>
            </div>
          </div>
        </div>

        {status ? (
          <div className={`feedback-status ${status.kind}`} role="status">
            <Icon name={status.kind === 'success' ? 'check' : status.kind === 'error' ? 'warning' : 'info'} size={16} />
            <span>{status.text}</span>
          </div>
        ) : null}

        {loading && !entries ? (
          <div className="loading-panel card"><Spinner size={24} /><span>{t('Reading quarantined items…', 'جارٍ قراءة العناصر المحجورة…')}</span></div>
        ) : error && !entries ? (
          <div className="card">
            <EmptyState icon="warning" title={t('Could not read the quarantine index', 'تعذر قراءة فهرس الحجر')} text={error} action={<button className="btn btn-secondary btn-sm" onClick={load}><Icon name="refresh" size={15} /><span>{t('Retry', 'أعد المحاولة')}</span></button>} />
          </div>
        ) : entries && entries.length === 0 ? (
          <EmptyState
            icon="shield"
            tone="success"
            title={t('No quarantined items', 'لا توجد عناصر محجورة')}
            text={t('When you keep a restorable copy of leftover files, they appear here until restored or permanently deleted.', 'عندما تحتفظ بنسخة قابلة للاستعادة من المخلفات، تظهر هنا إلى أن تُستعاد أو تُحذف نهائيًا.')}
          />
        ) : (
          <ul className="quarantine-list">
            {(entries ?? []).map((entry) => {
              const isBusy = busy === entry.id;
              const isDir = entry.kind === 'folder';
              return (
                <li key={entry.id} className="quarantine-row">
                  <span className={`quarantine-icon ${isDir ? 'folder' : 'file'}`}>
                    <Icon name={isDir ? 'folder' : 'file'} size={20} />
                  </span>
                  <div className="quarantine-main">
                    <div className="quarantine-title">
                      <strong title={entry.label || entry.originalPath}>
                        {entry.label || t('Quarantined item', 'عنصر محجور')}
                      </strong>
                      {entry.owner ? <span className="badge">{entry.owner}</span> : null}
                      <span className="badge">{formatBytes(entry.sizeBytes, ar)}</span>
                    </div>
                    <span className="mono quarantine-path" dir="ltr" title={entry.originalPath}>{entry.originalPath}</span>
                    <span className="quarantine-meta">
                      <Icon name="clock" size={13} />
                      <span>{formatDate(entry.quarantinedAt, ar)}</span>
                      <span className="dot-sep">·</span>
                      <span>{isDir ? t('Folder moved intact', 'مجلد نُقل كاملًا') : t('File moved intact', 'ملف نُقل كاملًا')}</span>
                    </span>
                  </div>
                  <div className="quarantine-actions">
                    <button className="btn btn-secondary btn-sm" onClick={() => restore(entry)} disabled={Boolean(busy)}>
                      {isBusy && busy !== '__all__' ? <Spinner size={14} /> : <Icon name="restore" size={15} />}
                      <span>{t('Restore', 'استعادة')}</span>
                    </button>
                    <button className="btn btn-danger btn-sm" onClick={() => askDelete(entry)} disabled={Boolean(busy)}>
                      <Icon name="trash" size={15} />
                      <span>{t('Delete', 'حذف')}</span>
                    </button>
                  </div>
                </li>
              );
            })}
          </ul>
        )}
      </Modal>

      {confirm ? (
        <Modal
          title={confirm.kind === 'empty' ? t('Empty Polar Quarantine?', 'إفراغ حجر Polar؟') : t('Delete quarantined item permanently?', 'حذف العنصر المحجور نهائيًا؟')}
          subtitle={confirm.kind === 'empty' ? t(`${formatNumber(totals.count, ar)} item(s) · ${formatBytes(totals.bytes, ar)}`, `${formatNumber(totals.count, ar)} عنصرًا · ${formatBytes(totals.bytes, ar)}`) : confirm.label}
          icon="warning"
          size="sm"
          onClose={() => setConfirm(null)}
          footer={
            <>
              <button className="btn btn-secondary" onClick={() => setConfirm(null)}>{t('Cancel', 'إلغاء')}</button>
              <button className="btn btn-danger" onClick={doDelete}>
                <Icon name="trash" size={16} />
                <span>{confirm.kind === 'empty' ? t('Empty quarantine', 'إفراغ الحجر') : t('Delete permanently', 'حذف نهائي')}</span>
              </button>
            </>
          }
        >
          <div className="confirm-warning">
            <Icon name="warning" size={18} />
            <span>
              {confirm.kind === 'empty'
                ? t('All quarantined items will be permanently deleted and cannot be recovered. Items already restored are not affected.', 'ستُحذف جميع العناصر المحجورة نهائيًا ولا يمكن استعادتها. العناصر المستعادة سابقًا غير متأثرة.')
                : t('This quarantined copy will be permanently deleted and cannot be recovered. Restore it first if you want to keep it.', 'ستُحذف هذه النسخة المحجورة نهائيًا ولا يمكن استعادتها. استعدها أولًا إذا أردت الاحتفاظ بها.')}
            </span>
          </div>
        </Modal>
      ) : null}
    </>
  );
}
