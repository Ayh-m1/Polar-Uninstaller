import { useApp } from '../context';
import { Modal } from '../ui';

export default function Shortcuts({ onClose }: { onClose: () => void }) {
  const { t } = useApp();
  const groups: { titleEn: string; titleAr: string; rows: { keys: string[]; en: string; ar: string }[] }[] = [
    {
      titleEn: 'Application',
      titleAr: 'التطبيق',
      rows: [
        { keys: ['Ctrl', '1…6'], en: 'Switch between pages', ar: 'التنقل بين الصفحات' },
        { keys: ['F1'], en: 'Show this shortcut guide', ar: 'عرض دليل الاختصارات' },
        { keys: ['Esc'], en: 'Close the open dialog', ar: 'إغلاق النافذة المفتوحة' },
      ],
    },
    {
      titleEn: 'File Browser',
      titleAr: 'متصفح الملفات',
      rows: [
        { keys: ['Enter'], en: 'Open the selected folder or file', ar: 'فتح المجلد أو الملف المحدد' },
        { keys: ['Backspace'], en: 'Go back in history', ar: 'الرجوع في السجل' },
        { keys: ['Alt', '←'], en: 'Go back (Alt+Right in Arabic layout)', ar: 'رجوع (Alt+يمين في الواجهة العربية)' },
        { keys: ['Alt', '→'], en: 'Go forward', ar: 'تقدّم' },
        { keys: ['Alt', '↑'], en: 'Go to the parent folder', ar: 'الانتقال إلى المجلد الأعلى' },
        { keys: ['F5'], en: 'Refresh the current folder', ar: 'تحديث المجلد الحالي' },
        { keys: ['Delete'], en: 'Move selected items to the Recycle Bin', ar: 'نقل العناصر المحددة إلى سلة المحذوفات' },
        { keys: ['Shift', 'Delete'], en: 'Delete selected items permanently', ar: 'حذف العناصر المحددة نهائيًا' },
        { keys: ['Ctrl', 'A'], en: 'Select all items', ar: 'تحديد كل العناصر' },
        { keys: ['Click'], en: 'Select one item', ar: 'تحديد عنصر واحد' },
        { keys: ['Ctrl', 'Click'], en: 'Add or remove an item from the selection', ar: 'إضافة عنصر أو إزالته من التحديد' },
        { keys: ['Shift', 'Click'], en: 'Select a range of items', ar: 'تحديد نطاق من العناصر' },
        { keys: ['Esc'], en: 'Clear the selection', ar: 'مسح التحديد' },
      ],
    },
    {
      titleEn: 'Duplicate Files',
      titleAr: 'الملفات المكررة',
      rows: [
        { keys: ['Ctrl', 'A'], en: 'Select all extra copies in every group', ar: 'تحديد كل النسخ الإضافية في جميع المجموعات' },
        { keys: ['Esc'], en: 'Clear the selection', ar: 'مسح التحديد' },
      ],
    },
  ];

  return (
    <Modal
      title={t('Keyboard shortcuts', 'اختصارات لوحة المفاتيح')}
      subtitle={t('Work faster in Polar Uninstaller without leaving the keyboard.', 'اعمل أسرع في Polar Uninstaller دون مغادرة لوحة المفاتيح.')}
      icon="log"
      size="md"
      onClose={onClose}
      footer={<button className="btn btn-primary" onClick={onClose}>{t('Close', 'إغلاق')}</button>}
    >
      <div className="shortcuts-groups">
        {groups.map((group) => (
          <section key={group.titleEn} className="shortcuts-group">
            <h3>{t(group.titleEn, group.titleAr)}</h3>
            <ul>
              {group.rows.map((row) => (
                <li key={row.en}>
                  <span className="shortcut-keys" dir="ltr">
                    {row.keys.map((key) => <kbd key={key}>{key}</kbd>)}
                  </span>
                  <span className="shortcut-desc">{t(row.en, row.ar)}</span>
                </li>
              ))}
            </ul>
          </section>
        ))}
      </div>
    </Modal>
  );
}
