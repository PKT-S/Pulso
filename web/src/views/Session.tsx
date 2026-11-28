import { useEffect, useMemo, useState, type CSSProperties } from 'react';
import { motion } from 'motion/react';
import { Slider, SliderThumb, SliderTrack } from 'react-aria-components';
import { SOURCE, fetchSeries, gameAverages, gameById, sessionSeries, type SeriesData, type Session as S } from '../data/history';
import { EChart, T, fade, tooltipBase, type EOption } from '../charts/EChart';
import { Card, CardTitle, CountUp, GameChip, Ticker, gameColor, useCalm } from '../components/ui';
import { IconBack, IconPause, IconPlay } from '../components/icons';
import { clock, duration, longDate, mmss, num, signed } from '../lib/format';

function baseAxes(total: number, unit: string, min: number, max: number, interval?: number) {
  return {
    grid: { left: 52, right: 10, top: 10, bottom: 22 },
    xAxis: {
      type: 'value', min: 0, max: total, splitNumber: 6,
      axisLine: { lineStyle: { color: '#34343d' } }, axisTick: { show: false }, splitLine: { show: false },
      axisLabel: { color: T.muted, fontFamily: T.mono, fontSize: 11, formatter: (v: number) => mmss(v), hideOverlap: true },
    },
    yAxis: {
      type: 'value', min, max, interval, splitNumber: 3,
      axisLine: { show: false }, axisTick: { show: false }, splitLine: { lineStyle: { color: T.grid, type: [2, 4] } },
      axisLabel: { color: T.muted, fontFamily: T.mono, fontSize: 11, formatter: (v: number) => `${num(v)} ${unit}` },
    },
  };
}
const cursorLine = (x: number) => ({
  symbol: 'none', silent: true, animation: false,
  lineStyle: { color: T.ink, width: 1.5, type: 'solid' as const, opacity: 0.8, shadowBlur: 8, shadowColor: '#ffffff' },
  label: { show: false }, data: [{ xAxis: x }],
});

const r1 = (v: number | null) => (v == null ? null : Math.round(v * 10) / 10);
const nums = (xs: (number | null)[]) => xs.filter((v): v is number => v != null);

/** Loads the session's series (computed locally for sample data, fetched from the agent otherwise). */
export function Session({ session, back }: { session: S; back: () => void }) {
  const [series, setSeries] = useState<SeriesData | null | 'missing'>(() => (SOURCE === 'sim' ? sessionSeries(session) : null));
  useEffect(() => {
    if (SOURCE !== 'agent') return;
    let live = true;
    fetchSeries(session).then((d) => { if (live) setSeries(d ?? 'missing'); }).catch(() => live && setSeries('missing'));
    return () => { live = false; };
  }, [session]);
  if (series && series !== 'missing') return <SessionView session={session} series={series} back={back} />;
  return (
    <div>
      <button type="button" className="btn" onClick={back} style={{ height: 28, paddingLeft: 10, marginBottom: 14 }}><IconBack /> Análisis</button>
      <h1 className="h1">{gameById[session.game]?.name ?? session.game}</h1>
      <p className="subline">{series === 'missing' ? 'No hay muestras guardadas de esta sesión.' : 'Cargando la sesión…'}</p>
    </div>
  );
}

function SessionView({ session, back, series }: { session: S; back: () => void; series: SeriesData }) {
  const g = gameById[session.game];
  const n = series.t.length;
  const total = series.t[n - 1];
  const [pos, setPos] = useState(0);
  const [playing, setPlaying] = useState(false);
  const calm = useCalm();

  useEffect(() => {
    if (!playing) return;
    const id = window.setInterval(() => {
      setPos((p) => {
        if (p >= n - 1) { setPlaying(false); return p; }
        return p + 1;
      });
    }, calm ? 120 : 33);
    return () => clearInterval(id);
  }, [playing, n, calm]);

  const avg = useMemo(() => gameAverages(session.game, session.id), [session]);
  const worst = series.events.reduce<(typeof series.events)[number] | null>((a, e) => (!a || e.ms > a.ms ? e : a), null);
  const end = new Date(session.start.getTime() + session.minutes * 60_000);
  const x = series.t[pos];

  const fpsOpt: EOption = useMemo(() => {
    const v = nums(series.fps);
    const lo = v.length ? Math.min(...v) : 0, hi = v.length ? Math.max(...v) : 60;
    const step = hi > 200 ? 100 : hi > 100 ? 25 : 10;
    return {
      ...baseAxes(total, '', Math.max(0, Math.floor(lo / step) * step - step), Math.ceil(hi / step) * step, step),
      tooltip: { ...tooltipBase, trigger: 'axis', axisPointer: { type: 'line', lineStyle: { color: T.muted } }, formatter: (ps: { value: [number, number] }[]) => `${mmss(ps[0].value[0])}<br/><span style="font-family:${T.mono}">${num(ps[0].value[1])} FPS</span>` },
      series: [{
        type: 'line', data: series.t.map((t, i) => [t, r1(series.fps[i])]), showSymbol: false,
        lineStyle: { color: T.accent, width: 1.75, shadowBlur: 10, shadowColor: 'rgba(91,156,255,.6)' }, itemStyle: { color: T.accent },
        areaStyle: { color: fade(T.accent, 0.32) },
        markPoint: {
          symbol: 'circle', symbolSize: 9, itemStyle: { color: T.negative, borderColor: 'rgba(255,93,122,.35)', borderWidth: 4, shadowBlur: 10, shadowColor: T.negative }, label: { show: false },
          data: series.events.map((e) => ({ coord: [series.t[e.i], r1(series.fps[e.i])], name: e.cause })),
        },
        markLine: cursorLine(0),
      }],
    };
  }, [series, total]);

  const tempOpt: EOption = useMemo(() => ({
    ...baseAxes(total, '°C', 40, Math.ceil((Math.max(40, ...nums(series.gpu), ...nums(series.cpu)) + 4) / 10) * 10, 10),
    tooltip: { ...tooltipBase, trigger: 'axis', axisPointer: { type: 'line', lineStyle: { color: T.muted } }, formatter: (ps: { value: [number, number]; seriesName: string }[]) => `${mmss(ps[0].value[0])}<br/>${ps.map((p) => `${p.seriesName} <span style="font-family:${T.mono}">${num(p.value[1])} °C</span>`).join('<br/>')}` },
    series: [
      { name: 'GPU', type: 'line', data: series.t.map((t, i) => [t, r1(series.gpu[i])]), showSymbol: false, lineStyle: { color: T.gpu, width: 1.75, shadowBlur: 8, shadowColor: T.gpu + '99' }, itemStyle: { color: T.gpu }, areaStyle: { color: fade(T.gpu, 0.18) }, markLine: cursorLine(0) },
      { name: 'CPU', type: 'line', data: series.t.map((t, i) => [t, r1(series.cpu[i])]), showSymbol: false, lineStyle: { color: T.cpu, width: 1.75, type: [5, 3] }, itemStyle: { color: T.cpu } },
    ],
  }), [series, total, session.gpuMax, session.cpuMax]);

  // Memory: the game's RAM and the whole PC's, with the moments the game paged from disk marked.
  const gameRamPeak = useMemo(() => { const v = nums(series.gameRam); return v.length ? Math.max(...v) : null; }, [series]);
  const memOpt: EOption | null = useMemo(() => {
    const g = nums(series.gameRam), all = nums(series.ram);
    if (g.length === 0) return null;
    const hi = Math.max(...g, ...all);
    const top = Math.ceil((hi * 1.1) / 4) * 4;
    return {
      ...baseAxes(total, 'GB', 0, top, top / 4),
      tooltip: {
        ...tooltipBase, trigger: 'axis', axisPointer: { type: 'line', lineStyle: { color: T.muted } },
        formatter: (ps: { value: [number, number]; seriesName: string; dataIndex: number }[]) => {
          const hf = series.hardFaults[ps[0]?.dataIndex ?? 0];
          return `${mmss(ps[0].value[0])}<br/>${ps.map((p) => `${p.seriesName} <span style="font-family:${T.mono}">${num(p.value[1], 1)} GB</span>`).join('<br/>')}`
            + (hf != null ? `<br/>Fallos duros del juego <span style="font-family:${T.mono}">${num(hf)}/s</span>` : '');
        },
      },
      series: [
        {
          name: 'Juego', type: 'line', data: series.t.map((t, i) => [t, series.gameRam[i]]), showSymbol: false,
          lineStyle: { color: T.ram, width: 1.75, shadowBlur: 8, shadowColor: T.ram + '88' }, itemStyle: { color: T.ram }, areaStyle: { color: fade(T.ram, 0.22) },
          markPoint: {
            symbol: 'circle', symbolSize: 8, itemStyle: { color: T.warning, borderColor: 'rgba(240,180,76,.35)', borderWidth: 4 }, label: { show: false },
            data: series.t.flatMap((t, i) => ((series.hardFaults[i] ?? 0) >= 300 && series.gameRam[i] != null ? [{ coord: [t, series.gameRam[i]] }] : [])),
          },
          markLine: cursorLine(0),
        },
        { name: 'Todo el PC', type: 'line', data: series.t.map((t, i) => [t, series.ram[i]]), showSymbol: false, lineStyle: { color: T.muted, width: 1.25, type: [5, 3] }, itemStyle: { color: T.muted } },
      ],
    };
  }, [series, total]);

  const pingOpt: EOption | null = useMemo(() => {
    const pv = nums(series.ping);
    if (session.ping == null || pv.length === 0) return null;
    const hi = Math.max(...pv);
    return {
      ...baseAxes(total, 'ms', 0, Math.max(50, Math.ceil(hi / 50) * 50)),
      tooltip: { ...tooltipBase, trigger: 'axis', axisPointer: { type: 'line', lineStyle: { color: T.muted } }, formatter: (ps: { value: [number, number] }[]) => `${mmss(ps[0].value[0])}<br/><span style="font-family:${T.mono}">${num(ps[0].value[1])} ms</span>` },
      series: [{
        type: 'line', data: series.t.map((t, i) => [t, r1(series.ping[i])]), showSymbol: false,
        lineStyle: { color: T.net, width: 1.5, shadowBlur: 8, shadowColor: T.net + '88' }, itemStyle: { color: T.net },
        areaStyle: { color: fade(T.net, 0.2) },
        markPoint: {
          symbol: 'circle', symbolSize: 9, itemStyle: { color: T.negative, borderColor: 'rgba(255,93,122,.35)', borderWidth: 4 }, label: { show: false },
          data: series.events.filter((e) => e.cause === 'Pico de ping').map((e) => ({ coord: [series.t[e.i], r1(series.ping[e.i])] })),
        },
        markLine: cursorLine(0),
      }],
    };
  }, [series, total, session.ping]);

  // Move only the cursor while scrubbing: merge a tiny option instead of rebuilding the charts.
  const withCursor = (o: EOption, seriesCount: number): EOption => ({ ...o, series: (o.series as object[]).map((s, i) => (i === 0 && seriesCount ? { ...s, markLine: cursorLine(x) } : s)) });
  const fpsLive = useMemo(() => withCursor(fpsOpt, 1), [fpsOpt, x]); // eslint-disable-line react-hooks/exhaustive-deps
  const tempLive = useMemo(() => withCursor(tempOpt, 1), [tempOpt, x]); // eslint-disable-line react-hooks/exhaustive-deps
  const pingLive = useMemo(() => (pingOpt ? withCursor(pingOpt, 1) : null), [pingOpt, x]); // eslint-disable-line react-hooks/exhaustive-deps
  const memLive = useMemo(() => (memOpt ? withCursor(memOpt, 1) : null), [memOpt, x]); // eslint-disable-line react-hooks/exhaustive-deps

  const findingText = worst
    ? `${session.stutters} ${session.stutters === 1 ? 'tirón' : 'tirones'}; el peor (${worst.ms} ms) a los ${mmss(series.t[worst.i])}: ${worst.cause[0].toLowerCase() + worst.cause.slice(1)}.`
    : 'Sin tirones en toda la sesión.';

  return (
    <div>
      <button type="button" className="btn" onClick={back} style={{ height: 28, paddingLeft: 10, marginBottom: 14 }}>
        <IconBack /> Análisis
      </button>
      <div className="title-row">
        <div>
          <h1 className="h1 flex items-center gap-4">
            <GameChip short={g.short} id={g.id} size={36} icon={g.icon} />
            <span className="grad-text" style={{ '--tone': gameColor(g.id) } as CSSProperties}>{g.name}</span>
          </h1>
          <p className="scope" style={{ margin: '6px 0 0' }}>{longDate(session.start)} · {clock(session.start)}–{clock(end)}</p>
          <p className="subline">{findingText}</p>
        </div>
      </div>

      <div className="kpis mt-7 grid-cols-2 md:grid-cols-4 xl:grid-cols-7">
        {([
          ['Duración', session.minutes, (v: number) => duration(v), T.accent],
          ['FPS medio', session.fps, undefined, T.accent],
          ['1% low', session.low, undefined, T.accent],
          ['GPU máx.', session.gpuMax, (v: number) => `${num(v)} °C`, T.gpu],
          ['Ping medio', session.ping, (v: number) => `${num(v)} ms`, T.net],
          ['RAM del juego', session.gameRamMax ?? gameRamPeak, (v: number) => `${num(v, 1)} GB`, T.ram],
          ['Tirones', session.stutters, undefined, session.stutters ? T.negative : T.muted],
        ] as [string, number | null, ((v: number) => string) | undefined, string][]).map(([k, v, f, tone], i) => (
          <motion.div className="kpi" key={k} style={{ '--tone': tone } as CSSProperties}
            initial={calm ? false : { opacity: 0, y: 22, scale: 0.95 }} animate={{ opacity: 1, y: 0, scale: 1 }}
            transition={{ type: 'spring', stiffness: 240, damping: 24, delay: calm ? 0 : i * 0.05 }}>
            <div className="label flex items-center gap-2"><span style={{ width: 6, height: 6, borderRadius: 2, background: tone, boxShadow: `0 0 8px ${tone}` }} />{k}</div>
            <div className="kpi-value">{v == null ? <span className="label" style={{ fontSize: 13 }}>—</span> : <CountUp value={v} format={f} />}</div>
          </motion.div>
        ))}
      </div>

      <div className="grid grid-cols-12 gap-6 mt-6">
        <Card i={1} tone="frames" className="col-span-12 xl:col-span-8" aria-labelledby="replay-title">
          <div className="card-head">
            <CardTitle id="replay-title">Repetición</CardTitle>
            <span className="card-meta num">
              {mmss(x)} · <Ticker value={series.fps[pos]} /> FPS · GPU <Ticker value={series.gpu[pos]} /> °C · CPU <Ticker value={series.cpu[pos]} /> °C
              {session.ping != null && <> · <Ticker value={series.ping[pos]} /> ms</>}
            </span>
          </div>
          <div className="flex items-center gap-4 mb-4">
            <button type="button" className="btn btn-primary" onClick={() => { if (pos >= n - 1) setPos(0); setPlaying((p) => !p); }} aria-label={playing ? 'Pausar' : 'Reproducir'} style={{ width: 40, height: 40, padding: 0, justifyContent: 'center' }}>
              {playing ? <IconPause /> : <IconPlay />}
            </button>
            <Slider value={pos} onChange={(v) => { setPlaying(false); setPos(v as number); }} minValue={0} maxValue={n - 1} aria-label="Momento de la sesión" className="flex-1">
              <SliderTrack className="relative h-8 flex items-center cursor-pointer">
                {({ state }) => (
                  <>
                    <div className="absolute inset-x-0 h-[6px] rounded-full" style={{ background: 'var(--raised)' }} />
                    {series.events.map((e) => (
                      <div key={e.i} className="absolute h-[14px] w-[3px] rounded-full" style={{ left: `${(e.i / (n - 1)) * 100}%`, background: 'var(--negative)', boxShadow: '0 0 8px var(--negative)' }} />
                    ))}
                    <div className="absolute h-[6px] rounded-full" style={{ width: `${state.getThumbPercent(0) * 100}%`, background: `linear-gradient(90deg, rgba(91,156,255,.3), ${T.accent})`, boxShadow: '0 0 12px rgba(91,156,255,.55)' }} />
                    <SliderThumb style={{ boxShadow: '0 0 0 4px rgba(91,156,255,.35), 0 0 16px rgba(91,156,255,.8)' }} className="top-1/2 h-[18px] w-[18px] rounded-full bg-white outline-none data-[focus-visible]:ring-1 data-[focus-visible]:ring-[var(--accent)] data-[focus-visible]:ring-offset-2 data-[focus-visible]:ring-offset-[var(--surface)] transition-transform data-[dragging]:scale-125" />
                  </>
                )}
              </SliderTrack>
            </Slider>
            <span className="num label" style={{ width: 64, textAlign: 'right' }}>{mmss(total)}</span>
          </div>

          <h3 className="label" style={{ margin: '0 0 2px', color: 'var(--soft)', fontSize: 13 }}>FPS</h3>
          <EChart option={fpsLive} height={150} group="session" label="FPS a lo largo de la sesión" />
          <div className="flex items-center justify-between" style={{ margin: '10px 0 2px' }}>
            <h3 className="label" style={{ margin: 0, color: 'var(--soft)', fontSize: 13 }}>Temperaturas</h3>
            <span className="flex items-center gap-4 label">
              <span className="flex items-center gap-2"><span style={{ width: 14, height: 2, borderRadius: 2, background: T.gpu, display: 'inline-block', boxShadow: `0 0 6px ${T.gpu}` }} />GPU</span>
              <span className="flex items-center gap-2"><span style={{ width: 14, height: 0, borderTop: `2px dashed ${T.cpu}`, display: 'inline-block' }} />CPU</span>
            </span>
          </div>
          <EChart option={tempLive} height={130} group="session" label="Temperatura de GPU y CPU a lo largo de la sesión" />
          <div className="flex items-center justify-between" style={{ margin: '10px 0 2px' }}>
            <h3 className="label" style={{ margin: 0, color: 'var(--soft)', fontSize: 13 }}>Memoria</h3>
            <span className="flex items-center gap-4 label">
              <span className="flex items-center gap-2"><span style={{ width: 14, height: 2, borderRadius: 2, background: T.ram, display: 'inline-block' }} />Juego</span>
              <span className="flex items-center gap-2"><span style={{ width: 14, height: 0, borderTop: `2px dashed ${T.muted}`, display: 'inline-block' }} />Todo el PC</span>
              <span className="flex items-center gap-2"><span className="dot" style={{ color: T.warning, width: 8, height: 8 }} />Leyendo del disco</span>
            </span>
          </div>
          {memLive
            ? <EChart option={memLive} height={120} group="session" label="RAM del juego y del PC a lo largo de la sesión" />
            : <div className="label" style={{ border: '1px dashed var(--control)', borderRadius: 6, padding: '10px 12px' }}>Sin datos de memoria: sesión grabada con una versión anterior de Pulso.</div>}
          <h3 className="label" style={{ margin: '10px 0 2px', color: 'var(--soft)', fontSize: 13 }}>Ping</h3>
          {pingLive
            ? <EChart option={pingLive} height={110} group="session" label="Ping a lo largo de la sesión" />
            : <div className="label" style={{ border: '1px dashed var(--control)', borderRadius: 6, padding: '10px 12px' }}>Sin ping al servidor en esta sesión: juego sin conexión o servidor no detectado.</div>}
        </Card>

        <Card i={2} tone="why" className="col-span-12 xl:col-span-4" aria-labelledby="ev-title">
          <div className="card-head">
            <CardTitle id="ev-title">Tirones</CardTitle>
            <span className="card-meta">{series.events.length} en {duration(session.minutes)}</span>
          </div>
          {series.events.length === 0 && <p className="label">Ningún frame pasó de 25 ms en toda la sesión.</p>}
          <ul style={{ listStyle: 'none', margin: 0, padding: 0 }}>
            {series.events.map((e) => {
              const near = Math.abs(e.i - pos) <= 2;
              return (
                <li key={e.i}>
                  <button type="button" onClick={() => { setPlaying(false); setPos(e.i); }}
                    className="w-full text-left flex items-center gap-3"
                    style={{ background: near ? 'rgba(255,93,122,.12)' : 'none', boxShadow: near ? 'inset 3px 0 0 var(--negative)' : 'none', border: 0, borderTop: '1px solid var(--rule)', padding: '10px 6px', margin: '0 -6px', width: 'calc(100% + 12px)', cursor: 'pointer', color: 'inherit', font: 'inherit', borderRadius: 8, transition: 'background .25s, box-shadow .25s' }}>
                    <span className="num label" style={{ width: 54 }}>{mmss(series.t[e.i])}</span>
                    <span className="pill pill-neg num">{e.ms} ms</span>
                    <span className="min-w-0">
                      <span className="truncate block" style={{ color: 'var(--text)' }}>{e.cause}</span>
                      {e.detail && <span className="truncate block label">{e.detail}</span>}
                    </span>
                  </button>
                </li>
              );
            })}
          </ul>

          {avg && (
            <>
              <div className="card-head" style={{ marginTop: 28 }}>
                <h3 className="card-title" style={{ fontSize: 14 }}>Frente a tu media en este juego</h3>
                <span className="card-meta">{avg.count} sesiones</span>
              </div>
              <table className="table" style={{ marginTop: -6 }}>
                <thead><tr><th></th><th className="r">Esta</th><th className="r">Media</th><th className="r">Cambio</th></tr></thead>
                <tbody>
                  {([
                    ['FPS medio', session.fps, avg.fps, 1, 0],
                    ['1% low', session.low, avg.low, 1, 0],
                    ['GPU máx. °C', session.gpuMax, avg.gpuMax, -1, 0],
                    ['CPU máx. °C', session.cpuMax, avg.cpuMax, -1, 0],
                    ['Tirones por hora', session.stutters / (session.minutes / 60), avg.stuttersPerHour, -1, 1],
                  ] as [string, number, number, 1 | -1, number][]).map(([k, mine, ref, good, dec]) => {
                    const a = Number(mine.toFixed(dec)), b = Number(ref.toFixed(dec));
                    const d = a - b;
                    const color = Math.abs(d) < Math.pow(10, -dec) / 2 ? 'var(--muted)' : d * good > 0 ? 'var(--positive)' : 'var(--negative)';
                    return (
                      <tr key={k} style={{ cursor: 'default' }}>
                        <td className="label" style={{ fontSize: 13 }}>{k}</td>
                        <td className="r num" style={{ color: 'var(--text)' }}>{num(a, dec)}</td>
                        <td className="r num">{num(b, dec)}</td>
                        <td className="r num" style={{ color }}>{signed(d, dec)}</td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </>
          )}
        </Card>
      </div>
    </div>
  );
}
