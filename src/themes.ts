export interface ThemePalette {
  background: string;
  glow: string;
  card: string;
  border: string;
  accent: string;
  text: string;
  dim: string;
  sidebar?: string;
  hover?: string;
  secondaryBackground?: string;
  secondaryAccent?: string;
  accentText?: string;
  hoverAccent?: string;
}

export const THEMES: Record<string, ThemePalette> = {
  Lamplight: {
    background: '#15100C', glow: '#5A3A17', card: '#231A13', border: '#6B5138', accent: '#F2B45C', text: '#F7ECDD', dim: '#C2AD95',
    sidebar: '#1B140F', hover: '#33261B', secondaryBackground: '#1B140F', secondaryAccent: '#D8923A', accentText: '#1D1206', hoverAccent: '#FFCB80',
  },
  'Obsidian Gold': {
    background: '#0B0B0A', glow: '#3A3113', card: '#161512', border: '#5C5030', accent: '#E3C15A', text: '#F6F2E6', dim: '#B9B2A0', accentText: '#171204',
  },
  Oasis: {
    background: '#0A1714', glow: '#1D4A3C', card: '#12251F', border: '#3C6353', accent: '#E0C58A', text: '#F0F5EC', dim: '#A9C0B4', accentText: '#17200F',
  },
  'Dawn Sand': {
    background: '#EFE3D6', glow: '#FFF6EC', card: '#FBF3EA', border: '#D3BBA6', accent: '#9A4326', text: '#35221A', dim: '#6C5447', accentText: '#FFFFFF',
  },
  'Midnight Champagne': {
    background: '#0A1626', glow: '#203A52', card: '#14263B', border: '#8C795D', accent: '#F0D7A7', text: '#F5F2EA', dim: '#B8C0CB',
    sidebar: '#0A1728', hover: '#1B3048', secondaryBackground: '#0D1B2D', secondaryAccent: '#D9B878',
  },
  Blue: {
    background: '#061125', glow: '#214D80', card: '#101F36', border: '#213C5A', accent: '#34C5F5', text: '#EAF4FF', dim: '#A4B9CE',
  },
  Black: {
    background: '#08090C', glow: '#31353C', card: '#171A20', border: '#3A404B', accent: '#B5D7E9', text: '#F4F7FA', dim: '#AAB3C1',
  },
  White: {
    background: '#EDF1F5', glow: '#FFFFFF', card: '#FFFFFF', border: '#CED7E1', accent: '#126CAC', text: '#172333', dim: '#566578', accentText: '#FFFFFF',
  },
  Beige: {
    background: '#E3D0B3', glow: '#F2E7D5', card: '#F7EDDE', border: '#B99B78', accent: '#79512F', text: '#302219', dim: '#65503E', accentText: '#FFFFFF',
  },
  Espresso: {
    background: '#100C0B', glow: '#604634', card: '#302018', border: '#765239', accent: '#DEA66E', text: '#F9EAD9', dim: '#C4A78D', accentText: '#1D1206',
  },
  'Rose Noir': {
    background: '#0C070D', glow: '#3B1429', card: '#1E101C', border: '#71304F', accent: '#E865A5', text: '#FFF0F7', dim: '#C6A3B5', accentText: '#1A0711',
  },
  'Pure Black': {
    background: '#030303', glow: '#111111', card: '#090909', border: '#909090', accent: '#F4F4F4', text: '#F4F4F4', dim: '#A3A3A3', accentText: '#050505',
  },
  Emerald: {
    background: '#071C18', glow: '#102D27', card: '#123D32', border: '#205447', accent: '#10B981', text: '#F0FFF8', dim: '#A0C9BA',
    sidebar: '#0A2420', secondaryBackground: '#102D27', accentText: '#071C18', hoverAccent: '#16D49A',
  },
  Purple: {
    background: '#100D1C', glow: '#1D142D', card: '#241637', border: '#493069', accent: '#A78BFA', text: '#F5F0FF', dim: '#BBA9D5',
    sidebar: '#191127', secondaryBackground: '#1D142D', accentText: '#100D1C', hoverAccent: '#BFA9FC',
  },
  Crimson: {
    background: '#190B10', glow: '#2B111A', card: '#38151F', border: '#63303E', accent: '#E8748A', text: '#FFF0F3', dim: '#D4A6B1',
    sidebar: '#240D15', secondaryBackground: '#2B111A', accentText: '#190B10', hoverAccent: '#F08FA2',
  },
  Teal: {
    background: '#07191D', glow: '#0C2B31', card: '#10343B', border: '#20565B', accent: '#24B8B0', text: '#EEFFFD', dim: '#9BCAC8',
    sidebar: '#0A2429', secondaryBackground: '#0C2B31', accentText: '#07191D', hoverAccent: '#35D5CC',
  },
};

export const THEME_NAMES = Object.keys(THEMES);
export const OPENING_THEME = 'Obsidian Gold';

export function resolveTheme(name: string | null | undefined): string {
  const trimmed = (name ?? '').trim();
  if (trimmed.toLowerCase() === 'polar navy') return 'Midnight Champagne';
  const found = THEME_NAMES.find((key) => key.toLowerCase() === trimmed.toLowerCase());
  return found ?? 'Midnight Champagne';
}

function hexToRgb(hex: string): [number, number, number] {
  const clean = hex.replace('#', '');
  const full = clean.length === 3 ? clean.split('').map((c) => c + c).join('') : clean;
  const num = parseInt(full, 16);
  return [(num >> 16) & 255, (num >> 8) & 255, num & 255];
}

export function hexRgb(hex: string): string {
  const [r, g, b] = hexToRgb(hex);
  return `${r}, ${g}, ${b}`;
}

export function isLightColor(hex: string): boolean {
  const [r, g, b] = hexToRgb(hex);
  return (0.299 * r + 0.587 * g + 0.114 * b) / 255 > 0.55;
}

function rgba(hex: string, alpha: number): string {
  const [r, g, b] = hexToRgb(hex);
  return `rgba(${r}, ${g}, ${b}, ${Math.max(0, Math.min(1, alpha)).toFixed(4)})`;
}

function mix(a: string, b: string, t: number): string {
  const [ar, ag, ab] = hexToRgb(a);
  const [br, bg, bb] = hexToRgb(b);
  const r = Math.round(ar + (br - ar) * t);
  const g = Math.round(ag + (bg - ag) * t);
  const bl = Math.round(ab + (bb - ab) * t);
  return `#${[r, g, bl].map((v) => Math.max(0, Math.min(255, v)).toString(16).padStart(2, '0')).join('')}`;
}

function luminance(hex: string): number {
  const f = (byte: number) => {
    const x = byte / 255;
    return x <= 0.04045 ? x / 12.92 : Math.pow((x + 0.055) / 1.055, 2.4);
  };
  const [r, g, b] = hexToRgb(hex);
  return 0.2126 * f(r) + 0.7152 * f(g) + 0.0722 * f(b);
}

function contrast(a: string, b: string): number {
  const x = luminance(a);
  const y = luminance(b);
  return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05);
}

/** WPF CalmThemeBrushes.Legible: mix towards text until the contrast target is met. */
function legible(candidate: string, surface: string, text: string, ratio: number): string {
  for (let i = 0; i <= 100; i += 1) {
    const color = mix(candidate, text, i / 100);
    if (contrast(color, surface) >= ratio) return color;
  }
  return text;
}

/** WPF CalmThemeBrushes.Fill: the strongest accent tint that stays readable over both foregrounds. */
function calmFill(background: string, foreground: string, secondary: string, accent: string): string {
  for (let i = 14; i >= 0; i -= 1) {
    const color = mix(background, accent, i / 100);
    if (contrast(color, foreground) >= 4.5 && contrast(color, secondary) >= 4.5) return color;
  }
  return background;
}

/** WPF ContrastText from MainWindow.xaml.cs. */
function wpfContrastText(accent: string): string {
  const [r, g, b] = hexToRgb(accent);
  return (0.299 * r + 0.587 * g + 0.114 * b) / 255 > 0.62 ? '#12181F' : '#FFFFFF';
}

const LIGHT_SCENE_THEMES = new Set(['White', 'Beige', 'Dawn Sand']);

export function isSceneLightTheme(name: string): boolean {
  return LIGHT_SCENE_THEMES.has(resolveTheme(name));
}

/** WPF MakeGlow: radius .42 with stops at 0, .35, 1. */
function makeGlow(color: string, alpha: number, at: string, rx = 0.42, ry = 0.42): string {
  const a = Math.max(0, Math.min(255, Math.round(alpha)));
  return `radial-gradient(ellipse ${rx * 100}% ${ry * 100}% at ${at}, ${rgba(color, a / 255)} 0%, ${rgba(color, Math.floor(a / 2) / 255)} 35%, ${rgba(color, 0)} 100%)`;
}

/** WPF MainWindow.Render + ChampagneLighting: the background lights of the window. */
function wpfBackgroundImage(name: string, p: ThemePalette, isNavy: boolean): { base: string; image: string } {
  let base = p.background;
  if (name === 'Black') base = '#050505';
  if (name === 'Beige') base = '#E5D1B4';
  if (isNavy) {
    return {
      base: p.background,
      image: `linear-gradient(180deg, ${p.background} 0%, ${p.secondaryBackground ?? p.background} 100%), ${makeGlow(p.accent, 24, '0% 0%')}, ${makeGlow(p.accent, 18, '100% 100%')}`,
    };
  }
  if (name === 'Pure Black') return { base, image: '#030303' };

  let top = p.accent;
  let bottom = p.accent;
  let aTop = 40;
  let aBottom = 40;
  if (name === 'Beige') {
    top = '#F4E8D7';
    bottom = '#C8A884';
    aTop = 44;
    aBottom = 34;
  } else if (name === 'Black') {
    top = '#FFFFFF';
    bottom = '#FFFFFF';
    aTop = 46;
    aBottom = 46;
  }
  if (name === 'Rose Noir') {
    return {
      base,
      image: `${makeGlow(p.accent, 88, '0% 0%')}, ${makeGlow(p.accent, 68, '100% 100%')}, ${base}`,
    };
  }
  if (name === 'Lamplight' || name === 'Obsidian Gold') {
    return {
      base,
      image: `${makeGlow(p.accent, 58, '50% -12%', 0.62, 0.75)}, ${base}`,
    };
  }
  return {
    base,
    image: `${makeGlow(top, aTop, '0% 0%')}, ${makeGlow(bottom, aBottom, '100% 100%')}, ${base}`,
  };
}

export function applyTheme(name: string): ThemePalette {
  const resolved = resolveTheme(name);
  const p = THEMES[resolved];
  const sidebar = p.sidebar ?? p.background;
  const hover = p.hover ?? p.card;
  const accentText = p.accentText ?? wpfContrastText(p.accent);
  const hoverAccent = p.hoverAccent ?? p.accent;
  const light = isLightColor(p.background);
  const isNavy = resolved === 'Midnight Champagne';
  const isPureBlack = resolved === 'Pure Black';
  const isBeige = resolved === 'Beige';
  const [ar, ag, ab] = hexToRgb(p.accent);
  const root = document.documentElement.style;

  root.setProperty('--bg', p.background);
  root.setProperty('--glow', p.glow);
  root.setProperty('--card', p.card);
  root.setProperty('--border', p.border);
  root.setProperty('--accent', p.accent);
  root.setProperty('--accent-rgb', `${ar}, ${ag}, ${ab}`);
  root.setProperty('--text', p.text);
  root.setProperty('--dim', p.dim);
  root.setProperty('--sidebar', sidebar);
  root.setProperty('--hover', hover);
  root.setProperty('--card2', p.secondaryBackground ?? p.background);
  root.setProperty('--accent2', p.secondaryAccent ?? p.accent);
  root.setProperty('--accent-text', accentText);
  root.setProperty('--accent-hover', hoverAccent);
  root.setProperty('--shadow', light ? 'rgba(35, 25, 15, 0.16)' : 'rgba(0, 0, 0, 0.45)');
  root.setProperty('--scene-light', LIGHT_SCENE_THEMES.has(resolved) ? '1' : '0');
  root.setProperty('--scene-accent-rgb', `${ar}, ${ag}, ${ab}`);

  // ----- WPF MainWindow.Render brushes -----
  const cardBrush = isNavy || isPureBlack ? p.card : rgba(p.card, 185 / 255);
  const homeBorder = rgba(p.border, 120 / 255);
  const chromeBorder = isPureBlack ? '#727272' : homeBorder;
  const chromeBg = isPureBlack ? p.card : cardBrush;
  const primary = isPureBlack ? '#111111' : p.accent;
  const primaryText = isPureBlack ? '#FFFFFF' : (p.accentText ?? wpfContrastText(p.accent));
  const secondary = p.secondaryBackground ?? p.background;
  let chromeHover = p.glow;
  if (isPureBlack) chromeHover = '#111111';
  else if (isBeige) chromeHover = rgba('#EBD7BC', 200 / 255);
  else if (isNavy) chromeHover = p.hover ?? p.card;
  let homeHover = cardBrush;
  if (isBeige) homeHover = rgba('#EBD6B9', 210 / 255);
  else if (isPureBlack) homeHover = '#111111';
  else if (isNavy) homeHover = p.hover ?? p.card;
  root.setProperty('--wpf-card', cardBrush);
  root.setProperty('--wpf-border', homeBorder);
  root.setProperty('--wpf-chrome-border', chromeBorder);
  root.setProperty('--wpf-chrome-bg', chromeBg);
  root.setProperty('--wpf-secondary', secondary);
  root.setProperty('--wpf-hover', chromeHover);
  root.setProperty('--wpf-home-hover', homeHover);
  root.setProperty('--wpf-primary', primary);
  root.setProperty('--wpf-primary-text', primaryText);
  root.setProperty('--wpf-accent', p.accent);
  root.setProperty('--wpf-text', p.text);
  root.setProperty('--wpf-dim', p.dim);
  root.setProperty('--wpf-card-solid', p.card);
  root.setProperty('--wpf-danger', isPureBlack ? '#111111' : '#B3261E');
  root.setProperty('--wpf-danger-text', '#FFFFFF');
  // WPF MainWindow.xaml.cs LogError / LogWarning brushes.
  root.setProperty('--wpf-log-error', isPureBlack ? '#FFFFFF' : light ? '#A22C2C' : '#FF8B88');
  root.setProperty('--wpf-log-warning', isPureBlack ? '#CECECE' : light ? '#956014' : '#F0C274');

  const bg = wpfBackgroundImage(resolved, p, isNavy);
  root.setProperty('--wpf-bg-base', bg.base);
  root.setProperty('--wpf-bg-image', bg.image);

  // ----- WPF CalmThemeBrushes.Apply -----
  const surface = p.card;
  const selected = isPureBlack ? '#151515' : isBeige ? '#F0DFCA' : resolved === 'Rose Noir' ? '#371527' : isNavy ? p.accent : p.card;
  const activeText = isNavy ? (p.sidebar ?? p.background) : p.text;
  const fill = calmFill(surface, p.text, p.dim, p.accent);
  const navBase = sidebar;
  const nav = calmFill(navBase, p.text, p.dim, p.accent);
  const selectedFill = calmFill(selected, activeText, activeText, p.accent);
  const hoverBorder = legible(mix(surface, p.accent, 0.5), fill, p.text, 3);
  const navHoverBorder = legible(mix(nav, p.accent, 0.5), nav, p.text, 3);
  const selectedHoverBorder = legible(p.accent, selectedFill, activeText, 3);
  const hoverIcon = legible(hoverAccent, nav, p.text, 3);
  const selectedHoverIcon = legible(hoverAccent, selectedFill, activeText, 3);
  const focus = legible(p.accent, p.background, p.text, 3);
  const primaryCandidate = primary;
  let bright = mix(primaryCandidate, '#FFFFFF', 0.08);
  if (contrast(bright, primaryText) < 4.5) bright = primaryCandidate;
  if (contrast(bright, primaryText) < 4.5) {
    for (let i = 1; i <= 100; i += 1) {
      bright = mix(primaryCandidate, p.background, i / 100);
      if (contrast(bright, primaryText) >= 4.5) break;
    }
  }
  const danger = '#B3261E';
  const dangerText = '#FFFFFF';
  let dangerHover = mix(danger, dangerText, 0.08);
  if (contrast(dangerHover, dangerText) < 4.5) dangerHover = danger;
  root.setProperty('--calm-hover-fill', fill);
  root.setProperty('--calm-hover-border', hoverBorder);
  root.setProperty('--calm-nav-hover-fill', nav);
  root.setProperty('--calm-nav-hover-border', navHoverBorder);
  root.setProperty('--calm-selected-hover-fill', selectedFill);
  root.setProperty('--calm-selected-hover-border', selectedHoverBorder);
  root.setProperty('--calm-hover-icon', hoverIcon);
  root.setProperty('--calm-selected-hover-icon', selectedHoverIcon);
  root.setProperty('--calm-focus', focus);
  root.setProperty('--calm-primary-hover-fill', bright);
  root.setProperty('--calm-primary-hover-border', legible(primaryText, bright, primaryText, 3));
  root.setProperty('--calm-danger-hover-fill', dangerHover);
  root.setProperty('--calm-danger-hover-border', legible(dangerText, dangerHover, dangerText, 3));

  const secondaryAccent = p.hoverAccent ?? p.secondaryAccent ?? p.glow;
  let lightAlpha = 51;
  const legibleHoverIcon = legible(hoverAccent, nav, p.text, 3);
  while (
    lightAlpha > 0 &&
    [p.accent, secondaryAccent].some((c) => {
      const mixed = mix(navBase, c, lightAlpha / 255);
      return contrast(p.dim, mixed) < 4.5 || contrast(p.text, mixed) < 4.5 || contrast(legibleHoverIcon, mixed) < 3;
    })
  ) {
    lightAlpha -= 1;
  }
  root.setProperty(
    '--calm-glow',
    `linear-gradient(90deg, ${rgba(p.accent, 0)} 0%, ${rgba(p.accent, lightAlpha / 255)} 35%, ${rgba(secondaryAccent, lightAlpha / 255)} 65%, ${rgba(secondaryAccent, 0)} 100%)`,
  );

  document.documentElement.dataset.mode = light ? 'light' : 'dark';
  document.documentElement.dataset.theme = resolved;
  return p;
}
