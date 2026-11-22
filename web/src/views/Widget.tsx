import { useRef, type CSSProperties } from 'react';
import { useLive, type LiveSnapshot } from '../data/live';
import { STATUS, TONE, Ticker } from '../components/ui';
import { num } from '../lib/format';

const STUTTER_MS = 25;
const BUCKETS = 90;

/**
 * The compact always-on-top panel. It is built to sit beside a game: no rAF animation (the opener tab is usually
 * hidden while you play, and its animation frames are throttled), numbers written straight in, the frametime as an
 * SVG path, and a red border flash on a new stutter (a CSS animation in the widget's own window).
 */
export function WidgetPanel() {
  const s = useLive();
  const g = s.game;
  // Flash only for stutters that arrive after the widget opened; keyed by id, so each one plays once.
  const firstId = useRef(s.events[0]?.id);
  const newStutter = s.events[0] && s.events[0].id !== firstId.current ? s.events[0].id : undefined;
  const cpuLoad = s.cpu.cores.length ? s.cpu.cores.reduce((t, c) => t + c, 0) / s.cpu.cores.length : null;
  const ramTotal = s.ram.total;
  const recent = s.events.some((e) => s.now - e.at < 10_000);
  const verdict = !g || s.fps == null ? null : recent ? ['Tirones', STATUS.neg] : s.pacing != null && s.pacing < 0.95 ? ['Irregular', STATUS.warn] : ['Fluido', STATUS.pos];

  return (
    <div className="widget">
      {newStutter != null && <div key={newStutter} className="widget-flash" aria-hidden="true" />}
      <div className="flex items-center gap-2 min-w-0">
        <span className="dot" style={{ color: g?.recording ? STATUS.neg : g ? STATUS.warn : 'var(--muted)', width: 7, height: 7 }} />
        <span className="truncate" style={{ fontWeight: 700, fontSize: 13 }}>{g ? g.name : 'Sin juego'}</span>
        {verdict && <span className="widget-chip" style={{ color: verdict[1] }}>{verdict[0]}</span>}
        <span className="ml-auto label num" style={{ fontSize: 11 }}>{s.stutters60} tir./min</span>
      </div>

      <div className="flex items-end gap-4" style={{ marginTop: 6 }}>
        <div className="num" style={{ fontSize: 40, lineHeight: '40px', fontWeight: 700, letterSpacing: '-0.04em' }}>
          <Ticker value={s.fps} /><span className="unit" style={{ fontSize: 12 }}>FPS</span>
        </div>
        <Small label="1% low" value={s.low1} />
        <Small label="0,1% low" value={s.low01} />
        <Small label="ms" value={s.frametime} decimals={1} />
      </div>

      <Spark s={s} />

      <div className="widget-cells">
        <Cell label="GPU" value={s.gpu.temp} unit="°C" color={TONE.gpu} warn={80} crit={87} />
        <Cell label="GPU carga" value={s.gpu.load} unit="%" color={TONE.gpu} />
        <Cell label="Ping" value={s.net.ping} unit="ms" color={TONE.net} warn={60} crit={100} />
        <Cell label="CPU" value={s.cpu.temp} unit="°C" color={TONE.cpu} warn={80} crit={87} />
        <Cell label="CPU carga" value={cpuLoad} unit="%" color={TONE.cpu} />
        <Cell label={ramTotal ? `RAM de ${num(ramTotal)} GB` : 'RAM'} value={s.ram.used} unit="GB" decimals={1} color={TONE.ram}
          warn={ramTotal ? ramTotal * 0.85 : undefined} crit={ramTotal ? ramTotal * 0.95 : undefined} />
      </div>
    </div>
  );
}

function Small({ label, value, decimals = 0 }: { label: string; value: number | null; decimals?: number }) {
  return (
    <div style={{ paddingBottom: 2 }}>
      <div className="label" style={{ fontSize: 11, lineHeight: '14px' }}>{label}</div>
      <Ticker value={value} decimals={decimals} style={{ fontSize: 16, fontWeight: 500 }} />
    </div>
  );
}

function Cell({ label, value, unit, color, warn, crit, decimals = 0 }: { label: string; value: number | null; unit: string; color: string; warn?: number; crit?: number; decimals?: number }) {
  const c = value != null && crit != null && value >= crit ? STATUS.neg : value != null && warn != null && value >= warn ? STATUS.warn : color;
  return (
    <div className="widget-cell" style={{ '--c': c } as CSSProperties}>
      <span className="label truncate" style={{ fontSize: 11 }}>{label}</span>
      <span className="num" style={{ fontSize: 15, fontWeight: 500, color: c === color ? 'var(--text)' : c }}>
        <Ticker value={value} decimals={decimals} /><span className="unit" style={{ fontSize: 10 }}>{unit}</span>
      </span>
    </div>
  );
}

/** Last 10 s of frametimes, bucketed by time keeping each bucket's slowest frame so no stutter is lost. */
function Spark({ s }: { s: LiveSnapshot }) {
  const { x, y } = s.chart;
  const H = 40;
  if (!s.game || x.length < 2) {
    return <div className="widget-spark label grid place-items-center" style={{ fontSize: 11 }}>{s.game ? 'Esperando frames…' : 'Abre un juego para ver los frames'}</div>;
  }
  const t1 = x[x.length - 1], t0 = t1 - 10;
  const b: (number | null)[] = new Array(BUCKETS).fill(null);
  for (let i = 0; i < x.length; i++) {
    const k = Math.min(BUCKETS - 1, Math.floor(((x[i] - t0) / 10) * BUCKETS));
    if (k >= 0 && (b[k] == null || y[i] > (b[k] as number))) b[k] = y[i];
  }
  const max = Math.max(10, ...b.map((v) => v ?? 0)) * 1.1;
  const py = (v: number) => H - (Math.min(v, max) / max) * (H - 2);
  let d = '';
  b.forEach((v, k) => { if (v != null) d += `${d ? 'L' : 'M'}${k} ${py(v).toFixed(1)}`; });
  const spikes = b.map((v, k) => (v != null && v >= STUTTER_MS ? k : -1)).filter((k) => k >= 0);
  return (
    <svg className="widget-spark" viewBox={`0 0 ${BUCKETS - 1} ${H}`} preserveAspectRatio="none" role="img" aria-label="Frametime de los últimos 10 segundos">
      {max > STUTTER_MS && <line x1={0} x2={BUCKETS} y1={py(STUTTER_MS)} y2={py(STUTTER_MS)} stroke="rgba(255,93,122,.35)" strokeDasharray="2 3" vectorEffect="non-scaling-stroke" />}
      <path d={`${d}L${BUCKETS - 1} ${H}L0 ${H}Z`} fill="rgba(91,156,255,.14)" />
      <path d={d} fill="none" stroke={TONE.frames} strokeWidth={1.5} vectorEffect="non-scaling-stroke" />
      {spikes.map((k) => <line key={k} x1={k} x2={k} y1={py(b[k] as number)} y2={H} stroke={STATUS.neg} strokeWidth={2} vectorEffect="non-scaling-stroke" />)}
    </svg>
  );
}
