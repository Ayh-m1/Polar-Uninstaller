import { useEffect, useRef, useState, type CSSProperties } from 'react';
import { useApp } from '../context';
import { Icon } from '../icons';
import { applyTheme, hexRgb, resolveTheme, THEMES, usesLampLighting, type ThemePalette } from '../themes';
import { Modal } from '../ui';

const THEME_ORDER = [
  'Obsidian Gold',
  'Lamplight',
  'Oasis',
  'Dawn Sand',
  'Midnight Champagne',
  'Blue',
  'Black',
  'White',
  'Beige',
  'Pure Black',
  'Espresso',
  'Rose Noir',
  'Emerald',
  'Purple',
  'Crimson',
  'Teal',
];

const ARABIC_NAMES: Record<string, string> = {
  'Obsidian Gold': 'أسود وذهبي',
  Lamplight: 'ضوء السراج',
  Oasis: 'الواحة',
  'Dawn Sand': 'رمال الفجر',
  'Midnight Champagne': 'شامبانيا منتصف الليل',
  Blue: 'الأزرق',
  Black: 'الأسود',
  White: 'الأبيض',
  Beige: 'البيج',
  'Pure Black': 'الأسود الداكن',
  Espresso: 'إسبريسو',
  'Rose Noir': 'الوردي الداكن',
  Emerald: 'الزمردي',
  Purple: 'البنفسجي',
  Crimson: 'القرمزي',
  Teal: 'الفيروزي',
};

function swatch(theme: string, palette: ThemePalette): string {
  if (theme === 'Pure Black') return '#030303';
  if (theme === 'Beige') return '#E5D1B4';
  if (theme === 'White') return '#F4F4F4';
  if (theme === 'Espresso') return palette.glow;
  if (theme === 'Black') return '#050505';
  return palette.accent;
}

function previewColors(theme: string, p: ThemePalette) {
  const light = theme === 'White' || theme === 'Beige' || theme === 'Dawn Sand';
  return {
    bg: theme === 'Black' ? '#050505' : theme === 'Beige' ? '#E5D1B4' : p.background,
    card: p.card,
    border: p.border,
    accent: p.accent,
    text: p.text,
    dim: p.dim,
    glow: p.glow,
    sidebar: p.sidebar ?? p.background,
    hover: p.hover ?? p.card,
    light,
  };
}

function MiniPreview({ theme, palette }: { theme: string; palette: ThemePalette }) {
  const c = previewColors(theme, palette);
  const lamp = usesLampLighting(theme);
  const marks = 24;
  const lit = 15;
  const style: CSSProperties = {
    background: c.bg,
    borderColor: c.border,
    color: c.text,
  };
  const glow = lamp
    ? `radial-gradient(ellipse 62% 75% at 50% -12%, rgba(${hexRgb(c.accent)}, 0.23) 0%, rgba(${hexRgb(c.accent)}, 0.115) 35%, transparent 100%), ${c.bg}`
    : `radial-gradient(ellipse 70% 60% at 18% 0%, ${c.glow} 0%, transparent 68%)`;
  return (
    <div className="theme-mini" style={style} aria-hidden="true">
      <div className="theme-mini-glow" style={{ background: glow }} />
      <div className="wm-nav" style={{ background: c.hover, borderColor: c.border }}>
        <span className="wm-pill" style={{ background: c.accent }} />
        {[0, 1, 2, 3, 4].map((i) => (
          <span key={i} className="wm-nav-item" style={{ background: c.dim }} />
        ))}
      </div>
      <div className="wm-hero">
        <div className="wm-copy">
          <span className="wm-greet" style={{ background: c.accent }} />
          <span className="wm-title" style={{ background: c.text }} />
          <span className="wm-title mid" style={{ background: c.text }} />
          <span className="wm-line" style={{ background: c.dim }} />
          <span className="wm-line short" style={{ background: c.dim }} />
          <div className="wm-btns">
            <span style={{ background: c.accent }} />
            <span style={{ borderColor: c.border }} />
            <span style={{ background: c.accent }} />
          </div>
        </div>
        <svg className="wm-dial" viewBox="0 0 70 70">
          {Array.from({ length: marks }, (_, index) => {
            const angle = ((135 + (270 * index) / (marks - 1)) * Math.PI) / 180;
            const x1 = 35 + 23 * Math.cos(angle);
            const y1 = 35 + 23 * Math.sin(angle);
            const x2 = 35 + 29 * Math.cos(angle);
            const y2 = 35 + 29 * Math.sin(angle);
            return (
              <line
                key={index}
                x1={x1}
                y1={y1}
                x2={x2}
                y2={y2}
                stroke={index < lit ? c.accent : c.border}
                strokeWidth="1.8"
                strokeLinecap="round"
              />
            );
          })}
        </svg>
      </div>
      <div className="wm-cols">
        {[0, 1, 2, 3].map((i) => (
          <span key={i}>
            <i style={{ borderColor: c.accent }} />
            <b style={{ background: c.text, opacity: 0.85 }} />
            <u style={{ background: c.dim }} />
            <u style={{ background: c.dim, width: '62%' }} />
          </span>
        ))}
      </div>
    </div>
  );
}

export default function ThemeGallery({ onClose }: { onClose: () => void }) {
  const { t, ar, settings, updateSettings, log, toast, applyThemeWithReveal } = useApp();
  const current = resolveTheme(settings.theme);
  const originalRef = useRef(current);
  const [selected, setSelected] = useState(current);

  // Restore the saved theme if the gallery closes without applying.
  useEffect(() => {
    return () => {
      applyTheme(originalRef.current);
    };
  }, []);

  const themes = THEME_ORDER.filter((name) => THEMES[name]);

  const choose = (name: string) => {
    setSelected(name);
    applyTheme(name);
  };

  const cancel = () => {
    applyTheme(originalRef.current);
    onClose();
  };

  const apply = () => {
    const original = originalRef.current;
    // WPF CloseThemeGallery restores the preview first, then ChangeTheme snapshots that old look and reveals the new one.
    applyTheme(original);
    originalRef.current = selected;
    updateSettings({ theme: selected }, true);
    applyThemeWithReveal(selected);
    log('INFO', `Theme changed to ${selected}.`);
    toast(t(`Theme applied: ${selected}`, `تم تطبيق المظهر: ${ARABIC_NAMES[selected] ?? selected}`), 'success');
    onClose();
  };

  const selectedName = ar ? ARABIC_NAMES[selected] ?? selected : selected;

  return (
    <Modal
      title={t('Appearance', 'المظهر')}
      subtitle={t('Choose the appearance that suits you to personalize Polar Uninstaller.', 'اختر المظهر الذي يناسبك لتخصيص واجهة البرنامج.')}
      icon="palette"
      size="xl"
      onClose={cancel}
      footer={
        <>
          <span className="theme-gallery-selected">
            <Icon name="palette" size={15} />
            <span>{t(`Selected: ${selectedName}`, `المحدد: ${selectedName}`)}</span>
          </span>
          <span className="grow" />
          <button className="btn btn-secondary" onClick={cancel}>{t('Cancel', 'إلغاء')}</button>
          <button className="btn btn-primary" onClick={apply}>
            <Icon name="check" size={16} />
            <span>{t('Apply Theme', 'تطبيق المظهر')}</span>
          </button>
        </>
      }
    >
      <div className="theme-gallery-meta">
        <span className="badge">{t(`${themes.length} themes available`, `${themes.length} مظهرًا متاحًا`)}</span>
        <span className="muted-note">{t('Click any theme to preview it live. Apply to keep it.', 'انقر على أي مظهر لمعاينته مباشرةً. اضغط تطبيق للاحتفاظ به.')}</span>
      </div>
      <div className="theme-grid" role="listbox" aria-label={t('Themes', 'المظاهر')}>
        {themes.map((name) => {
          const palette = THEMES[name];
          const active = selected === name;
          const accentText = palette.accentText ?? (previewColors(name, palette).light ? '#111111' : '#ffffff');
          return (
            <button
              key={name}
              type="button"
              role="option"
              aria-selected={active}
              className={`theme-card ${active ? 'active' : ''}`}
              onClick={() => choose(name)}
              title={`${name} · ${ARABIC_NAMES[name] ?? name}`}
            >
              <div
                className="theme-card-frame"
                style={{
                  background: palette.card,
                  borderColor: active ? palette.accent : palette.border,
                }}
              >
                <MiniPreview theme={name} palette={palette} />
                {active ? (
                  <span className="theme-card-check" style={{ background: palette.accent, color: accentText }}>
                    <Icon name="check" size={16} strokeWidth={2.4} />
                  </span>
                ) : null}
              </div>
              <div className="theme-card-labels">
                <div className="theme-card-names">
                  <strong style={{ color: active ? palette.accent : palette.text }}>{name}</strong>
                  <span style={{ color: palette.dim }}>{ARABIC_NAMES[name] ?? name}</span>
                </div>
                <span className="theme-card-dot" style={{ background: swatch(name, palette), borderColor: palette.border }} />
              </div>
            </button>
          );
        })}
      </div>
    </Modal>
  );
}
