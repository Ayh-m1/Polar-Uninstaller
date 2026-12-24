import { useEffect, useRef, useState } from 'react';
import { api } from '../api';
import { useApp } from '../context';
import { Icon } from '../icons';
import { Modal } from '../ui';

const SUPPORT_URL = 'https://polarwolves.com/supportus/p1682342912';
const SUPPORTERS = [
  { value: 'Ayhm', ltr: true },
  { value: 'moon_ayhm', ltr: true },
  { value: 'أيهم', ltr: false },
];

export default function SupportDonate({ onClose }: { onClose: () => void }) {
  const { t, log, toast } = useApp();
  const [copied, setCopied] = useState<string | null>(null);
  const [opening, setOpening] = useState(false);
  const timer = useRef<number | null>(null);

  useEffect(() => {
    return () => {
      if (timer.current) window.clearTimeout(timer.current);
    };
  }, []);

  const copyName = async (name: string) => {
    try {
      await navigator.clipboard.writeText(name);
      setCopied(name);
      if (timer.current) window.clearTimeout(timer.current);
      timer.current = window.setTimeout(() => setCopied(null), 1400);
    } catch {
      toast(t('Could not copy to the clipboard.', 'تعذر النسخ إلى الحافظة.'), 'error');
    }
  };

  const openSupport = async () => {
    setOpening(true);
    try {
      await api.openUrl(SUPPORT_URL);
      log('INFO', 'Opened the Polar support page.');
    } catch (e) {
      toast(e instanceof Error ? e.message : String(e), 'error');
    } finally {
      setOpening(false);
    }
  };

  return (
    <Modal title={t('Support & Donate', 'الدعم والتبرع')} icon="heart" size="sm" onClose={onClose}>
      <div className="support-panel">
        <span className="support-heart"><Icon name="heart" size={30} /></span>
        <h3 className="support-heading">{t('Support & Donate', 'الدعم والتبرع')}</h3>
        <p className="support-line">{t('Polar Uninstaller is completely free.', 'البرنامج مجاني بالكامل.')}</p>
        <p className="support-line">
          {t(
            "If you'd like to support the developer, press the button and type the name below.",
            'إذا حبيت تدعم المطوّر، اضغط على الزر واكتب الاسم التالي.',
          )}
        </p>

        <div className="support-chips">
          {SUPPORTERS.map((supporter) => {
            const isCopied = copied === supporter.value;
            return (
              <div key={supporter.value} className={`support-chip ${isCopied ? 'copied' : ''}`}>
                <span dir={supporter.ltr ? 'ltr' : 'rtl'}>{supporter.value}</span>
                <button
                  type="button"
                  className="support-copy"
                  onClick={() => copyName(supporter.value)}
                  title={isCopied ? t('Copied', 'تم النسخ') : t('Copy name', 'نسخ الاسم')}
                  aria-label={`${t('Copy name', 'نسخ الاسم')}: ${supporter.value}`}
                >
                  <Icon name={isCopied ? 'check' : 'copy'} size={14} />
                </button>
              </div>
            );
          })}
        </div>

        <div className="support-actions">
          <button className="btn btn-primary btn-lg support-primary" onClick={openSupport} disabled={opening}>
            <Icon name="heart" size={18} />
            <span>{t('Open Support Page', 'افتح صفحة الدعم')}</span>
          </button>
          <button className="btn btn-secondary" onClick={onClose}>{t('Maybe Later', 'ربما لاحقًا')}</button>
        </div>
      </div>
    </Modal>
  );
}
