import { useMemo, useState } from 'react';
import { api } from '../api';
import { useApp } from '../context';
import { Icon } from '../icons';
import { Modal, Spinner } from '../ui';

type Category = 'bug' | 'suggestion' | 'other';
const MAX_LENGTH = 2000;

function feedbackError(code: string, t: (en: string, ar: string) => string): string {
  switch (code) {
    case 'invalid_category':
      return t('Please select a category.', 'يرجى اختيار الفئة.');
    case 'too_short':
      return t('Please enter at least five characters.', 'يرجى كتابة خمسة أحرف على الأقل.');
    case 'too_long':
      return t('The message must be at most 2,000 characters.', 'يجب ألا تتجاوز الرسالة 2,000 حرف.');
    case 'rate_limited':
      return t('Too many requests. Please try again later.', 'طلبات كثيرة؛ حاول مجددًا لاحقًا.');
    case 'network':
      return t('Could not send feedback. Your message has been kept; check your connection and try again.', 'تعذر إرسال الملاحظات. احتُفظ برسالتك؛ تحقق من الاتصال وحاول مجددًا.');
    case 'rejected':
    case 'invalid_response':
      return t('The feedback service could not accept the message. Please try again.', 'تعذر على خدمة الملاحظات قبول الرسالة. حاول مرة أخرى.');
    default:
      return code || t('The feedback service could not accept the message. Please try again.', 'تعذر على خدمة الملاحظات قبول الرسالة. حاول مرة أخرى.');
  }
}

export default function Feedback({ onClose, suggestion = false }: { onClose: () => void; suggestion?: boolean }) {
  const { t, appInfo, log, toast } = useApp();
  const [category, setCategory] = useState<Category>(suggestion ? 'suggestion' : 'bug');
  const [message, setMessage] = useState('');
  const [sending, setSending] = useState(false);
  const [status, setStatus] = useState<{ kind: 'error' | 'success' | 'info'; text: string } | null>(null);

  const chars = useMemo(() => message.length, [message]);

  const send = async () => {
    if (sending) return;
    const trimmed = message.trim();
    if (trimmed.length < 5) {
      setStatus({ kind: 'error', text: t('Please enter at least five characters.', 'يرجى كتابة خمسة أحرف على الأقل.') });
      return;
    }
    if (trimmed.length > MAX_LENGTH) {
      setStatus({ kind: 'error', text: t('The message must be at most 2,000 characters.', 'يجب ألا تتجاوز الرسالة 2,000 حرف.') });
      return;
    }
    setSending(true);
    setStatus({ kind: 'info', text: t('Sending…', 'جارٍ الإرسال…') });
    log('INFO', 'Feedback submission started.');
    try {
      await api.submitFeedback(category, trimmed);
      log('SUCCESS', 'Feedback submitted.');
      setStatus({ kind: 'success', text: t('Thank you — your feedback was sent.', 'شكرًا لك، تم إرسال ملاحظاتك.') });
      setMessage('');
      toast(t('Thank you — your feedback was sent.', 'شكرًا لك، تم إرسال ملاحظاتك.'), 'success');
    } catch (e) {
      const code = e instanceof Error ? e.message : String(e);
      log('WARNING', `Feedback submission failed: ${code}`);
      setStatus({ kind: 'error', text: feedbackError(code, t) });
    } finally {
      setSending(false);
    }
  };

  const categories: { value: Category; en: string; ar: string; icon: 'message' | 'sparkles' | 'edit' }[] = [
    { value: 'bug', en: 'Report a Bug', ar: 'الإبلاغ عن مشكلة', icon: 'message' },
    { value: 'suggestion', en: 'Suggestion', ar: 'اقتراح', icon: 'sparkles' },
    { value: 'other', en: 'Other Feedback', ar: 'ملاحظات أخرى', icon: 'edit' },
  ];

  return (
    <Modal
      title={t('Report a problem or an idea', 'أبلغ عن مشكلة أو اقترح فكرة')}
      subtitle={t('Found a problem or have an idea? Send it to the Polar team.', 'واجهت مشكلة أو لديك فكرة؟ أرسلها إلى فريق Polar.')}
      icon="message"
      size="md"
      onClose={sending ? undefined : onClose}
      dismissable={!sending}
      footer={
        <>
          <button className="btn btn-secondary" onClick={onClose} disabled={sending}>{t('Cancel', 'إلغاء')}</button>
          <button className="btn btn-primary" onClick={send} disabled={sending}>
            {sending ? <Spinner size={16} /> : <Icon name="message" size={16} />}
            <span>{sending ? t('Sending…', 'جارٍ الإرسال…') : t('Send', 'إرسال')}</span>
          </button>
        </>
      }
    >
      <div className="feedback-head-row">
        <span className="feedback-version badge" dir="ltr">v{appInfo?.version ?? '…'}</span>
        <span className="muted-note">{t('Sent directly to the Polar team.', 'تُرسل مباشرةً إلى فريق Polar.')}</span>
      </div>

      <div className="field-label">{t('Category', 'الفئة')}</div>
      <div className="feedback-categories" role="radiogroup" aria-label={t('Category', 'الفئة')}>
        {categories.map((item) => (
          <button
            key={item.value}
            type="button"
            role="radio"
            aria-checked={category === item.value}
            className={`feedback-category ${category === item.value ? 'active' : ''}`}
            onClick={() => { setCategory(item.value); if (status?.kind === 'error') setStatus(null); }}
            disabled={sending}
          >
            <Icon name={item.icon} size={16} />
            <span>{t(item.en, item.ar)}</span>
          </button>
        ))}
      </div>

      <div className="field-label">{t('Message', 'الرسالة')}</div>
      <div className="feedback-textarea-wrap">
        <textarea
          value={message}
          onChange={(e) => { setMessage(e.target.value); if (status?.kind === 'error') setStatus(null); }}
          maxLength={MAX_LENGTH}
          rows={8}
          disabled={sending}
          placeholder={t('Describe the problem or share your suggestion…', 'صف المشكلة أو شارك اقتراحك…')}
          aria-label={t('Message', 'الرسالة')}
        />
        <span className="feedback-counter" dir="ltr">{chars} / {MAX_LENGTH}</span>
      </div>

      <p className="feedback-privacy">
        <Icon name="lock" size={14} />
        <span>{t('Privacy: only the category, message and application version are sent.', 'الخصوصية: تُرسل الفئة والرسالة وإصدار التطبيق فقط.')}</span>
      </p>

      {status ? (
        <div className={`feedback-status ${status.kind}`} role="status">
          <Icon name={status.kind === 'success' ? 'check' : status.kind === 'error' ? 'warning' : 'info'} size={16} />
          <span>{status.text}</span>
        </div>
      ) : null}
    </Modal>
  );
}
