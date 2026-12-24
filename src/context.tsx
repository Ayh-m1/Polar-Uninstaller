import { createContext, useContext } from 'react';
import type { AppInfo, AppSettings } from './types';

export type PageKey = 'home' | 'uninstall' | 'cleaner' | 'dashboard' | 'files' | 'whatsnew';
export type ModalName =
  | 'themes'
  | 'update'
  | 'support'
  | 'feedback'
  | 'quarantine'
  | 'shortcuts'
  | null;

export type Severity = 'INFO' | 'SUCCESS' | 'WARNING' | 'ERROR';

export interface AppContextValue {
  t: (en: string, ar: string) => string;
  ar: boolean;
  settings: AppSettings;
  updateSettings: (patch: Partial<AppSettings>, immediate?: boolean) => void;
  log: (severity: Severity, message: string) => void;
  navigate: (page: PageKey, options?: { filesReveal?: string; filesPath?: string; filesDuplicates?: boolean }) => void;
  openModal: (modal: ModalName) => void;
  toast: (message: string, kind?: 'success' | 'error' | 'info') => void;
  appInfo: AppInfo | null;
  refreshKey: number;
  /** Incremented when the opening intro closes so Home replays its entrance and counters. */
  replaySignal: number;
  /** Pages report operations that must not be interrupted by navigation or the periodic notice. */
  setOperationActive: (active: boolean) => void;
  /** Applies a theme with the WPF circular reveal from the appearance button. */
  applyThemeWithReveal: (name: string, originX?: number, originY?: number) => void;
  /** Turns effects on/off with the WPF confirmation burst, log entry and toast. */
  toggleEffects: () => void;
}

export const AppContext = createContext<AppContextValue | null>(null);

export function useApp(): AppContextValue {
  const value = useContext(AppContext);
  if (!value) throw new Error('AppContext is not available');
  return value;
}
