import { createContext, useContext, useEffect, useId, useLayoutEffect, useRef, useState, type CSSProperties, type PointerEvent, type ReactNode } from 'react';
import { animate, motion, useReducedMotion } from 'motion/react';
import { num } from '../lib/format';
import { GAMES } from '../data/history';

/** "Modo en partida": fewer animations and a slower refresh while a game is running. */
export const CalmContext = createContext(false);
export function useCalm() {
  const calm = useContext(CalmContext);
  const reduced = useReducedMotion();
  return calm || !!reduced;
}

export type Tone = 'frames' | 'gpu' | 'cpu' | 'net' | 'ram' | 'why';
export const TONE: Record<Tone, string> = { frames: '#5b9cff', gpu: '#a78bfa', cpu: '#3fd5e0', net: '#b8e35a', ram: '#f07bd8', why: '#ff8aa0' };
export const STATUS = { pos: '#46c99a', warn: '#f0b44c', neg: '#ff5d7a' };

/** Fixed categorical order (validated for the dark surface); a game keeps its colour whatever the filter. */
const GAME_PALETTE = ['#3987e5', '#d95926', '#199e70', '#c98500', '#d55181', '#2f9e2f', '#9085e9', '#e66767'];
export function gameColor(id: string) {
  const i = GAMES.findIndex((g) => g.id === id);
  return GAME_PALETTE[(i < 0 ? 0 : i) % GAME_PALETTE.length];
}

/** A number that rolls to its new value. Writes text directly so a 10 Hz feed never re-renders the tree below. */
export function Ticker({ value, decimals = 0, format, className, style }: {
  value: number | null;
  decimals?: number;
  format?: (v: number) => string;
  className?: string;
  style?: CSSProperties;
}) {
  const ref = useRef<HTMLSpanElement>(null);
  const prev = useRef<number | null>(null);
  const calm = useCalm();
  const f = format ?? ((v: number) => num(v, decimals));

  useLayoutEffect(() => {
    if (ref.current && prev.current === null) ref.current.textContent = value == null ? '—' : f(value);
  }, []); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    const el = ref.current;
    const from = prev.current;
    prev.current = value;
    if (!el) return;
    if (value == null) { el.textContent = '—'; return; }
    if (calm || from == null || !Number.isFinite(from)) { el.textContent = f(value); return; }
    const c = animate(from, value, { duration: 0.6, ease: [0.22, 1, 0.36, 1], onUpdate: (v) => { el.textContent = f(v); } });
    return () => c.stop();
  }, [value, calm]); // eslint-disable-line react-hooks/exhaustive-deps

  return <span ref={ref} className={'num ' + (className ?? '')} style={style} />;
}

/** Counts up from zero the first time it appears (KPIs), then rolls like a Ticker. */
export function CountUp(props: Parameters<typeof Ticker>[0]) {
  const calm = useCalm();
  const [v, setV] = useState(calm ? props.value : props.value == null ? null : 0);
  useEffect(() => { const id = requestAnimationFrame(() => setV(props.value)); return () => cancelAnimationFrame(id); }, [props.value]); // eslint-disable-line react-hooks/exhaustive-deps
  return <Ticker {...props} value={v} />;
}

/** Text options on a pill that glides to the chosen one. */
export function Segmented<T extends string | number>({ options, value, onChange, id, label }: {
  options: readonly { value: T; label: string }[];
  value: T;
  onChange: (v: T) => void;
  id: string;
  label: string;
}) {
  return (
    <div className="seg" role="group" aria-label={label}>
      {options.map((o) => (
        <button key={String(o.value)} type="button" className="seg-opt" aria-pressed={o.value === value} onClick={() => onChange(o.value)}>
          {o.value === value && <motion.span layoutId={`seg-${id}`} className="seg-pill" transition={{ type: 'spring', stiffness: 480, damping: 36 }} />}
          <span>{o.label}</span>
        </button>
      ))}
    </div>
  );
}

/** A card lit by its area's colour. It springs into place when its view opens; a spotlight follows the pointer. */
export function Card({ children, className = '', i = 0, as = 'section', tone, ...rest }: {
  children: ReactNode;
  className?: string;
  i?: number;
  as?: 'section' | 'div';
  tone?: Tone;
  'aria-labelledby'?: string;
}) {
  const calm = useCalm();
  const Comp = as === 'div' ? motion.div : motion.section;
  const move = (e: PointerEvent<HTMLElement>) => {
    if (calm) return;
    const el = e.currentTarget;
    const r = el.getBoundingClientRect();
    el.style.setProperty('--mx', `${e.clientX - r.left}px`);
    el.style.setProperty('--my', `${e.clientY - r.top}px`);
  };
  return (
    <Comp
      className={`card ${tone ? `tone-${tone}` : ''} ${className}`}
      onPointerMove={move}
      initial={calm ? false : { opacity: 0, y: 28, scale: 0.97 }}
      animate={{ opacity: 1, y: 0, scale: 1 }}
      whileHover={calm ? undefined : { y: -3 }}
      transition={{ type: 'spring', stiffness: 220, damping: 26, mass: 0.9, delay: calm ? 0 : 0.05 + i * 0.07 }}
      {...rest}
    >
      {tone && <span className="card-glow" aria-hidden="true" />}
      {children}
    </Comp>
  );
}

export function CardTitle({ id, children }: { id: string; children: ReactNode }) {
  return <h2 id={id} className="card-title"><span className="tone-dot" aria-hidden="true" />{children}</h2>;
}

/** A track at the true ratio, filled in `color` (an area or status colour). */
export function Meter({ value, max, color = TONE.frames, label, delay = 0 }: { value: number; max: number; color?: string; label: string; delay?: number }) {
  const ratio = Math.max(0, Math.min(1, value / max));
  return (
    <div className="meter" role="meter" aria-label={label} aria-valuemin={0} aria-valuemax={max} aria-valuenow={Math.round(value * 10) / 10}>
      <motion.span
        style={{ '--m': color } as CSSProperties}
        initial={{ scaleX: 0 }} animate={{ scaleX: ratio }}
        transition={{ type: 'spring', stiffness: 120, damping: 20, delay }}
      />
    </div>
  );
}

/**
 * A 270° gauge. The arc springs to the value, glows in its colour and turns to the warning/critical colour past
 * the thresholds (the reading underneath says so in words too). `null` leaves the arc empty and prints a dash.
 */
export function Gauge({ value, max, unit, label, color, warn, crit, decimals = 0, size = 116 }: {
  value: number | null;
  max: number;
  unit: string;
  label: string;
  color: string;
  warn?: number;
  crit?: number;
  decimals?: number;
  size?: number;
}) {
  const gid = useId().replace(/:/g, '');
  const r = 46, cx = 60, cy = 60;
  const a0 = (135 * Math.PI) / 180, sweep = (270 * Math.PI) / 180;
  const pt = (a: number) => [cx + r * Math.cos(a), cy + r * Math.sin(a)];
  const [x0, y0] = pt(a0), [x1, y1] = pt(a0 + sweep);
  const d = `M ${x0} ${y0} A ${r} ${r} 0 1 1 ${x1} ${y1}`;
  const f = value == null ? 0 : Math.max(0, Math.min(1, value / max));
  const level = value == null ? 0 : crit != null && value >= crit ? 2 : warn != null && value >= warn ? 1 : 0;
  const c = level === 2 ? STATUS.neg : level === 1 ? STATUS.warn : color;
  const ticks = Array.from({ length: 28 }, (_, k) => a0 + (sweep * k) / 27);
  return (
    <div className="gauge" style={{ width: '100%', maxWidth: size }} role="meter" aria-label={`${label}: ${value == null ? 'sin dato' : `${num(value, decimals)} ${unit}`}`} aria-valuemin={0} aria-valuemax={max} aria-valuenow={value ?? undefined}>
      <svg viewBox="0 0 120 120" aria-hidden="true" style={{ width: '100%', maxWidth: size, height: 'auto' }}>
        <defs>
          <linearGradient id={`g${gid}`} x1="0" y1="1" x2="1" y2="0">
            <stop offset="0%" stopColor={c} stopOpacity={0.35} />
            <stop offset="100%" stopColor={c} />
          </linearGradient>
        </defs>
        {ticks.map((a, k) => {
          const on = k / 27 <= f && value != null;
          const [ax, ay] = [cx + 55 * Math.cos(a), cy + 55 * Math.sin(a)];
          const [bx, by] = [cx + 58 * Math.cos(a), cy + 58 * Math.sin(a)];
          return <line key={k} x1={ax} y1={ay} x2={bx} y2={by} stroke={on ? c : '#2a2a33'} strokeWidth={1.5} strokeLinecap="round" style={{ transition: 'stroke .4s' }} />;
        })}
        <path d={d} fill="none" stroke="#1f1f27" strokeWidth={8} strokeLinecap="round" />
        <motion.path
          d={d} fill="none" stroke={`url(#g${gid})`} strokeWidth={8} strokeLinecap="round"
          initial={{ pathLength: 0 }} animate={{ pathLength: Math.max(0.001, f), opacity: value == null ? 0 : 1 }}
          transition={{ type: 'spring', stiffness: 90, damping: 18 }}
          style={{ filter: `drop-shadow(0 0 6px ${c}88)` }}
        />
      </svg>
      <div className="gauge-read">
        <div className="gauge-value"><Ticker value={value} decimals={decimals} /><span className="unit" style={{ fontSize: 12 }}>{unit}</span></div>
        <div className="gauge-label">{label}</div>
        <div style={{ fontSize: 11, fontWeight: 600, height: 14, color: c, opacity: level ? 1 : 0, transition: 'opacity .3s' }}>{level === 2 ? 'Muy alta' : level === 1 ? 'Alta' : ''}</div>
      </div>
    </div>
  );
}

/** A game's mark: its own icon when the agent has it (read from the game's exe), else its initials in its colour. */
export function GameChip({ short, id, size, icon }: { short: string; id?: string; size?: number; icon?: boolean }) {
  const [failed, setFailed] = useState(false);
  const style = { ...(id ? { '--g': gameColor(id) } : {}), ...(size ? { width: size, height: size, fontSize: size * 0.42, borderRadius: size / 4 } : {}) } as CSSProperties;
  if (icon && id && !failed)
    return (
      <img className="game-icon" src={`/api/icons/${encodeURIComponent(id)}`} alt="" aria-hidden="true" draggable={false}
        style={{ width: size ?? 24, height: size ?? 24, borderRadius: (size ?? 24) / 5 }} onError={() => setFailed(true)} />
    );
  return <span className="mono-chip" aria-hidden="true" style={style}>{short}</span>;
}

/** A number that pops (and flashes in `color`) whenever it changes. */
export function Pop({ value, color, className, style }: { value: ReactNode; color: string; className?: string; style?: CSSProperties }) {
  const calm = useCalm();
  return (
    <motion.span
      key={String(value)} className={className} style={{ display: 'inline-block', ...style }}
      initial={calm ? false : { scale: 1.6, color }} animate={{ scale: 1, color: 'var(--text)' }}
      transition={{ type: 'spring', stiffness: 400, damping: 14, color: { duration: 1.2 } }}
    >
      {value}
    </motion.span>
  );
}

/** Edge flash for a new stutter: rendered keyed by the event id, so each new id plays it once. */
export function StutterFlash({ id }: { id: number | undefined }) {
  const first = useRef(id);
  if (id == null || id === first.current) return null;
  return <div key={id} className="stutter-flash" aria-hidden="true" />;
}
