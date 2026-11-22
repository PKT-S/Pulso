import { useEffect, useRef } from 'react';
import uPlot from 'uplot';
import 'uplot/dist/uPlot.min.css';

const MUTED = '#8b8d96';
const GRID = '#1f1f27';
const NEG = '#ff5d7a';

function niceCeil(v: number) {
  const steps = [2, 5, 10, 20, 25, 40, 50, 80, 100, 150, 200, 250, 400, 500, 1000];
  return steps.find((s) => s >= v) ?? Math.ceil(v / 500) * 500;
}

function alpha(hex: string, a: number) {
  const n = parseInt(hex.slice(1), 16);
  return `rgba(${n >> 16},${(n >> 8) & 255},${n & 255},${a})`;
}

/**
 * A streaming line on canvas (uPlot): thousands of points at 10 Hz for almost no CPU.
 * - The y-range eases toward its new top, so a stutter zooms the scale out smoothly instead of jumping.
 * - The line itself turns from `color` to red as it climbs toward `threshold`; points past it get a red dot.
 * - A glowing head with a ripple rides the newest point ("ahora").
 */
export function LiveLine({ x, y, height, color, threshold, windowS, yFloor, yUnit, label, onHover }: {
  x: number[];
  y: (number | null)[];
  /** Fixed height in px; omitted, the chart fills its container's height. */
  height?: number;
  color: string;
  threshold?: number;
  windowS: number;
  yFloor: number;
  yUnit: string;
  label: string;
  onHover?: (i: number | null) => void;
}) {
  const host = useRef<HTMLDivElement>(null);
  const plot = useRef<uPlot | null>(null);
  const head = useRef<HTMLSpanElement | null>(null);
  const yMax = useRef(yFloor);
  const last = useRef(0);
  const hover = useRef(onHover);
  hover.current = onHover;

  const toData = (): uPlot.AlignedData => [
    x,
    y,
    y.map((v) => (threshold != null && v != null && v >= threshold ? v : null)),
  ];

  useEffect(() => {
    const el = host.current!;
    const h = () => height ?? Math.max(60, el.clientHeight);
    last.current = x[x.length - 1] ?? 0;

    const stroke = (u: uPlot) => {
      if (threshold == null || !u.bbox.height) return color;
      const lo = u.valToPos(threshold * 0.72, 'y', true), hi = u.valToPos(threshold, 'y', true);
      if (!Number.isFinite(lo) || !Number.isFinite(hi) || lo === hi) return color;
      const g = u.ctx.createLinearGradient(0, lo, 0, hi);
      g.addColorStop(0, color);
      g.addColorStop(1, NEG);
      return g;
    };
    const fill = (u: uPlot) => {
      if (!u.bbox.height) return alpha(color, 0.12);
      const g = u.ctx.createLinearGradient(0, u.bbox.top, 0, u.bbox.top + u.bbox.height);
      g.addColorStop(0, alpha(color, 0.32));
      g.addColorStop(0.6, alpha(color, 0.08));
      g.addColorStop(1, alpha(color, 0));
      return g;
    };

    const opts: uPlot.Options = {
      width: Math.max(200, el.clientWidth),
      height: h(),
      padding: [12, 22, 0, 0],
      legend: { show: false },
      cursor: { y: false, points: { show: false }, drag: { x: false, y: false, setScale: false } },
      scales: {
        x: { time: false, range: () => [last.current - windowS, last.current] },
        y: { range: () => [0, yMax.current] },
      },
      axes: [
        {
          stroke: MUTED, font: '11px "JetBrains Mono"', grid: { show: false }, ticks: { show: false }, size: 24, space: 70,
          splits: () => {
            const out: number[] = [];
            const step = windowS >= 90 ? 30 : windowS >= 30 ? 15 : 2;
            for (let s = 0; s <= windowS; s += step) out.push(last.current - windowS + s);
            return out;
          },
          values: (_u, splits) => splits.map((v) => {
            const d = Math.round(v - last.current);
            return d === 0 ? 'ahora' : `${d} s`;
          }),
        },
        {
          stroke: MUTED, font: '11px "JetBrains Mono"', grid: { stroke: GRID, width: 1, dash: [2, 4] }, ticks: { show: false }, size: 58, space: 34,
          values: (_u, splits) => splits.map((v) => `${Math.round(v * 10) / 10} ${yUnit}`.replace('.', ',')),
        },
      ],
      series: [
        {},
        { stroke, width: 2, fill, points: { show: false } },
        { stroke: NEG, width: 0, paths: () => null, points: { show: true, size: 8, fill: NEG, stroke: alpha(NEG, 0.35), width: 3 } },
      ],
      hooks: {
        setCursor: [(u) => hover.current?.(u.cursor.idx ?? null)],
        draw: [(u) => {
          const h = head.current;
          const xs = u.data[0], ys = u.data[1];
          let i = xs.length - 1;
          while (i >= 0 && ys[i] == null) i--;
          if (!h) return;
          if (i < 0) { h.style.opacity = '0'; return; }
          const v = ys[i] as number;
          const px = u.valToPos(xs[i], 'x'), py = u.valToPos(Math.min(v, yMax.current), 'y');
          h.style.opacity = '1';
          h.style.transform = `translate(${px}px, ${py}px)`;
          h.style.setProperty('--h', threshold != null && v >= threshold ? NEG : color);
        }],
      },
    };
    plot.current = new uPlot(opts, toData(), el);
    const dot = document.createElement('span');
    dot.className = 'live-head';
    plot.current.over.appendChild(dot);
    head.current = dot;
    plot.current.redraw(false, false);
    const ro = new ResizeObserver(() => {
      const w = Math.max(200, el.clientWidth), hh = h();
      const p = plot.current;
      if (p && (p.width !== w || p.height !== hh)) p.setSize({ width: w, height: hh });
    });
    ro.observe(el);
    const leave = () => hover.current?.(null);
    el.addEventListener('mouseleave', leave);
    return () => { ro.disconnect(); el.removeEventListener('mouseleave', leave); plot.current?.destroy(); plot.current = null; head.current = null; };
  }, []); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    let max = 0;
    for (const v of y) if (v != null && v > max) max = v;
    const target = niceCeil(Math.max(yFloor, max * 1.12));
    const cur = yMax.current;
    yMax.current = Math.abs(target - cur) < 0.5 ? target : cur + (target - cur) * (target > cur ? 0.6 : 0.12);
    last.current = x[x.length - 1] ?? 0;
    plot.current?.setData(toData(), true);
  }, [x, y]); // eslint-disable-line react-hooks/exhaustive-deps

  return <div ref={host} role="img" aria-label={label} style={{ height: height ?? '100%', overflow: 'hidden' }} />;
}
