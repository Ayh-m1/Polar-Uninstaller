import { POLAR_MARK_FIGURES } from './icons';

/** WPF Motion cubic ease-out and cubic ease-in-out. */
export const EASE_OUT = 'cubic-bezier(0.33, 1, 0.68, 1)';
export const EASE_IN_OUT = 'cubic-bezier(0.65, 0, 0.35, 1)';
export const EASE_SINE_IN_OUT = 'cubic-bezier(0.37, 0, 0.63, 1)';

/**
 * WPF BackEase (Amplitude .7) with EasingMode EaseOut, exactly as PresentationCore computes it:
 * EaseOut(t) = 1 - EaseInCore(1 - t), EaseInCore(t) = t^3 - t * amplitude * sin(pi * t).
 */
export function backOut(t: number, amplitude = 0.7): number {
  const u = 1 - t;
  return 1 - (u * u * u - u * amplitude * Math.sin(Math.PI * u));
}

/** CSS linear() easing sampled from WPF BackEase EaseOut (used by the contact glyph pop). */
export const EASE_BACK_OUT = `linear(${Array.from({ length: 17 }, (_, index) => backOut(index / 16).toFixed(4)).join(', ')})`;

/** WPF PolarMark.Figures lengths (PolarMark.cs). */
export const MARK_LENGTHS = [349.7, 287.8, 118.0];
export const MARK_FIGURES = POLAR_MARK_FIGURES.map((d, index) => ({ d, len: MARK_LENGTHS[index] ?? 100 }));

export function effectsAllowed(): boolean {
  return document.querySelector('.app-shell')?.getAttribute('data-effects') !== 'off';
}

/** WPF Motion.Enter: fade in while rising into place. */
export function playEnter(el: Element | null | undefined, rise = 18, delay = 0, duration = 340) {
  if (!el || !effectsAllowed()) return;
  el.animate(
    [
      { opacity: 0, transform: `translateY(${rise}px)` },
      { opacity: 1, transform: 'translateY(0px)' },
    ],
    { duration, delay, easing: EASE_OUT, fill: 'backwards' },
  );
}

/** WPF Motion.Appear: simple fade in. */
export function playAppear(el: Element | null | undefined, delay = 0, duration = 220) {
  if (!el || !effectsAllowed()) return;
  el.animate([{ opacity: 0 }, { opacity: 1 }], { duration, delay, easing: EASE_OUT, fill: 'backwards' });
}

/** WPF Motion.Pop: BackEase amplitude .7, EaseOut, 420 ms (scale .5 -> overshoot -> 1). */
export function playPop(el: Element | null | undefined, duration = 420) {
  if (!el || !effectsAllowed()) return;
  const steps = 28;
  const frames = Array.from({ length: steps + 1 }, (_, index) => {
    const t = index / steps;
    return { offset: t, transform: `scale(${(0.5 + 0.5 * backOut(t)).toFixed(4)})` };
  });
  el.animate(frames, { duration, easing: 'linear' });
}

/** WPF Motion.Count: 30 ms ticks, cubic ease-out, always lands on the exact target. */
export function countUp(from: number, to: number, duration: number, show: (value: number) => void): () => void {
  if (!effectsAllowed()) {
    show(to);
    return () => undefined;
  }
  const started = performance.now();
  show(from);
  const timer = window.setInterval(() => {
    const progress = Math.min(1, (performance.now() - started) / duration);
    if (progress >= 1) {
      window.clearInterval(timer);
      show(to);
      return;
    }
    show(from + (to - from) * (1 - Math.pow(1 - progress, 3)));
  }, 30);
  return () => window.clearInterval(timer);
}

/** WPF Decor.Burst: 46 sparks thrown out from the middle of an element, once. */
export function burstFromElement(source: Element | null | undefined, force = false) {
  if (!source || (!force && !effectsAllowed())) return;
  const rect = source.getBoundingClientRect();
  if (rect.width === 0 && rect.height === 0) return;
  burstAt(rect.left + rect.width / 2, rect.top + rect.height / 2, force);
}

export function burstAt(x: number, y: number, force = false) {
  if (!force && !effectsAllowed()) return;
  const layer = document.createElement('div');
  layer.className = 'fx-burst-layer';
  layer.setAttribute('aria-hidden', 'true');
  layer.style.cssText = 'position:fixed;inset:0;z-index:120;pointer-events:none;overflow:hidden;direction:ltr;';
  const accent = getComputedStyle(document.documentElement).getPropertyValue('--wpf-accent').trim() || '#E3C15A';
  const text = getComputedStyle(document.documentElement).getPropertyValue('--wpf-text').trim() || '#ffffff';
  for (let index = 0; index < 46; index += 1) {
    const angle = Math.random() * Math.PI * 2;
    const distance = 70 + Math.random() * 210;
    const size = 3 + Math.random() * 5;
    const life = 700 + Math.random() * 600;
    const spark = document.createElement('span');
    spark.style.cssText = `position:absolute;left:${x}px;top:${y}px;width:${size}px;height:${size}px;border-radius:50%;background:${index % 3 === 0 ? text : accent};display:block;`;
    layer.appendChild(spark);
    const dx = Math.cos(angle) * distance;
    const dy = Math.sin(angle) * distance + 60;
    // WPF: X/Y use CubicEase EaseOut, opacity fades 1 -> 0 linearly over the same life.
    spark.animate([{ transform: 'translate(0px, 0px)' }, { transform: `translate(${dx}px, ${dy}px)` }], {
      duration: life,
      easing: EASE_OUT,
    });
    spark.animate([{ opacity: 1 }, { opacity: 0 }], { duration: life, easing: 'linear' });
  }
  document.body.appendChild(layer);
  window.setTimeout(() => layer.remove(), 1500);
}

function syncSnapshot(live: Element, copy: Element): void {
  if (live instanceof HTMLElement && copy instanceof HTMLElement) {
    if (live.scrollTop || live.scrollLeft) {
      copy.scrollTop = live.scrollTop;
      copy.scrollLeft = live.scrollLeft;
    }
    if (live instanceof HTMLInputElement && copy instanceof HTMLInputElement) {
      if (live.type === 'checkbox' || live.type === 'radio') copy.checked = live.checked;
      else copy.value = live.value;
    } else if (live instanceof HTMLTextAreaElement && copy instanceof HTMLTextAreaElement) {
      copy.value = live.value;
    }
  }
  if (live.children.length !== copy.children.length) return;
  for (let index = 0; index < live.children.length; index += 1) syncSnapshot(live.children[index], copy.children[index]);
}

/**
 * WPF Decor.Reveal: snapshots the window before the theme changes, lays that old look over the new
 * one and opens a growing circle through it (750 ms cubic in-out) centred on the origin.
 */
export function playThemeReveal(
  oldTheme: string,
  oldMode: string,
  oldRootStyle: string,
  snapshot: HTMLElement | null,
  liveShell: HTMLElement | null,
  originX: number,
  originY: number,
) {
  if (!effectsAllowed()) return;
  const width = window.innerWidth;
  const height = window.innerHeight;
  const radius = Math.sqrt(width * width + height * height);
  const layer = document.createElement('div');
  layer.className = 'fx-reveal-layer';
  layer.setAttribute('aria-hidden', 'true');
  layer.style.cssText = 'position:fixed;inset:0;z-index:900;pointer-events:none;overflow:hidden;';
  if (snapshot) {
    // The cloned shell inherits the previous theme's CSS variables from this wrapper.
    const wrap = document.createElement('div');
    wrap.className = 'fx-reveal-snapshot';
    wrap.setAttribute('data-theme', oldTheme);
    wrap.setAttribute('data-mode', oldMode);
    wrap.style.cssText = `${oldRootStyle};position:fixed;inset:0;width:100vw;height:100vh;overflow:hidden;`;
    wrap.appendChild(snapshot);
    layer.appendChild(wrap);
    document.body.appendChild(layer);
    // Put the clone in the same scroll positions and copy live input values after it is attached.
    if (liveShell) syncSnapshot(liveShell, snapshot);
    snapshot.querySelectorAll<HTMLElement>('.toast-stack').forEach((el) => {
      el.style.display = 'none';
    });
  } else {
    layer.style.background = '#111';
    document.body.appendChild(layer);
  }
  const started = performance.now();
  const life = 750;
  const maskAt = (r: number) => {
    const mask = `radial-gradient(circle at ${originX}px ${originY}px, transparent 0px, transparent ${r}px, #000 ${r + 1.5}px, #000 100%)`;
    layer.style.maskImage = mask;
    layer.style.webkitMaskImage = mask;
  };
  maskAt(0);
  const tick = () => {
    const p = Math.min(1, (performance.now() - started) / life);
    const eased = p < 0.5 ? 4 * p * p * p : 1 - Math.pow(-2 * p + 2, 3) / 2;
    maskAt(radius * eased);
    if (p < 1) window.requestAnimationFrame(tick);
  };
  window.requestAnimationFrame(tick);
  window.setTimeout(() => layer.remove(), 800);
}
