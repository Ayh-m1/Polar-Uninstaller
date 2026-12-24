import { useEffect, useState } from 'react';
import { api } from './api';
import type { Program, ProgramIconResult } from './types';

const iconCache = new Map<string, ProgramIconResult>();
const iconPending = new Map<string, Promise<ProgramIconResult>>();
const queue: (() => void)[] = [];
let active = 0;

function pump() {
  while (active < 4 && queue.length > 0) {
    active += 1;
    const run = queue.shift()!;
    run();
  }
}

function loadIcon(program: Program, key: string): Promise<ProgramIconResult> {
  const cached = iconCache.get(key);
  if (cached) return Promise.resolve(cached);
  const existing = iconPending.get(key);
  if (existing) return existing;
  const task = new Promise<ProgramIconResult>((resolve) => {
    queue.push(() => {
      api
        .getProgramIcon(program)
        .then((result) => {
          iconCache.set(key, result);
          resolve(result);
        })
        .catch(() => resolve({ dataUrl: null, tone: null }))
        .finally(() => {
          active -= 1;
          pump();
        });
    });
  }).finally(() => iconPending.delete(key));
  iconPending.set(key, task);
  pump();
  return task;
}

export function iconKey(program: Program): string {
  return `${program.id}|${program.iconPath}|${program.location}|${program.name}`;
}

export function useProgramIcon(program: Program): ProgramIconResult | undefined {
  const key = iconKey(program);
  const [state, setState] = useState<ProgramIconResult | undefined>(() => iconCache.get(key));
  useEffect(() => {
    let alive = true;
    const cached = iconCache.get(key);
    if (cached) {
      setState(cached);
      return;
    }
    setState(undefined);
    loadIcon(program, key).then((result) => {
      if (alive) setState(result);
    });
    return () => {
      alive = false;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key]);
  return state;
}

/** WPF `IconBadgeService.Letter`: the first text element, upper-cased. */
export function badgeLetter(name: string): string {
  const trimmed = (name || '').trim();
  if (!trimmed) return '?';
  const first = [...trimmed][0];
  return first.toUpperCase();
}

export function ProgramIcon({
  program,
  size = 60,
  className = '',
}: {
  program: Program;
  size?: number;
  className?: string;
}) {
  const result = useProgramIcon(program);
  if (result?.component) {
    // WPF ComponentIconPolicy: neutral chip glyph for runtimes/components
    // without a real vendor logo (ProgramIconView.CreateComponentGlyph).
    return (
      <span
        className={`program-icon fallback component ${className}`.trim()}
        style={{ width: size, height: size }}
        aria-hidden="true"
      >
        <svg viewBox="0 0 24 24" focusable="false">
          <rect
            x="7"
            y="7"
            width="10"
            height="10"
            rx="2.6"
            fill="var(--wpf-card-solid)"
            stroke="var(--wpf-accent)"
            strokeWidth="1.5"
          />
          <circle cx="12" cy="12" r="1.7" fill="var(--wpf-accent)" opacity="0.9" />
          {[9.1, 11.3, 13.5].map((offset) => (
            <g key={offset} fill="var(--wpf-accent)" opacity="0.7">
              <rect x={offset - 0.35} y="3.2" width="1.4" height="3.8" rx="0.6" />
              <rect x={offset - 0.35} y="17" width="1.4" height="3.8" rx="0.6" />
              <rect x="3.2" y={offset - 0.35} width="3.8" height="1.4" rx="0.6" />
              <rect x="17" y={offset - 0.35} width="3.8" height="1.4" rx="0.6" />
            </g>
          ))}
        </svg>
      </span>
    );
  }
  if (result?.dataUrl) {
    return (
      <span
        className={`program-icon has-image ${className}`.trim()}
        style={{ width: size, height: size }}
        aria-hidden="true"
      >
        <img src={result.dataUrl} alt="" draggable={false} />
      </span>
    );
  }
  return (
    <span
      className={`program-icon fallback ${className}`.trim()}
      style={{ width: size, height: size, fontSize: Math.max(12, Math.round(size * 0.32)) }}
      aria-hidden="true"
    >
      {badgeLetter(program.name)}
    </span>
  );
}

// ---------------------------------------------------------------------------
// Lazy program size measurement (WPF ApplicationSizeService)
// ---------------------------------------------------------------------------

const sizeCache = new Map<string, number | null>();

export function useProgramSizes(programs: Program[] | null) {
  const [overrides, setOverrides] = useState<Record<string, number | null>>({});

  useEffect(() => {
    if (!programs) return;
    let alive = true;
    const cached: Record<string, number | null> = {};
    for (const program of programs) {
      if (sizeCache.has(program.id)) cached[program.id] = sizeCache.get(program.id) ?? null;
    }
    if (Object.keys(cached).length > 0) {
      setOverrides((prev) => ({ ...prev, ...cached }));
    }
    const seenLocations = new Set<string>();
    const items: { id: string; location: string }[] = [];
    for (const program of programs) {
      if (program.sizeBytes !== null && program.sizeBytes !== undefined) continue;
      const location = (program.location || '').trim();
      if (!location || sizeCache.has(program.id)) continue;
      const key = location.toLowerCase();
      if (seenLocations.has(key)) continue;
      seenLocations.add(key);
      items.push({ id: program.id, location });
    }
    if (items.length === 0) return;
    (async () => {
      const chunkSize = 6;
      for (let index = 0; index < items.length && alive; index += chunkSize) {
        const chunk = items.slice(index, index + chunkSize);
        try {
          const results = await api.measureProgramSizes(chunk);
          const next: Record<string, number | null> = {};
          for (const result of results) {
            next[result.id] = result.bytes;
            if (result.bytes !== null) sizeCache.set(result.id, result.bytes);
          }
          if (alive) setOverrides((prev) => ({ ...prev, ...next }));
        } catch {
          // Measurement is best-effort; the card keeps its "-" fallback.
        }
      }
    })();
    return () => {
      alive = false;
    };
  }, [programs]);

  return overrides;
}
