import { useEffect, useRef } from 'react';

export const RUST_NOTICE_KEY = 'rustNoticeSeen';

export default function RustNotice({
  open,
  onClose,
  onFeedback,
}: {
  open: boolean;
  onClose: () => void;
  onFeedback: () => void;
}) {
  const okRef = useRef<HTMLButtonElement | null>(null);

  useEffect(() => {
    if (!open) return;
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        event.preventDefault();
        event.stopPropagation();
        onClose();
      }
    };
    document.addEventListener('keydown', onKeyDown);
    const frame = window.requestAnimationFrame(() => okRef.current?.focus());
    return () => {
      document.removeEventListener('keydown', onKeyDown);
      window.cancelAnimationFrame(frame);
    };
  }, [open, onClose]);

  return (
    <div id="notice" className="notice-overlay" hidden={!open}>
      <div className="notice-card" dir="rtl" role="dialog" aria-modal="true" aria-labelledby="notice-title">
        <div className="notice-head">
          <h1 id="notice-title">تنويه</h1>
          <button type="button" className="notice-x" data-close aria-label="إغلاق" onClick={onClose}>
            &times;
          </button>
        </div>
        <p className="notice-intro">
          نود التنويه أنه تم تغيير لغة البرنامج من <bdi dir="ltr">C#</bdi> إلى <bdi dir="ltr">Rust</bdi>، وأسباب ذلك هي:
        </p>
        <ol className="notice-list">
          <li><span>1</span>جعل البرنامج خفيفًا وسريعًا</li>
          <li><span>2</span>مساحة البرنامج أصبحت أقل بكثير من السابق</li>
          <li><span>3</span>حماية أكثر للبرنامج</li>
        </ol>
        <p className="notice-foot">
          وإن كانت لديكم اقتراحات أو ملاحظات{' '}
          <a
            href="#"
            id="notice-feedback"
            onClick={(event) => {
              event.preventDefault();
              onFeedback();
            }}
          >
            اضغط هنا
          </a>
          . يشرفنا دائمًا قراءة ملاحظاتكم واقتراحاتكم، فهذا يجعلكم جزءًا من البرنامج.
        </p>
        <button type="button" className="notice-ok" data-close ref={okRef} onClick={onClose}>
          حسنًا، فهمت
        </button>
      </div>
    </div>
  );
}
