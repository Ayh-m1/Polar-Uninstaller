import { useEffect, useRef, useState, type CSSProperties, type ReactNode } from 'react';
import { Icon, type IconName } from './icons';
import { initials, letterColor } from './format';

export function Spinner({ size = 20, className = '' }: { size?: number; className?: string }) {
  return (
    <svg className={`spinner ${className}`} width={size} height={size} viewBox="0 0 24 24" aria-hidden="true">
      <circle cx="12" cy="12" r="9" fill="none" stroke="currentColor" strokeOpacity="0.22" strokeWidth="2.5" />
      <path d="M12 3a9 9 0 0 1 9 9" fill="none" stroke="currentColor" strokeWidth="2.5" strokeLinecap="round" />
    </svg>
  );
}

export function Ring({
  percent,
  size = 140,
  stroke = 10,
  children,
  spinning = false,
  color,
}: {
  percent: number;
  size?: number;
  stroke?: number;
  children?: ReactNode;
  spinning?: boolean;
  color?: string;
}) {
  const clamped = Math.max(0, Math.min(100, percent));
  const radius = (size - stroke) / 2;
  const circumference = 2 * Math.PI * radius;
  const offset = circumference * (1 - clamped / 100);
  return (
    <div className={`ring ${spinning ? 'ring-spin' : ''}`} style={{ width: size, height: size }}>
      <svg width={size} height={size} viewBox={`0 0 ${size} ${size}`}>
        <circle cx={size / 2} cy={size / 2} r={radius} fill="none" stroke="var(--ring-track)" strokeWidth={stroke} />
        <circle
          cx={size / 2}
          cy={size / 2}
          r={radius}
          fill="none"
          stroke={color ?? 'var(--accent)'}
          strokeWidth={stroke}
          strokeLinecap="round"
          strokeDasharray={circumference}
          strokeDashoffset={offset}
          transform={`rotate(-90 ${size / 2} ${size / 2})`}
          className="ring-value"
        />
      </svg>
      {children ? <div className="ring-content">{children}</div> : null}
    </div>
  );
}

/**
 * WPF LampRing parity (LampRing.cs): 72 marks on a 360-unit canvas. Marks light
 * from the start to the current level and cascade with a 10 ms-per-mark delay
 * (200 ms CubicEase-out fade), going out from the end when the level drops.
 * While work runs, a short comet arc circles inside the ring (1.9 s linear).
 */
export function Gauge({
  percent,
  size = 228,
  spinning = false,
  children,
}: {
  percent: number;
  size?: number;
  spinning?: boolean;
  children?: ReactNode;
}) {
  const marks = 72;
  const fraction = Number.isFinite(percent) ? Math.max(0, Math.min(1, percent / 100)) : 0;
  let target = Math.round(fraction * marks);
  if (fraction > 0 && target === 0) target = 1;

  const levelRef = useRef(0);
  const onRef = useRef<boolean[]>(Array(marks).fill(false));
  const [state, setState] = useState<{ on: boolean[]; delay: number[] }>(() => ({
    on: Array(marks).fill(false),
    delay: Array(marks).fill(0),
  }));

  useEffect(() => {
    const previous = levelRef.current;
    if (previous === target) return;
    const nextOn = Array.from({ length: marks }, (_, index) => index < target);
    const delay = Array.from({ length: marks }, (_, index) => {
      if (nextOn[index] === onRef.current[index]) return 0;
      return Math.max(0, nextOn[index] ? index - previous : previous - 1 - index) * 10;
    });
    levelRef.current = target;
    onRef.current = nextOn;
    setState({ on: nextOn, delay });
  }, [target]);

  return (
    <div className={`gauge lamp-ring ${spinning ? 'lamp-spinning' : ''}`} style={{ width: size, height: size }}>
      <svg width={size} height={size} viewBox="0 0 360 360" aria-hidden="true">
        {Array.from({ length: marks }, (_, index) => {
          const angle = ((135 + (270 * index) / (marks - 1)) * Math.PI) / 180;
          const x1 = 180 + 138 * Math.cos(angle);
          const y1 = 180 + 138 * Math.sin(angle);
          const x2 = 180 + 164 * Math.cos(angle);
          const y2 = 180 + 164 * Math.sin(angle);
          return (
            <g key={index}>
              <line className="gauge-track" x1={x1} y1={y1} x2={x2} y2={y2} strokeWidth={5} />
              <line
                className="gauge-lit"
                x1={x1}
                y1={y1}
                x2={x2}
                y2={y2}
                strokeWidth={5}
                style={{ opacity: state.on[index] ? 1 : 0, transitionDelay: `${state.delay[index]}ms` }}
              />
            </g>
          );
        })}
        <path
          className="lamp-comet"
          d="M 180 58 A 122 122 0 0 1 266.3 93.7"
          strokeWidth={5}
          strokeLinecap="round"
          style={{ opacity: spinning ? 0.9 : 0 }}
        />
      </svg>
      {children ? <div className="gauge-content">{children}</div> : null}
    </div>
  );
}

export function Modal({
  title,
  subtitle,
  icon,
  size = 'md',
  onClose,
  children,
  footer,
  dismissable = true,
}: {
  title: string;
  subtitle?: string;
  icon?: IconName;
  size?: 'sm' | 'md' | 'lg' | 'xl';
  onClose?: () => void;
  children: ReactNode;
  footer?: ReactNode;
  dismissable?: boolean;
}) {
  useEffect(() => {
    if (!onClose || !dismissable) return;
    const handler = (event: KeyboardEvent) => {
      if (event.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', handler);
    return () => window.removeEventListener('keydown', handler);
  }, [onClose, dismissable]);

  return (
    <div
      className="modal-overlay"
      onMouseDown={(event) => {
        if (dismissable && event.target === event.currentTarget) onClose?.();
      }}
    >
      <div className={`modal modal-${size}`} role="dialog" aria-modal="true" aria-label={title}>
        <div className="modal-head">
          <div className="modal-head-text">
            <div className="modal-title-row">
              {icon ? (
                <span className="modal-title-icon">
                  <Icon name={icon} size={20} />
                </span>
              ) : null}
              <h2>{title}</h2>
            </div>
            {subtitle ? <p className="modal-subtitle">{subtitle}</p> : null}
          </div>
          {onClose && dismissable ? (
            <button className="icon-btn" onClick={onClose} aria-label="Close">
              <Icon name="close" size={18} />
            </button>
          ) : null}
        </div>
        <div className="modal-body">{children}</div>
        {footer ? <div className="modal-footer">{footer}</div> : null}
      </div>
    </div>
  );
}

export function IconBadge({
  name,
  size = 42,
  square = false,
  muted = false,
}: {
  name: string;
  size?: number;
  square?: boolean;
  muted?: boolean;
}) {
  const color = letterColor(name || '?');
  const style: CSSProperties = {
    width: size,
    height: size,
    borderRadius: square ? Math.round(size * 0.26) : '50%',
    background: muted ? 'var(--surface-2)' : `linear-gradient(135deg, ${color}, color-mix(in srgb, ${color} 65%, #000))`,
    color: muted ? 'var(--dim)' : '#fff',
    fontSize: Math.max(11, Math.round(size * 0.36)),
  };
  return (
    <span className="icon-badge" style={style} aria-hidden="true">
      {initials(name || '?')}
    </span>
  );
}

export function EmptyState({
  icon,
  title,
  text,
  action,
  tone = 'normal',
}: {
  icon: IconName;
  title: string;
  text?: string;
  action?: ReactNode;
  tone?: 'normal' | 'success' | 'warning';
}) {
  return (
    <div className={`empty-state empty-${tone}`}>
      <div className="empty-icon">
        <Icon name={icon} size={30} />
      </div>
      <h3>{title}</h3>
      {text ? <p>{text}</p> : null}
      {action ? <div className="empty-action">{action}</div> : null}
    </div>
  );
}

export function ProgressBar({ percent, color }: { percent: number; color?: string }) {
  const clamped = Math.max(0, Math.min(100, percent));
  return (
    <div className="progress-track">
      <div className="progress-fill" style={{ width: `${clamped}%`, background: color ?? 'var(--accent)' }} />
    </div>
  );
}

export function Segmented<T extends string>({
  options,
  value,
  onChange,
  ariaLabel,
}: {
  options: { value: T; label: string; icon?: IconName }[];
  value: T;
  onChange: (value: T) => void;
  ariaLabel?: string;
}) {
  return (
    <div className="segmented" role="tablist" aria-label={ariaLabel}>
      {options.map((option) => (
        <button
          key={option.value}
          role="tab"
          aria-selected={value === option.value}
          className={`segmented-btn ${value === option.value ? 'active' : ''}`}
          onClick={() => onChange(option.value)}
        >
          {option.icon ? <Icon name={option.icon} size={15} /> : null}
          <span>{option.label}</span>
        </button>
      ))}
    </div>
  );
}

export function ToggleRow({
  checked,
  onChange,
  label,
  description,
  disabled = false,
}: {
  checked: boolean;
  onChange: (checked: boolean) => void;
  label: string;
  description?: string;
  disabled?: boolean;
}) {
  return (
    <label className={`toggle-row ${disabled ? 'disabled' : ''}`}>
      <input type="checkbox" checked={checked} disabled={disabled} onChange={(event) => onChange(event.target.checked)} />
      <span className="toggle-track">
        <span className="toggle-thumb" />
      </span>
      <span className="toggle-text">
        <span className="toggle-label">{label}</span>
        {description ? <span className="toggle-desc">{description}</span> : null}
      </span>
    </label>
  );
}
