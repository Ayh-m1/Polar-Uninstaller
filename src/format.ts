// Formatting mirrors WPF DisplayFormat: Latin (European) digits and Latin unit
// abbreviations are used in both languages, with up to two decimals ("#,##0.##").
const SIZE_UNITS = ['B', 'KB', 'MB', 'GB', 'TB'];

export function formatBytes(bytes: number | null | undefined, _ar = false): string {
  if (bytes === null || bytes === undefined || Number.isNaN(bytes)) return '—';
  if (bytes <= 0) return '0 B';
  let value = bytes;
  let index = 0;
  while (value >= 1024 && index < SIZE_UNITS.length - 1) {
    value /= 1024;
    index += 1;
  }
  const formatted = new Intl.NumberFormat('en-US', {
    maximumFractionDigits: index === 0 ? 0 : 2,
  }).format(value);
  return `${formatted} ${SIZE_UNITS[index]}`;
}

// WPF DisplayFormat.BinarySize (non-compact): bytes have no decimals, larger
// units always show one decimal ("29.1 GB"). Used by the WPF File Browser.
export function formatBinarySize(bytes: number | null | undefined): string {
  if (bytes === null || bytes === undefined || Number.isNaN(bytes)) return '-';
  const negative = bytes < 0;
  let value = Math.abs(bytes);
  let index = 0;
  while (value >= 1024 && index < SIZE_UNITS.length - 1) {
    value /= 1024;
    index += 1;
  }
  const formatted = new Intl.NumberFormat('en-US', {
    minimumFractionDigits: index === 0 ? 0 : 1,
    maximumFractionDigits: index === 0 ? 0 : 1,
  }).format(value);
  return `${negative ? '-' : ''}${formatted} ${SIZE_UNITS[index]}`;
}

export function formatNumber(value: number, _ar = false): string {
  return new Intl.NumberFormat('en-US').format(value);
}

export function formatDate(iso: string | null | undefined, _ar = false): string {
  if (!iso) return '—';
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return iso;
  try {
    return new Intl.DateTimeFormat('en-US', {
      year: 'numeric',
      month: 'short',
      day: 'numeric',
      hour: '2-digit',
      minute: '2-digit',
    }).format(date);
  } catch {
    return date.toLocaleString();
  }
}

export function formatShortDate(iso: string | null | undefined, _ar = false): string {
  if (!iso) return '—';
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return iso;
  try {
    return new Intl.DateTimeFormat('en-US', {
      year: 'numeric',
      month: 'short',
      day: 'numeric',
    }).format(date);
  } catch {
    return date.toLocaleDateString();
  }
}

export function formatModified(millis: number | null | undefined, _ar = false): string {
  if (!millis) return '-';
  const date = new Date(millis);
  if (Number.isNaN(date.getTime())) return '-';
  try {
    // Mirrors WPF's general ("g") en-US format: 12/18/2026 2:38 PM.
    const hour = date.getHours();
    const hour12 = hour % 12 || 12;
    const minute = String(date.getMinutes()).padStart(2, '0');
    const suffix = hour < 12 ? 'AM' : 'PM';
    return `${date.getMonth() + 1}/${date.getDate()}/${date.getFullYear()} ${hour12}:${minute} ${suffix}`;
  } catch {
    return date.toLocaleString();
  }
}

export function formatDuration(ms: number, _ar = false): string {
  if (ms < 1000) return `${Math.round(ms)} ms`;
  const seconds = ms / 1000;
  if (seconds < 60) {
    return `${new Intl.NumberFormat('en-US', { maximumFractionDigits: 1 }).format(seconds)} s`;
  }
  const minutes = Math.floor(seconds / 60);
  const rest = Math.round(seconds % 60);
  return `${minutes} m ${rest} s`;
}

export function baseName(path: string): string {
  const trimmed = path.replace(/[\\/]+$/, '');
  const index = Math.max(trimmed.lastIndexOf('\\'), trimmed.lastIndexOf('/'));
  return index >= 0 ? trimmed.slice(index + 1) : trimmed;
}

export function parentPath(path: string): string | null {
  const trimmed = path.replace(/[\\/]+$/, '');
  const index = Math.max(trimmed.lastIndexOf('\\'), trimmed.lastIndexOf('/'));
  if (index < 0) return null;
  const parent = trimmed.slice(0, index);
  if (parent.length === 2 && parent.endsWith(':')) return parent + '\\';
  return parent;
}

export function letterColor(seed: string): string {
  let hash = 0;
  for (let i = 0; i < seed.length; i += 1) hash = (hash * 31 + seed.charCodeAt(i)) >>> 0;
  const hue = hash % 360;
  return `hsl(${hue} 55% 46%)`;
}

export function initials(name: string): string {
  const words = name
    .replace(/[^\p{L}\p{N}\s]/gu, ' ')
    .split(/\s+/)
    .filter(Boolean);
  if (words.length === 0) return '?';
  if (words.length === 1) return words[0].slice(0, 2).toUpperCase();
  return (words[0][0] + words[1][0]).toUpperCase();
}

export function isLightHex(hex: string): boolean {
  const clean = hex.replace('#', '');
  const num = parseInt(clean.length === 3 ? clean.split('').map((c) => c + c).join('') : clean, 16);
  const r = (num >> 16) & 255;
  const g = (num >> 8) & 255;
  const b = num & 255;
  return (0.299 * r + 0.587 * g + 0.114 * b) / 255 > 0.55;
}
