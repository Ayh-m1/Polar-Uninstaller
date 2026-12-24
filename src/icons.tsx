import type { CSSProperties, ReactNode } from 'react';

export type IconName =
  | 'home'
  | 'trash'
  | 'sparkles'
  | 'chart'
  | 'folder'
  | 'star'
  | 'palette'
  | 'globe'
  | 'wand'
  | 'download'
  | 'heart'
  | 'message'
  | 'collapse'
  | 'expand'
  | 'search'
  | 'close'
  | 'check'
  | 'chevronRight'
  | 'chevronDown'
  | 'chevronUp'
  | 'arrowRight'
  | 'arrowLeft'
  | 'arrowUp'
  | 'refresh'
  | 'play'
  | 'recycle'
  | 'shield'
  | 'info'
  | 'warning'
  | 'copy'
  | 'external'
  | 'plus'
  | 'minus'
  | 'grid'
  | 'list'
  | 'clock'
  | 'drive'
  | 'database'
  | 'file'
  | 'sort'
  | 'moon'
  | 'sun'
  | 'lock'
  | 'restore'
  | 'folderOpen'
  | 'starFilled'
  | 'filter'
  | 'eye'
  | 'eyeOff'
  | 'monitor'
  | 'gauge'
  | 'eraser'
  | 'cpu'
  | 'document'
  | 'coffee'
  | 'log'
  | 'edit'
  | 'rotate'
  | 'spark'
  | 'discord'
  | 'navHome'
  | 'navUninstall'
  | 'navCleaner'
  | 'navDashboard'
  | 'navFiles'
  | 'navWhatsNew'
  | 'icoUserTemp'
  | 'icoSystemTemp'
  | 'icoPrefetch'
  | 'icoRecycleBin'
  | 'icoBrokenShortcuts'
  | 'icoRamCache'
  | 'icoSupport'
  | 'icoReport'
  | 'wrench'
  | 'trendUp'
  | 'more'
  | 'columns';

const paths: Record<IconName, ReactNode> = {
  home: <><path d="M3 10.5 12 3l9 7.5" /><path d="M5 9.5V21h14V9.5" /><path d="M9.5 21v-6h5v6" /></>,
  trash: <><path d="M4 7h16" /><path d="M9 7V4h6v3" /><path d="M6.5 7 7.5 21h9l1-14" /><path d="M10 11v6M14 11v6" /></>,
  sparkles: <><path d="m12 3 1.7 4.8L18.5 9.5l-4.8 1.7L12 16l-1.7-4.8L5.5 9.5l4.8-1.7Z" /><path d="m18.5 15 .8 2.2 2.2.8-2.2.8-.8 2.2-.8-2.2-2.2-.8 2.2-.8Z" /><path d="m5 15 .7 1.8L7.5 17.5l-1.8.7L5 20l-.7-1.8L2.5 17.5l1.8-.7Z" /></>,
  chart: <><path d="M4 20V10M10 20V4M16 20v-7M22 20H2" /></>,
  folder: <><path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Z" /></>,
  folderOpen: <><path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v1H7a2 2 0 0 0-1.9 1.4L3 19Z" /><path d="M5.2 11.4A2 2 0 0 1 7 10h14l-2.2 8.6A2 2 0 0 1 16.9 20H3Z" /></>,
  star: <path d="m12 3 2.7 5.7 6.3.9-4.6 4.4 1.1 6.2L12 17.3l-5.5 2.9 1.1-6.2L3 9.6l6.3-.9Z" />,
  starFilled: <path d="m12 3 2.7 5.7 6.3.9-4.6 4.4 1.1 6.2L12 17.3l-5.5 2.9 1.1-6.2L3 9.6l6.3-.9Z" fill="currentColor" />,
  palette: <><path d="M12 3a9 9 0 1 0 0 18c1.2 0 2-.8 2-1.8 0-.6-.2-1-.5-1.4-.3-.4-.5-.8-.5-1.3 0-1 .8-1.8 1.8-1.8H17a4 4 0 0 0 4-4c0-4.2-4-7.7-9-7.7Z" /><circle cx="7.5" cy="11" r="1" fill="currentColor" /><circle cx="10.5" cy="7.5" r="1" fill="currentColor" /><circle cx="15" cy="7.5" r="1" fill="currentColor" /><circle cx="17.5" cy="11" r="1" fill="currentColor" /></>,
  globe: <><circle cx="12" cy="12" r="9" /><path d="M3 12h18M12 3c2.5 2.6 3.8 5.6 3.8 9s-1.3 6.4-3.8 9c-2.5-2.6-3.8-5.6-3.8-9S9.5 5.6 12 3Z" /></>,
  wand: <><path d="m4 20 11-11" /><path d="m14 4 1 2.5L17.5 8 15 9.5 14 12l-1-2.5L10.5 8 13 6.5Z" /><path d="m19 13 .7 1.8 1.8.7-1.8.7L19 18l-.7-1.8-1.8-.7 1.8-.7Z" /><path d="m6 4 .7 1.8L8.5 6.5 6.7 7.2 6 9l-.7-1.8L3.5 6.5l1.8-.7Z" /></>,
  download: <><path d="M12 3v12" /><path d="m7 11 5 5 5-5" /><path d="M4 20h16" /></>,
  heart: <path d="M12 20s-7.5-4.6-7.5-10.2A4.3 4.3 0 0 1 12 7a4.3 4.3 0 0 1 7.5 2.8C19.5 15.4 12 20 12 20Z" />,
  message: <><path d="M4 5h16v11H9l-5 4Z" /><path d="M8 9h8M8 12.5h5" /></>,
  collapse: <><path d="M4 5h16v14H4Z" /><path d="M9 5v14" /><path d="m15 9-3 3 3 3" /></>,
  expand: <><path d="M4 5h16v14H4Z" /><path d="M9 5v14" /><path d="m12 9 3 3-3 3" /></>,
  search: <><circle cx="11" cy="11" r="7" /><path d="m20 20-4-4" /></>,
  close: <path d="M6 6l12 12M18 6 6 18" />,
  check: <path d="m5 12.5 4.5 4.5L19 7" />,
  chevronRight: <path d="m9 5 7 7-7 7" />,
  chevronDown: <path d="m5 9 7 7 7-7" />,
  chevronUp: <path d="m5 15 7-7 7 7" />,
  arrowRight: <><path d="M4 12h16" /><path d="m14 6 6 6-6 6" /></>,
  arrowLeft: <><path d="M20 12H4" /><path d="m10 6-6 6 6 6" /></>,
  arrowUp: <><path d="M12 20V4" /><path d="m6 10 6-6 6 6" /></>,
  refresh: <><path d="M20 11a8 8 0 0 0-14.5-4.2L4 8.5" /><path d="M4 4v4.5h4.5" /><path d="M4 13a8 8 0 0 0 14.5 4.2L20 15.5" /><path d="M20 20v-4.5h-4.5" /></>,
  play: <path d="M7 4.5v15l12-7.5Z" />,
  recycle: <><path d="m7 7 2-3h6l2 3" /><path d="M5 7h14" /><path d="M6.5 7 7.5 20h9l1-13" /><path d="m10 11 2-2 2 2M12 9v5" /></>,
  shield: <><path d="M12 3 5 6v5c0 4.6 2.9 8.3 7 10 4.1-1.7 7-5.4 7-10V6Z" /><path d="m9 12 2 2 4-4" /></>,
  info: <><circle cx="12" cy="12" r="9" /><path d="M12 11v5M12 7.5v.5" /></>,
  warning: <><path d="M12 3 2.5 20h19Z" /><path d="M12 9v5M12 17v.5" /></>,
  copy: <><rect x="8" y="8" width="12" height="12" rx="2" /><path d="M16 8V6a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h2" /></>,
  external: <><path d="M14 4h6v6" /><path d="M20 4 10 14" /><path d="M18 13v5a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h5" /></>,
  plus: <path d="M12 5v14M5 12h14" />,
  minus: <path d="M5 12h14" />,
  grid: <><rect x="4" y="4" width="7" height="7" rx="1.5" /><rect x="13" y="4" width="7" height="7" rx="1.5" /><rect x="4" y="13" width="7" height="7" rx="1.5" /><rect x="13" y="13" width="7" height="7" rx="1.5" /></>,
  list: <><path d="M8 6h12M8 12h12M8 18h12" /><circle cx="4" cy="6" r="1" fill="currentColor" /><circle cx="4" cy="12" r="1" fill="currentColor" /><circle cx="4" cy="18" r="1" fill="currentColor" /></>,
  clock: <><circle cx="12" cy="12" r="9" /><path d="M12 7v5l3.5 2" /></>,
  drive: <><rect x="3" y="5" width="18" height="14" rx="2" /><path d="M3 14h18" /><circle cx="7" cy="16.5" r=".8" fill="currentColor" /><circle cx="10" cy="16.5" r=".8" fill="currentColor" /></>,
  database: <><ellipse cx="12" cy="5.5" rx="8" ry="3" /><path d="M4 5.5v6c0 1.7 3.6 3 8 3s8-1.3 8-3v-6" /><path d="M4 11.5v6c0 1.7 3.6 3 8 3s8-1.3 8-3v-6" /></>,
  file: <><path d="M6 3h8l4 4v14H6Z" /><path d="M14 3v4h4" /></>,
  sort: <><path d="M8 5v14M5 8l3-3 3 3" /><path d="M16 19V5M13 16l3 3 3-3" /></>,
  moon: <path d="M20 14.5A8.5 8.5 0 0 1 9.5 4a8.5 8.5 0 1 0 10.5 10.5Z" />,
  sun: <><circle cx="12" cy="12" r="4" /><path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4" /></>,
  lock: <><rect x="5" y="10" width="14" height="11" rx="2" /><path d="M8 10V7a4 4 0 0 1 8 0v3" /></>,
  restore: <><path d="M4 12a8 8 0 1 0 2.3-5.6L4 8.5" /><path d="M4 4v4.5h4.5" /></>,
  filter: <path d="M3 5h18l-7 8v6l-4 2v-8Z" />,
  eye: <><path d="M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12Z" /><circle cx="12" cy="12" r="3" /></>,
  eyeOff: <><path d="M3 3l18 18" /><path d="M10.6 5.2A9.8 9.8 0 0 1 12 5c6.4 0 10 7 10 7a17 17 0 0 1-3.2 4.1M6.5 6.8A16.7 16.7 0 0 0 2 12s3.6 7 10 7c1.6 0 3-.4 4.3-1" /><path d="M9.9 9.9a3 3 0 0 0 4.2 4.2" /></>,
  monitor: <><rect x="3" y="4" width="18" height="12" rx="2" /><path d="M8 20h8M12 16v4" /></>,
  gauge: <><path d="M4 17a8.5 8.5 0 1 1 16 0" /><path d="m12 14 4-4" /><circle cx="12" cy="15" r="1.3" fill="currentColor" /></>,
  eraser: <><path d="m4 16 8-11 7 6-7 9H8Z" /><path d="m9 12 6 5" /></>,
  cpu: <><rect x="6" y="6" width="12" height="12" rx="2" /><rect x="9.5" y="9.5" width="5" height="5" rx="1" /><path d="M9 2v4M15 2v4M9 18v4M15 18v4M2 9h4M2 15h4M18 9h4M18 15h4" /></>,
  document: <><path d="M6 3h8l4 4v14H6Z" /><path d="M14 3v4h4M9 12h6M9 16h6" /></>,
  coffee: <><path d="M4 8h13v7a4 4 0 0 1-4 4H8a4 4 0 0 1-4-4Z" /><path d="M17 9h2a2.5 2.5 0 0 1 0 5h-2" /><path d="M8 3v2M12 3v2" /></>,
  log: <><path d="M5 4h14v16H5Z" /><path d="M8 8h8M8 12h8M8 16h5" /></>,
  edit: <><path d="M4 20h4L19 9l-4-4L4 16Z" /><path d="m13.5 6.5 4 4" /></>,
  rotate: <><path d="M20 12a8 8 0 1 1-2.3-5.6" /><path d="M20 4v5h-5" /></>,
  spark: <path d="M12 3 14.2 9.8 21 12 14.2 14.2 12 21 9.8 14.2 3 12 9.8 9.8Z" />,
  discord: <><path d="M7.5 7.5c3-.9 6-.9 9 0 1.9 2.6 2.5 5.6 2 8.7-1.4 1.1-2.8 1.6-4.2 1.8l-.9-1.5M7.5 7.5c-1.9 2.6-2.5 5.6-2 8.7 1.4 1.1 2.8 1.6 4.2 1.8l.9-1.5" /><circle cx="9.2" cy="12.6" r="1.1" fill="currentColor" /><circle cx="14.8" cy="12.6" r="1.1" fill="currentColor" /></>,
  // WPF SidebarIcons.cs vector paths (24x24 outline, 1.6 stroke).
  navHome: <path d="M3 9 L12 2 L21 9 L21 21 L15 21 L15 12 L9 12 L9 21 L3 21 Z" />,
  navUninstall: <path d="M3 6 H21 M19 6 V20 A2 2 0 0 1 17 22 H7 A2 2 0 0 1 5 20 V6 M8 6 V4 A2 2 0 0 1 10 2 H14 A2 2 0 0 1 16 4 V6 M10 11 V17 M14 11 V17" />,
  navCleaner: <path d="M9.06 11.9 L17.13 3.84 A2.85 2.85 0 1 1 21.16 7.87 L13.1 15.95 M7.07 14.94 C5.41 14.94 4.07 16.29 4.07 17.96 C4.07 19.29 1.57 19.48 2.07 19.98 C3.15 21.08 4.56 22 6.07 22 C8.27 22 10.07 20.2 10.07 17.96 A3.01 3.01 0 0 0 7.07 14.94 Z" />,
  navDashboard: <path d="M12 16 V21 M16 14 V21 M20 10 V21 M22 3 L13.5 11.5 L9.5 7.5 L2 15 M4 18 V21 M8 14 V21" />,
  navFiles: <path d="M6 14 L7.5 11.1 A2 2 0 0 1 9.24 10 H20 A2 2 0 0 1 21.94 12.5 L20.4 18.5 A2 2 0 0 1 18.45 20 H4 A2 2 0 0 1 2 18 V5 A2 2 0 0 1 4 3 H7.9 A2 2 0 0 1 9.59 3.9 L10.4 5.1 A2 2 0 0 0 12.07 6 H18 A2 2 0 0 1 20 8 V10" />,
  navWhatsNew: <path d="M12 3 L14.2 9.8 L21 12 L14.2 14.2 L12 21 L9.8 14.2 L3 12 L9.8 9.8 Z M19 3 L19.7 5.3 L22 6 L19.7 6.7 L19 9 L18.3 6.7 L16 6 L18.3 5.3 Z M5 16 L5.5 17.5 L7 18 L5.5 18.5 L5 20 L4.5 18.5 L3 18 L4.5 17.5 Z" />,
  icoUserTemp: <path d="M4 21 V19 A5 5 0 0 1 9 14 H15 A5 5 0 0 1 20 19 V21 M12 3 A4 4 0 1 1 12 11 A4 4 0 1 1 12 3 Z" />,
  icoSystemTemp: <path d="M4 4 H20 A2 2 0 0 1 22 6 V15 A2 2 0 0 1 20 17 H4 A2 2 0 0 1 2 15 V6 A2 2 0 0 1 4 4 Z M8 21 H16 M12 17 V21" />,
  icoPrefetch: <path d="M13 2 L4 14 H11 L10 22 L20 9 H13 Z" />,
  icoRecycleBin: <path d="M3 6 H21 M5 6 L6.5 21 H17.5 L19 6 M9 6 V3 H15 V6" />,
  icoBrokenShortcuts: <path d="M9 17 H7 A5 5 0 0 1 7 7 H9 M15 7 H17 A5 5 0 0 1 17 17 H15 M10 3 L10.5 5 M14 21 L13.5 19" />,
  icoRamCache: <path d="M6 6 H18 V18 H6 Z M10 10 H14 V14 H10 Z M9 2 V6 M15 2 V6 M9 18 V22 M15 18 V22 M2 9 H6 M2 15 H6 M18 9 H22 M18 15 H22" />,
  icoSupport: <path d="M7 10 V22 M15 5.88 L14 10 H19.83 A2 2 0 0 1 21.75 12.56 L19.42 20.56 A2 2 0 0 1 17.5 22 H4 A2 2 0 0 1 2 20 V12 A2 2 0 0 1 4 10 H6.76 A2 2 0 0 0 8.55 8.89 L12 2 A3.13 3.13 0 0 1 15 5.88 Z" />,
  icoReport: <path d="M12 2 A10 10 0 1 1 12 22 A10 10 0 1 1 12 2 Z M12 7 V13 M12 16.6 V16.8" />,
  wrench: <path d="M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76Z" />,
  trendUp: <><path d="m22 7-8.5 8.5-5-5L2 17" /><path d="M16 7h6v6" /></>,
  more: <><circle cx="5" cy="12" r="1.3" fill="currentColor" stroke="none" /><circle cx="12" cy="12" r="1.3" fill="currentColor" stroke="none" /><circle cx="19" cy="12" r="1.3" fill="currentColor" stroke="none" /></>,
  columns: <><rect x="3" y="4" width="18" height="16" rx="2" /><path d="M9 4v16M15 4v16" /></>,
};

export const POLAR_MARK_FIGURES = [
  'M70.85 99.78 C75.16 98.66 78.94 96.84 82.08 94.38 C87.67 89.99 90.71 83.85 91.35 75.64 C91.39 75.06 91.42 68.38 91.43 59.03 C91.43 42.03 91.42 42.55 91.86 40.89 C92.56 38.27 94.48 36.52 98.49 34.89 C99.08 34.65 99.33 34.51 99.4 34.37 C99.52 34.13 99.49 33.32 99.35 33.18 C99.25 33.08 74.89 32.99 73.91 33.09 C73.25 33.16 73.08 33.32 73.14 33.81 C73.19 34.27 73.35 34.39 74.5 34.87 C79.14 36.79 80.8 38.72 81.22 42.72 C81.37 44.08 81.4 79.1 81.26 81.15 C80.72 89.12 77.78 93.58 71.54 95.92 C65.02 98.36 58.07 96.32 54.53 90.92 C52.39 87.65 51.32 83.87 50.8 77.77 C50.68 76.28 50.54 63.0 50.65 62.57 C50.73 62.26 50.95 62.27 51.81 62.64 C55.01 64.0 58.64 64.29 62.61 63.5 C64.31 63.15 64.44 63.08 64.44 62.51 C64.44 61.93 64.37 61.86 63.52 61.68 C58.36 60.54 55.47 58.59 50.94 53.22 C48.3 50.1 46.37 48.46 43.6 47.01 C41.4 45.85 38.69 45.15 38.33 45.64 C38.2 45.82 38.23 74.8 38.37 76.69 C39.21 88.73 44.92 96.6 54.93 99.53 C56.89 100.1 56.33 100.07 63.46 100.05 L69.9 100.03 L70.85 99.78 Z',
  'M30.23 80.3 C30.4 80.08 30.4 79.54 30.22 79.33 C30.17 79.27 29.62 79.0 28.99 78.74 C24.09 76.68 22.42 74.83 21.74 70.71 C21.58 69.73 21.57 69.5 21.55 59.64 C21.53 53.08 21.55 49.53 21.6 49.43 C21.76 49.12 23.94 47.67 25.19 47.04 C26.19 46.53 28.0 46.04 29.27 45.92 C30.09 45.85 30.09 45.85 33.67 44.68 C35.59 44.06 39.91 42.94 43.68 42.09 C50.12 40.63 53.91 39.25 57.26 37.16 C62.07 34.14 64.69 30.17 65.57 24.52 C65.77 23.23 65.77 18.31 65.56 16.99 C64.18 8.01 59.02 2.56 49.88 0.42 L48.64 0.13 L34.41 0.07 C11.34 -0.04 0.83 0.0 0.69 0.19 C0.55 0.37 0.59 0.82 0.75 0.98 C0.81 1.03 1.34 1.27 1.94 1.51 C6.42 3.32 8.24 5.36 8.76 9.14 C8.91 10.2 8.95 68.05 8.8 69.63 C8.37 74.36 6.51 76.68 1.53 78.71 C0.95 78.94 0.78 79.05 0.68 79.23 C0.54 79.52 0.58 80.28 0.75 80.4 C0.84 80.46 4.97 80.49 15.47 80.49 L30.08 80.49 L30.23 80.3 Z',
  'M21.66 42.35 C21.54 42.18 21.53 40.71 21.53 24.28 C21.54 6.59 21.55 5.69 21.77 5.47 C22.13 5.1 28.04 4.12 33.28 3.55 C34.77 3.39 39.11 3.42 40.22 3.59 C47.11 4.67 51.76 9.81 52.56 17.21 C53.04 21.6 50.85 26.26 46.82 29.42 C44.59 31.17 42.84 32.1 37.59 34.34 C32.28 36.61 29.45 38.1 26.66 40.09 C25.37 41.01 22.74 42.37 22.04 42.49 C21.83 42.52 21.76 42.5 21.66 42.35 Z',
];

export function Icon({ name, size = 20, strokeWidth = 1.7, style, className }: {
  name: IconName;
  size?: number;
  strokeWidth?: number;
  style?: CSSProperties;
  className?: string;
}) {
  return (
    <svg
      width={size}
      height={size}
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={strokeWidth}
      strokeLinecap="round"
      strokeLinejoin="round"
      style={style}
      className={className}
      aria-hidden="true"
    >
      {paths[name]}
    </svg>
  );
}

export function PolarLogo({ size = 30 }: { size?: number }) {
  return (
    <img
      src="/polar-icon.png"
      width={size}
      height={size}
      alt=""
      aria-hidden="true"
      style={{ borderRadius: Math.round(size * 0.22), display: 'block', flexShrink: 0 }}
    />
  );
}

export function PolarMark({ size = 30, stroke = 2 }: { size?: number; stroke?: number }) {
  return (
    <svg width={size} height={size} viewBox="0 0 100 100" aria-hidden="true">
      {POLAR_MARK_FIGURES.map((d) => (
        <path key={d.slice(0, 12)} d={d} fill="none" stroke="currentColor" strokeWidth={stroke} strokeLinejoin="round" />
      ))}
    </svg>
  );
}
