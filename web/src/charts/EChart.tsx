import { useEffect, useRef } from 'react';
import * as echarts from 'echarts/core';
import { BarChart, HeatmapChart, LineChart } from 'echarts/charts';
import {
  CalendarComponent, GridComponent, MarkLineComponent, MarkPointComponent, TooltipComponent, VisualMapComponent,
} from 'echarts/components';
import { CanvasRenderer } from 'echarts/renderers';

// Only the pieces we draw: keeps the bundle (and the tab's memory) small.
echarts.use([LineChart, HeatmapChart, BarChart, CalendarComponent, GridComponent, MarkLineComponent, MarkPointComponent, TooltipComponent, VisualMapComponent, CanvasRenderer]);

export type EOption = echarts.EChartsCoreOption;

export const T = {
  ink: '#ffffff', soft: '#c2c3ca', muted: '#8b8d96', grid: '#22222a', surface: '#141419', raised: '#1d1d24',
  accent: '#5b9cff', negative: '#ff5d7a', warning: '#f0b44c', gpu: '#a78bfa', cpu: '#3fd5e0', net: '#b8e35a', ram: '#f07bd8',
  sans: '"Public Sans", system-ui, sans-serif', mono: '"JetBrains Mono", ui-monospace, monospace',
};

/** Vertical fade of a colour, for area fills. */
export function fade(hex: string, top = 0.35) {
  const n = parseInt(hex.slice(1), 16);
  const rgb = `${n >> 16},${(n >> 8) & 255},${n & 255}`;
  return { type: 'linear', x: 0, y: 0, x2: 0, y2: 1, colorStops: [{ offset: 0, color: `rgba(${rgb},${top})` }, { offset: 1, color: `rgba(${rgb},0)` }] };
}

/** Tooltip box: no arrow, label and value, a faint glow. */
export const tooltipBase = {
  backgroundColor: 'rgba(29,29,36,.96)', borderWidth: 1, borderColor: '#2e2e38', padding: [8, 12],
  extraCssText: 'box-shadow: 0 12px 32px rgba(0,0,0,.5); border-radius: 8px; backdrop-filter: blur(6px);',
  textStyle: { color: T.ink, fontFamily: T.sans, fontSize: 12 },
};

export function EChart({ option, height, label, group, onClick, onReady }: {
  option: EOption;
  height: number;
  label: string;
  group?: string;
  onClick?: (p: { data?: unknown; dataIndex: number; value?: unknown; seriesIndex?: number }) => void;
  onReady?: (c: echarts.ECharts) => void;
}) {
  const host = useRef<HTMLDivElement>(null);
  const chart = useRef<echarts.ECharts | null>(null);
  const click = useRef(onClick);
  click.current = onClick;

  useEffect(() => {
    const el = host.current!;
    const c = echarts.init(el, null, { renderer: 'canvas' });
    chart.current = c;
    if (group) { c.group = group; echarts.connect(group); }
    c.on('click', (p) => click.current?.(p as never));
    const ro = new ResizeObserver(() => c.resize());
    ro.observe(el);
    onReady?.(c);
    return () => { ro.disconnect(); c.dispose(); chart.current = null; };
  }, []); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    chart.current?.setOption({ textStyle: { fontFamily: T.sans }, animationDuration: 900, animationEasing: 'cubicOut', animationDurationUpdate: 650, animationEasingUpdate: 'cubicInOut', ...option }, { notMerge: false, lazyUpdate: true });
  }, [option]);

  return <div ref={host} role="img" aria-label={label} style={{ height, width: '100%' }} />;
}
