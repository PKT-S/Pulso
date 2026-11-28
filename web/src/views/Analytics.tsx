import { useMemo, useState, type CSSProperties, type ReactNode } from 'react';
import { AnimatePresence, motion } from 'motion/react';
import {
  DAYS_OF_HISTORY, DRIVER_DAY, GAMES, MINUTES_BY_DAY, RANGES, SESSIONS, TODAY, currentStreak, driverEffect, gameById, summarize,
  type GameId,
} from '../data/history';
import { EChart, T, fade, tooltipBase, type EOption } from '../charts/EChart';
import { Card, CardTitle, CountUp, GameChip, Segmented, gameColor, useCalm } from '../components/ui';
import { clock, duration, isoDate, longDate, MONTHS, num, shortDate, signed } from '../lib/format';

const CAL_PIECES = [
  { value: 0, color: '#1c1c23', label: 'Sin jugar' },
  { gt: 0, lte: 1, color: '#1b3358', label: 'Hasta 1 h' },
  { gt: 1, lte: 2, color: '#24518f', label: '1–2 h' },
  { gt: 2, lte: 4, color: '#3a7ad0', label: '2–4 h' },
  { gt: 4, color: '#8cbcff', label: 'Más de 4 h' },
];
const HEAT_COLORS = ['#1c1c23', '#1b3358', '#24518f', '#3a7ad0', '#8cbcff'];
const WEEK = ['L', 'M', 'X', 'J', 'V', 'S', 'D'];
const WEEK_LONG = ['lunes', 'martes', 'miércoles', 'jueves', 'viernes', 'sábado', 'domingo'];

export function Analytics({ openSession }: { openSession: (id: string) => void }) {
  const [days, setDays] = useState<number>(30);
  const [picked, setPicked] = useState<GameId | null>(null);
  const [metric, setMetric] = useState<'low' | 'fps'>('low');
  const [day, setDay] = useState<number | null>(null);
  const [expanded, setExpanded] = useState(false);
  const calm = useCalm();

  const sum = useMemo(() => summarize(days), [days]);
  const streak = useMemo(() => currentStreak(), []);
  const game = picked && sum.perGame.some((g) => g.game.id === picked) ? picked : sum.perGame[0]?.game.id ?? null;
  const top = sum.perGame[0];
  const effect = game ? driverEffect(game, metric) : null;

  // ---------- finding ----------
  const findingParts: string[] = [];
  if (top) findingParts.push(`${top.game.name} se llevó el ${num(top.share * 100)} % de tus ${duration(sum.total)}.`);
  else findingParts.push(`No jugaste en los últimos ${days} días.`);
  // The game whose 1% low moved most with the last driver change, if any moved more than 5 %.
  const moved = DRIVER_DAY ? GAMES.map((g) => ({ g, e: driverEffect(g.id, 'low') })).filter((x) => x.e && Math.abs(x.e.change) > 0.05)
    .sort((a, b) => Math.abs(b.e!.change) - Math.abs(a.e!.change))[0] : undefined;
  if (moved && DRIVER_DAY) findingParts.push(`Desde el driver del ${shortDate(DRIVER_DAY)}, el 1% low de ${moved.g.name} ${moved.e!.change > 0 ? 'sube' : 'baja'} un ${num(Math.abs(moved.e!.change) * 100)} %.`);

  // ---------- calendar ----------
  const calendar: EOption = useMemo(() => {
    const start = new Date(TODAY.getFullYear(), TODAY.getMonth(), TODAY.getDate() - (DAYS_OF_HISTORY - 1));
    const from = sum.from.getTime();
    const data = [...MINUTES_BY_DAY.entries()].map(([k, m]) => ({
      value: [isoDate(new Date(k)), Math.round((m / 60) * 100) / 100, m, k],
      itemStyle: { opacity: k >= from ? 1 : 0.28, borderColor: k === day ? T.ink : T.surface, borderWidth: k === day ? 1.5 : 3 },
    }));
    return {
      tooltip: {
        ...tooltipBase,
        formatter: (p: { value: [string, number, number, number] }) =>
          `${longDate(new Date(p.value[3]))}<br/><span style="font-family:${T.mono}">${p.value[2] ? duration(p.value[2]) : 'Sin jugar'}</span>`,
      },
      visualMap: { type: 'piecewise', show: false, dimension: 1, pieces: CAL_PIECES.map(({ label: _l, ...p }) => p) },
      calendar: {
        range: [isoDate(start), isoDate(TODAY)], top: 22, left: 26, right: 2, bottom: 4, cellSize: ['auto', 30],
        splitLine: { show: false }, itemStyle: { color: '#1c1c23', borderColor: T.surface, borderWidth: 3, borderRadius: 4 },
        yearLabel: { show: false },
        monthLabel: { nameMap: MONTHS.map((m) => m[0].toUpperCase() + m.slice(1)), color: T.muted, fontSize: 11, fontFamily: T.sans, margin: 8 },
        dayLabel: { firstDay: 1, nameMap: ['D', 'L', 'M', 'X', 'J', 'V', 'S'], color: T.muted, fontSize: 11, fontFamily: T.sans, margin: 8 },
      },
      series: [{
        type: 'heatmap', coordinateSystem: 'calendar', data,
        emphasis: { itemStyle: { borderColor: T.ink, borderWidth: 1.5, shadowBlur: 12, shadowColor: 'rgba(91,156,255,.8)' } },
        animationDelay: (i: number) => i * 3,
      }],
    };
  }, [sum.from, day]);

  // ---------- day × hour ----------
  const heat: EOption = useMemo(() => {
    const max = Math.max(1, ...sum.dayHour.flat());
    const data: [number, number, number][] = [];
    sum.dayHour.forEach((row, d) => row.forEach((m, h) => data.push([h, d, Math.round(m)])));
    return {
      tooltip: {
        ...tooltipBase,
        formatter: (p: { value: [number, number, number] }) =>
          `${WEEK_LONG[p.value[1]]}, ${String(p.value[0]).padStart(2, '0')}:00–${String((p.value[0] + 1) % 24).padStart(2, '0')}:00<br/><span style="font-family:${T.mono}">${duration(p.value[2])}</span> en ${days} días`,
      },
      grid: { left: 22, right: 2, top: 4, bottom: 24 },
      xAxis: {
        type: 'category', data: Array.from({ length: 24 }, (_, h) => String(h).padStart(2, '0')),
        axisLine: { show: false }, axisTick: { show: false }, splitArea: { show: false },
        axisLabel: { color: T.muted, fontFamily: T.mono, fontSize: 11, interval: 2 },
      },
      yAxis: {
        type: 'category', data: WEEK, inverse: true, axisLine: { show: false }, axisTick: { show: false },
        axisLabel: { color: T.muted, fontSize: 11, fontFamily: T.sans },
      },
      visualMap: {
        type: 'piecewise', show: false, dimension: 2,
        pieces: [
          { value: 0, color: HEAT_COLORS[0] },
          { gt: 0, lte: max * 0.25, color: HEAT_COLORS[1] },
          { gt: max * 0.25, lte: max * 0.5, color: HEAT_COLORS[2] },
          { gt: max * 0.5, lte: max * 0.75, color: HEAT_COLORS[3] },
          { gt: max * 0.75, color: HEAT_COLORS[4] },
        ],
      },
      series: [{
        type: 'heatmap', data, itemStyle: { borderColor: T.surface, borderWidth: 2, borderRadius: 3 },
        emphasis: { itemStyle: { borderColor: T.ink, borderWidth: 1, shadowBlur: 10, shadowColor: 'rgba(91,156,255,.8)' } },
        animationDelay: (i: number) => (i % 24) * 18 + Math.floor(i / 24) * 30,
      }],
    };
  }, [sum.dayHour, days]);

  const peak = useMemo(() => {
    let best = { d: 0, h: 0, m: -1 };
    sum.dayHour.forEach((row, d) => row.forEach((m, h) => { if (m > best.m) best = { d, h, m }; }));
    return best;
  }, [sum.dayHour]);

  // ---------- performance trend for the picked game ----------
  const trendRows = useMemo(() => sum.sessions.filter((s) => s.game === game && s[metric] != null), [sum.sessions, game, metric]);
  const trend: EOption = useMemo(() => {
    const vals = trendRows.map((s) => s[metric] as number);
    if (vals.length === 0) vals.push(0);
    const lo = Math.min(...vals);
    const hi = Math.max(...vals);
    const pad = Math.max(4, (hi - lo) * 0.25);
    const driver = DRIVER_DAY;
    const gc = game ? gameColor(game) : T.accent;
    const showDriver = driver != null && driver >= sum.from;
    return {
      tooltip: {
        ...tooltipBase, trigger: 'axis', axisPointer: { type: 'line', lineStyle: { color: T.muted, width: 1 } },
        formatter: (ps: { value: [number, number] }[]) => {
          const p = ps[0];
          return `${longDate(new Date(p.value[0]))} · ${clock(new Date(p.value[0]))}<br/><span style="font-family:${T.mono}">${num(p.value[1])} FPS</span>`;
        },
      },
      grid: { left: 46, right: 8, top: 22, bottom: 24 },
      xAxis: {
        type: 'time', min: sum.from.getTime(), max: TODAY.getTime() + 86_399_000,
        axisLine: { lineStyle: { color: '#3a3a3e' } }, axisTick: { show: false }, splitLine: { show: false },
        axisLabel: { color: T.muted, fontFamily: T.mono, fontSize: 11, hideOverlap: true, formatter: (v: number) => shortDate(new Date(v)) },
        splitNumber: 5,
      },
      yAxis: {
        type: 'value', min: Math.max(0, Math.floor((lo - pad) / 10) * 10), max: Math.ceil((hi + pad) / 10) * 10, splitNumber: 4,
        axisLine: { show: false }, axisTick: { show: false }, splitLine: { lineStyle: { color: T.grid } },
        axisLabel: { color: T.muted, fontFamily: T.mono, fontSize: 11 },
      },
      series: [{
        type: 'line', data: trendRows.map((s) => [s.start.getTime(), s[metric]]), smooth: 0.25,
        lineStyle: { color: gc, width: 2.5, shadowBlur: 12, shadowColor: gc + '99' }, itemStyle: { color: gc, borderColor: T.surface, borderWidth: 2 },
        areaStyle: { color: fade(gc, 0.3) },
        showSymbol: trendRows.length < 24, symbolSize: 7, emphasis: { scale: 1.8 },
        markLine: showDriver ? {
          symbol: 'none', silent: true, animation: false,
          lineStyle: { color: T.muted, type: [3, 3], width: 1 },
          label: { formatter: 'Driver nuevo', color: T.soft, fontSize: 11, fontFamily: T.sans, position: 'insideEndTop' },
          data: [{ xAxis: driver!.getTime() }],
        } : undefined,
      }],
    };
  }, [trendRows, metric, sum.from, game]); // eslint-disable-line react-hooks/exhaustive-deps

  // ---------- sessions table ----------
  const tableRows = useMemo(() => {
    const rows = sum.sessions.filter((s) => day == null || new Date(s.start.getFullYear(), s.start.getMonth(), s.start.getDate()).getTime() === day);
    return [...rows].reverse();
  }, [sum.sessions, day]);
  const shown = expanded ? tableRows : tableRows.slice(0, 8);

  const delta = sum.prevTotal == null ? null : sum.total - sum.prevTotal;
  const maxShare = sum.perGame[0]?.minutes ?? 1;

  if (SESSIONS.length === 0) {
    return (
      <div>
        <h1 className="h1">Análisis</h1>
        <p className="subline">Todavía no hay sesiones grabadas.</p>
        <Card i={0} className="mt-6" aria-labelledby="empty-title">
          <h2 id="empty-title" className="card-title">Tu primera sesión</h2>
          <p style={{ color: 'var(--soft)', fontSize: 14, maxWidth: 640 }}>
            Abre un juego con el agente de Pulso en marcha. Cuando lleve 15 segundos en primer plano a pantalla completa, la sesión se
            graba sola: FPS, 1% low, temperaturas, ping y cada tirón. Las sesiones de menos de 2 minutos se descartan.
          </p>
        </Card>
      </div>
    );
  }

  return (
    <div>
      <div className="title-row">
        <div>
          <h1 className="h1">Análisis</h1>
          <AnimatePresence mode="wait" initial={false}>
            <motion.p key={days} className="subline" initial={{ opacity: 0, y: 4 }} animate={{ opacity: 1, y: 0 }} exit={{ opacity: 0, y: -4 }} transition={{ duration: 0.22 }}>
              {findingParts.join(' ')}
            </motion.p>
          </AnimatePresence>
        </div>
        <Segmented id="range" label="Periodo" options={RANGES.map((r) => ({ value: r.days, label: r.label }))} value={days} onChange={(v) => { setDays(v); setDay(null); setExpanded(false); }} />
      </div>

      {/* KPI strip: one lit tile per figure, counting up as they arrive */}
      <div className="kpis mt-7 grid-cols-2 md:grid-cols-5">
        <Kpi i={0} tone={T.accent} label="Tiempo jugado">
          <div className="kpi-value"><CountUp value={sum.total} format={(v) => duration(v)} /></div>
          <div className="kpi-delta num">{delta == null ? '—' : <><span style={{ color: delta >= 0 ? 'var(--positive)' : 'var(--negative)' }}>{signed(delta / 60, 1)} h</span> vs {days} días anteriores</>}</div>
          <Spark from={sum.from} />
        </Kpi>
        <Kpi i={1} tone={T.gpu} label="Sesiones">
          <div className="kpi-value"><CountUp value={sum.count} /></div>
          <div className="kpi-delta">en {days} días</div>
        </Kpi>
        <Kpi i={2} tone={T.cpu} label="Media por sesión">
          <div className="kpi-value"><CountUp value={sum.avg} format={(v) => duration(v)} /></div>
          <div className="kpi-delta">por sesión</div>
        </Kpi>
        <Kpi i={3} tone={sum.longest ? gameColor(sum.longest.game) : T.muted} label="Sesión más larga">
          <div className="kpi-value"><CountUp value={sum.longest?.minutes ?? null} format={(v) => duration(v)} /></div>
          <div className="kpi-delta truncate">{sum.longest ? `${gameById[sum.longest.game].name} · ${shortDate(sum.longest.start)}` : '—'}</div>
        </Kpi>
        <Kpi i={4} tone={T.net} label="Racha actual" className="col-span-2 md:col-span-1">
          <div className="kpi-value"><CountUp value={streak} /><span className="unit">{streak === 1 ? 'día' : 'días'}</span></div>
          <div className="kpi-delta">días seguidos jugando</div>
        </Kpi>
      </div>

      <div className="grid grid-cols-12 gap-6 mt-6">
        <Card i={1} tone="frames" className="col-span-12 xl:col-span-7" aria-labelledby="cal-title">
          <div className="card-head">
            <CardTitle id="cal-title">Horas por día</CardTitle>
            <span className="flex items-center gap-1.5 label">
              Menos
              {CAL_PIECES.map((p) => <span key={p.label} title={p.label} style={{ width: 11, height: 11, borderRadius: 2, background: p.color, display: 'inline-block' }} />)}
              Más
            </span>
          </div>
          <EChart option={calendar} height={296} label="Calendario de horas jugadas por día en los últimos seis meses"
            onClick={(p) => { const k = (p.value as number[])[3]; if ((p.value as number[])[2] > 0) setDay((d) => (d === k ? null : k)); }} />
          <div className="label mt-1">Últimos 6 meses; el periodo elegido va a todo color. Pulsa un día para ver sus sesiones.</div>
        </Card>

        <Card i={2} tone="gpu" className="col-span-12 xl:col-span-5" aria-labelledby="rank-title">
          <div className="card-head">
            <CardTitle id="rank-title">Por juego</CardTitle>
            <span className="card-meta">{sum.perGame.length} juegos · {duration(sum.total)}</span>
          </div>
          <ul style={{ listStyle: 'none', margin: 0, padding: 0 }}>
            {sum.perGame.map((g) => {
              const active = g.game.id === game;
              return (
                <motion.li key={g.game.id} layout={!calm} transition={{ type: 'spring', stiffness: 380, damping: 34 }}
                  style={{ '--g': gameColor(g.game.id) } as CSSProperties}>
                  <button type="button" onClick={() => setPicked(g.game.id)} aria-pressed={active}
                    className="w-full text-left rank-row" style={{ background: active ? 'color-mix(in srgb, var(--g) 9%, transparent)' : 'none', border: 0, padding: '8px 10px', margin: '0 -10px', width: 'calc(100% + 20px)', borderRadius: 8, cursor: 'pointer', color: 'inherit', font: 'inherit', transition: 'background .3s' }}>
                    <div className="flex items-center gap-3">
                      <GameChip short={g.game.short} id={g.game.id} icon={g.game.icon} />
                      <span className="relative truncate" style={{ color: active ? 'var(--text)' : 'var(--soft)', fontWeight: active ? 600 : 400 }}>
                        {g.game.name}
                      </span>
                      <span className="ml-auto num" style={{ color: 'var(--text)' }}>{duration(g.minutes)}</span>
                      <span className="num label" style={{ width: 40, textAlign: 'right' }}>{num(g.share * 100)} %</span>
                    </div>
                    <div style={{ marginLeft: 36, marginTop: 7, height: 6, borderRadius: 999, background: '#1c1c23' }}>
                      <motion.div initial={{ width: 0 }} animate={{ width: `${(g.minutes / maxShare) * 100}%`, opacity: active ? 1 : 0.55 }}
                        transition={{ type: 'spring', stiffness: 140, damping: 22 }}
                        style={{ height: 6, borderRadius: 999, background: 'linear-gradient(90deg, color-mix(in srgb, var(--g) 35%, transparent), var(--g))', boxShadow: active ? '0 0 12px color-mix(in srgb, var(--g) 70%, transparent)' : 'none' }} />
                    </div>
                  </button>
                </motion.li>
              );
            })}
            {sum.perGame.length === 0 && <li className="label">No jugaste en este periodo.</li>}
          </ul>
        </Card>

        <Card i={3} tone="cpu" className="col-span-12 lg:col-span-6" aria-labelledby="heat-title">
          <div className="card-head">
            <CardTitle id="heat-title">Cuándo juegas</CardTitle>
            <span className="card-meta">Pico: {WEEK_LONG[peak.d]} de {String(peak.h).padStart(2, '0')}:00 a {String((peak.h + 1) % 24).padStart(2, '0')}:00</span>
          </div>
          <EChart option={heat} height={196} label="Minutos jugados por día de la semana y hora" />
        </Card>

        <Card i={4} tone="net" className="col-span-12 lg:col-span-6" aria-labelledby="trend-title">
          <div className="card-head">
            <CardTitle id="trend-title">Rendimiento · {game ? gameById[game].name : '—'}</CardTitle>
            <Segmented id="metric" label="Métrica" options={[{ value: 'low', label: '1% low' }, { value: 'fps', label: 'FPS medio' }] as const} value={metric} onChange={setMetric} />
          </div>
          <EChart option={trend} height={176} label={`${metric === 'low' ? '1% low' : 'FPS medio'} por sesión de ${game ? gameById[game].name : 'ningún juego'}`} />
          <div className="label mt-1">
            {effect
              ? <>Antes del driver {num(effect.before)} FPS, después {num(effect.after)} FPS · <span style={{ color: effect.change > 0.005 ? 'var(--positive)' : effect.change < -0.005 ? 'var(--negative)' : 'var(--muted)' }} className="num">{signed(effect.change * 100, 1)} %</span></>
              : DRIVER_DAY ? 'Pocas sesiones de este juego para comparar antes y después del driver.' : 'Sin cambio de driver en el historial: cuando actualices el de NVIDIA, aquí verás si mejoró.'}
          </div>
        </Card>
      </div>

      <section className="mt-10" aria-labelledby="ses-title">
        <div className="flex items-baseline justify-between gap-4 flex-wrap">
          <h2 id="ses-title" className="section-title">Sesiones</h2>
          <div className="flex items-center gap-3">
            {day != null && (
              <button type="button" className="btn" onClick={() => setDay(null)} style={{ height: 28 }}>
                {longDate(new Date(day))} <span aria-hidden="true">×</span><span className="sr-only">Quitar filtro de día</span>
              </button>
            )}
            <span className="card-meta">{tableRows.length} sesiones</span>
          </div>
        </div>
        <Card i={5} className="" as="div">
          <div style={{ margin: '-14px -12px -14px', overflowX: 'auto' }}>
          <ul className="show-sm" style={{ listStyle: 'none', margin: 0, padding: 0 }}>
            {shown.map((s) => (
              <li key={s.id}>
                <button type="button" className="srow" onClick={() => openSession(s.id)}>
                  <span className="flex items-center gap-2">
                    <GameChip short={gameById[s.game].short} id={s.game} icon={gameById[s.game].icon} />
                    <span style={{ color: 'var(--text)' }} className="truncate">{gameById[s.game].name}</span>
                    <span className="ml-auto num" style={{ color: 'var(--text)' }}>{duration(s.minutes)}</span>
                  </span>
                  <span className="label num block" style={{ marginTop: 4, paddingLeft: 30 }}>
                    {isoDate(s.start)} {clock(s.start)} · {num(s.fps)} FPS · 1% {num(s.low)} · {num(s.gpuMax)} °C{s.ping == null ? '' : ` · ${num(s.ping)} ms`} · {s.stutters} {s.stutters === 1 ? 'tirón' : 'tirones'}
                  </span>
                </button>
              </li>
            ))}
          </ul>
          <table className="table hide-sm">
            <thead>
              <tr>
                <th>Inicio</th><th>Juego</th><th className="r">Duración</th><th className="r">FPS medio</th><th className="r">1% low</th>
                <th className="r">GPU máx.</th><th className="r">Ping</th><th className="r">Tirones</th>
              </tr>
            </thead>
            <tbody>
              <AnimatePresence initial={false}>
                {shown.map((s, i) => (
                  <motion.tr key={s.id} style={{ '--g': gameColor(s.game) } as CSSProperties} onClick={() => openSession(s.id)} tabIndex={0} onKeyDown={(e) => { if (e.key === 'Enter') openSession(s.id); }}
                    initial={calm ? false : { opacity: 0, x: -8 }} animate={{ opacity: 1, x: 0 }} exit={{ opacity: 0 }}
                    transition={{ duration: 0.3, delay: calm ? 0 : Math.min(i, 12) * 0.025 }}>
                    <td className="num">{isoDate(s.start)} <span className="label">{clock(s.start)}</span></td>
                    <td className="id"><span className="flex items-center gap-2"><GameChip short={gameById[s.game].short} id={s.game} icon={gameById[s.game].icon} />{gameById[s.game].name}</span></td>
                    <td className="r num">{duration(s.minutes)}</td>
                    <td className="r num" style={{ color: 'var(--text)' }}>{num(s.fps)}</td>
                    <td className="r num">{num(s.low)}</td>
                    <td className="r num">{num(s.gpuMax)} °C</td>
                    <td className="r num">{s.ping == null ? <span className="label">—</span> : `${num(s.ping)} ms`}</td>
                    <td className="r num">{s.stutters}</td>
                  </motion.tr>
                ))}
              </AnimatePresence>
            </tbody>
          </table>
          {tableRows.length === 0 && <p className="label" style={{ padding: '12px 0' }}>No hay sesiones en este periodo.</p>}
          {tableRows.length > 8 && (
            <button type="button" className="btn mt-2 mb-2" onClick={() => setExpanded((e) => !e)}>
              {expanded ? 'Ver menos' : `Ver las ${tableRows.length} sesiones`}
            </button>
          )}
          </div>
        </Card>
        <p className="label mt-3">Historial de {SESSIONS.length} sesiones en {DAYS_OF_HISTORY} días. Sin ping en juegos sin conexión.</p>
      </section>
    </div>
  );
}

function Kpi({ i, tone, label, className = '', children }: { i: number; tone: string; label: string; className?: string; children: ReactNode }) {
  const calm = useCalm();
  return (
    <motion.div className={'kpi ' + className} style={{ '--tone': tone } as CSSProperties}
      initial={calm ? false : { opacity: 0, y: 22, scale: 0.95 }} animate={{ opacity: 1, y: 0, scale: 1 }}
      transition={{ type: 'spring', stiffness: 240, damping: 24, delay: calm ? 0 : i * 0.06 }}>
      <div className="label flex items-center gap-2"><span style={{ width: 6, height: 6, borderRadius: 2, background: tone, boxShadow: `0 0 8px ${tone}` }} />{label}</div>
      {children}
    </motion.div>
  );
}

/** Minutes played per day across the chosen period; bars grow in from the left when the period changes. */
function Spark({ from }: { from: Date }) {
  const calm = useCalm();
  const vals: number[] = [];
  for (let d = new Date(from); d <= TODAY; d = new Date(d.getFullYear(), d.getMonth(), d.getDate() + 1)) vals.push(MINUTES_BY_DAY.get(d.getTime()) ?? 0);
  const max = Math.max(1, ...vals);
  const w = 100 / Math.max(1, vals.length);
  return (
    <svg className="spark" viewBox="0 0 100 26" preserveAspectRatio="none" aria-hidden="true" key={vals.length}>
      {vals.map((v, k) => {
        const h = Math.max(1, (v / max) * 26);
        return (
          <motion.rect key={k} x={k * w + w * 0.15} width={w * 0.7} y={26 - h} height={h} rx={0.6}
            fill={v ? T.accent : '#2a2a33'} opacity={v ? 0.45 + (v / max) * 0.55 : 1}
            style={{ transformBox: 'fill-box', transformOrigin: 'bottom' }}
            initial={calm ? false : { scaleY: 0 }} animate={{ scaleY: 1 }}
            transition={{ type: 'spring', stiffness: 260, damping: 22, delay: calm ? 0 : 0.25 + k * (0.6 / vals.length) }} />
        );
      })}
    </svg>
  );
}
