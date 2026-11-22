import { useState, type CSSProperties, type ReactNode } from 'react';
import { AnimatePresence, motion } from 'motion/react';
import { useLive, WINDOW_S, type LiveSnapshot } from '../data/live';
import { LiveLine } from '../charts/LiveLine';
import { Card, CardTitle, Gauge, Meter, Pop, STATUS, StutterFlash, TONE, Ticker, useCalm } from '../components/ui';
import { duration, num } from '../lib/format';
import { RamCard } from './RamCard';

const STUTTER_MS = 25;

function finding(s: LiveSnapshot): string {
  if (!s.game) return 'Pulso empieza a grabar solo cuando un juego lleva 15 s en primer plano a pantalla completa.';
  if (!s.game.recording) return `Detectando ${s.game.name}: la sesión se grabará en unos segundos.`;
  const bound = s.gpuBusy == null ? null : s.gpuBusy < 0.85 ? 'la CPU' : 'la GPU';
  if (s.stutters60 === 0) return `Fluido: ningún tirón en el último minuto.${bound ? ` Limita ${bound}.` : ''}`;
  const e = s.events[0];
  const why = e.cause === 'Sin causa clara' ? 'sin causa clara' : `causa probable: ${e.cause.toLowerCase()}`;
  return `${s.stutters60} ${s.stutters60 === 1 ? 'tirón' : 'tirones'} en el último minuto; el último (${e.ms} ms), ${why}.`;
}

function ago(ms: number) {
  const s = Math.max(0, Math.round(ms / 1000));
  return s < 60 ? `hace ${s} s` : `hace ${Math.floor(s / 60)} min`;
}

/** Smoothness verdict for the last 10 s, in words and in a status colour. */
function verdict(s: LiveSnapshot): { text: string; color: string } | null {
  if (!s.game || s.fps == null) return null;
  const recent = s.events.some((e) => s.now - e.at < 10_000);
  if (recent) return { text: 'Tirones', color: STATUS.neg };
  if (s.pacing != null && s.pacing < 0.95) return { text: 'Irregular', color: STATUS.warn };
  return { text: 'Fluido', color: STATUS.pos };
}

export function Live() {
  const s = useLive();
  const calm = useCalm();
  const [hover, setHover] = useState<number | null>(null);
  const g = s.game;
  const elapsedMin = g ? (s.now - g.sessionStart) / 60000 : 0;
  const cpuBound = s.gpuBusy != null && s.gpuBusy < 0.85;
  const hoverMs = hover != null ? s.chart.y[hover] : null;
  const hoverAt = hover != null ? s.chart.x[hover] - s.chart.x[s.chart.x.length - 1] : null;
  const text = finding(s);
  const v = verdict(s);
  const cpuAvg = s.cpu.cores.length ? s.cpu.cores.reduce((t, c) => t + c, 0) / s.cpu.cores.length : null;

  return (
    <div className="live">
      <StutterFlash id={s.events[0]?.id} />
      <div className="live-title">
        <AnimatePresence mode="wait" initial={false}>
          <motion.h1
            key={g?.name ?? 'none'} className="h1 live-h1"
            initial={{ opacity: 0, y: 12, filter: 'blur(6px)' }} animate={{ opacity: 1, y: 0, filter: 'blur(0px)' }} exit={{ opacity: 0, y: -8, filter: 'blur(6px)' }}
            transition={{ duration: 0.4, ease: [0.22, 1, 0.36, 1] }}
          >
            {g ? <span className="grad-text" style={{ '--tone': TONE.frames } as CSSProperties}>{g.name}</span> : 'En vivo'}
          </motion.h1>
        </AnimatePresence>
        <RecState s={s} elapsedMin={elapsedMin} />
        {s.net.server && <span className="label num">servidor {s.net.server}</span>}
        <AnimatePresence mode="wait" initial={false}>
          <motion.p key={text} className="live-finding" title={text} initial={{ opacity: 0, y: 6 }} animate={{ opacity: 1, y: 0 }} exit={{ opacity: 0, y: -6 }} transition={{ duration: 0.28 }}>
            {text}
          </motion.p>
        </AnimatePresence>
      </div>

      <div className="live-grid">
        {/* The screen's question: is it smooth right now? */}
        <Card i={0} tone="frames" className="area-ft flex flex-col" aria-labelledby="ft-title">
          <div className="card-head">
            <CardTitle id="ft-title">Frametime</CardTitle>
            <span className="card-meta num">
              {hoverMs != null && hoverAt != null ? `${num(hoverAt, 1)} s · ${num(hoverMs, 1)} ms` : `Últimos ${WINDOW_S} s · cada frame`}
            </span>
          </div>
          <div className="ft-figs flex flex-wrap items-end gap-x-8 gap-y-3 mb-2">
            <div className="flex items-end gap-3">
              <div>
                <div className="label">FPS</div>
                <div className="num fps-hero"><Ticker value={s.fps} /></div>
              </div>
              <AnimatePresence mode="wait" initial={false}>
                {v && (
                  <motion.span
                    key={v.text} className="status" style={{ color: v.color, marginBottom: 6 }}
                    initial={{ opacity: 0, scale: 0.8 }} animate={{ opacity: 1, scale: 1 }} exit={{ opacity: 0, scale: 0.8 }}
                    transition={{ type: 'spring', stiffness: 420, damping: 24 }}
                  >
                    <span className="beacon" />{v.text}
                  </motion.span>
                )}
              </AnimatePresence>
            </div>
            <Fig label="1% low" value={s.low1} unit="FPS" ratio={s.fps && s.low1 ? s.low1 / s.fps : null} />
            <Fig label="0,1% low" value={s.low01} unit="FPS" ratio={s.fps && s.low01 ? s.low01 / s.fps : null} />
            <Fig label="Frametime medio" value={s.frametime} decimals={2} unit="ms" />
            <div className="fig-latency"><Fig label="Latencia" value={s.latency} decimals={1} unit="ms" /></div>
          </div>
          <div className="chart-fill" style={{ '--h': '230px' } as CSSProperties}>
            {g && s.chart.x.length > 1 ? (
              <LiveLine
                x={s.chart.x} y={s.chart.y} color={TONE.frames}
                threshold={STUTTER_MS} windowS={WINDOW_S} yFloor={5} yUnit="ms" onHover={setHover}
                label="Tiempo de cada frame en los últimos 10 segundos, en milisegundos"
              />
            ) : (
              <EmptyTrace text={g ? 'Esperando frames…' : 'Abre un juego y aquí verás el tiempo de cada frame, en directo.'} />
            )}
          </div>
          <div className="flex items-center gap-5 mt-1 label" style={{ fontSize: 12 }}>
            <span className="flex items-center gap-2"><span style={{ width: 14, height: 2, borderRadius: 2, background: TONE.frames, display: 'inline-block', boxShadow: `0 0 6px ${TONE.frames}` }} />Tiempo por frame</span>
            <span className="flex items-center gap-2"><span className="dot" style={{ color: 'var(--negative)', width: 8, height: 8 }} />Tirón (más de {STUTTER_MS} ms)</span>
          </div>
        </Card>

        {/* Why: bottleneck, pacing and the stutters with their probable cause */}
        <Card i={1} tone="why" className="area-why flex flex-col" aria-labelledby="why-title">
          <div className="card-head">
            <CardTitle id="why-title">Por qué</CardTitle>
            <span className="card-meta">Último minuto</span>
          </div>
          <div className="flex items-baseline justify-between gap-3">
            <span className="label">Cuello de botella</span>
            <span className="num label">GPU <Ticker value={s.gpuBusy == null ? null : s.gpuBusy * 100} /> %</span>
          </div>
          <AnimatePresence mode="wait" initial={false}>
            <motion.div
              key={s.gpuBusy == null ? 'none' : cpuBound ? 'cpu' : 'gpu'}
              initial={{ opacity: 0, x: -12 }} animate={{ opacity: 1, x: 0 }} exit={{ opacity: 0, x: 12 }} transition={{ duration: 0.25 }}
              style={{ fontSize: 20, lineHeight: '28px', fontWeight: 700, color: s.gpuBusy == null ? 'var(--muted)' : cpuBound ? TONE.cpu : TONE.gpu }}
            >
              {s.gpuBusy == null ? '—' : `Limita la ${cpuBound ? 'CPU' : 'GPU'}`}
            </motion.div>
          </AnimatePresence>
          <Tug share={s.gpuBusy} />
          <div className="flex justify-between label mt-1" style={{ fontSize: 12 }}><span>esperando a la CPU</span><span>GPU ocupada</span></div>

          <div className="flex items-baseline justify-between mt-4" title="Frames a menos de un 25 % del tiempo mediano, últimos 10 s">
            <div className="label">Ritmo de frames</div>
            <span className="num" style={{ color: 'var(--soft)' }}><Ticker value={s.pacing == null ? null : s.pacing * 100} decimals={1} /> % estables</span>
          </div>
          <div className="mt-2"><Meter value={(s.pacing ?? 0) * 100} max={100} color={s.pacing != null && s.pacing < 0.95 ? STATUS.warn : STATUS.pos} label="Frames dentro de un 25 % del frametime mediano" /></div>

          <div className="flex items-baseline justify-between mt-4">
            <div className="label">Tirones</div>
            <Pop value={g ? s.stutters60 : '—'} color={STATUS.neg} className="num" style={{ fontSize: 22, lineHeight: '28px', fontWeight: 700 }} />
          </div>
          <ul className="why-list mt-1 flex-1 min-h-0 overflow-hidden" style={{ listStyle: 'none', padding: 0, margin: 0 }}>
            <AnimatePresence initial={false}>
              {s.events.slice(0, 4).map((e) => (
                <motion.li
                  key={e.id} layout={!calm}
                  initial={calm ? false : { opacity: 0, x: 24, scale: 0.96, backgroundColor: 'rgba(255,93,122,0.22)' }}
                  animate={{ opacity: 1, x: 0, scale: 1, backgroundColor: 'rgba(255,93,122,0)' }}
                  exit={{ opacity: 0, x: -16 }}
                  transition={{ type: 'spring', stiffness: 360, damping: 28, backgroundColor: { duration: 1.8 } }}
                  style={{ borderTop: '1px solid var(--rule)', padding: '7px 8px', margin: '0 -8px', borderRadius: 8 }}
                  title={e.detail}
                >
                  <div className="flex items-center justify-between gap-3">
                    <span className="flex items-center gap-2 min-w-0">
                      <span className="pill pill-neg num">{e.ms} ms</span>
                      <span className="truncate" style={{ color: 'var(--text)', fontWeight: 500 }}>{e.cause}</span>
                    </span>
                    <span className="label num" style={{ flex: 'none', fontSize: 12 }}>{ago(s.now - e.at)}</span>
                  </div>
                  <div className="ev-detail label truncate" style={{ marginTop: 2, fontSize: 12 }}>{e.detail}</div>
                </motion.li>
              ))}
            </AnimatePresence>
            {s.events.length === 0 && (
              <li className="label flex items-center gap-2" style={{ borderTop: '1px solid var(--rule)', paddingTop: 8 }}>
                {g && <span className="dot" style={{ color: STATUS.pos }} />}
                {g ? 'Ningún tirón todavía.' : 'Sin juego, sin tirones que vigilar.'}
              </li>
            )}
          </ul>
        </Card>

        <Card i={2} tone="net" className="area-net flex flex-col" aria-labelledby="net-title">
          <div className="card-head">
            <CardTitle id="net-title">Red</CardTitle>
            <span className="card-meta num">{s.net.target === 'game' ? `servidor ${s.net.targetName}` : s.net.targetName}</span>
          </div>
          <PingHero ping={s.net.ping} target={s.net.target} />
          <div className="grid grid-cols-4 gap-2 mt-2">
            <Fig label="Router" value={s.net.gatewayPing} unit="ms" small />
            <Fig label="Internet" value={s.net.internetPing} unit="ms" small />
            <Fig label="Jitter" value={s.net.jitter} decimals={1} unit="ms" small />
            <Fig label="Pérdida" value={s.net.loss} decimals={1} unit="%" small />
          </div>
          {s.net.server && !s.net.serverAnswersPing && (
            <p className="label truncate" style={{ margin: '6px 0 0', fontSize: 12 }} title={`El servidor del juego (${s.net.server}) no responde a ping; se muestra 1.1.1.1.`}>
              El servidor ({s.net.server}) no responde a ping: se muestra 1.1.1.1
            </p>
          )}
          <div className="chart-fill mt-2" style={{ '--h': '130px' } as CSSProperties}>
            <LiveLine
              x={s.net.history.map((_, i) => i - (s.net.history.length - 1))} y={s.net.history} color={TONE.net}
              threshold={80} windowS={60} yFloor={40} yUnit="ms"
              label="Ping en los últimos 60 segundos"
            />
          </div>
        </Card>

        <Card i={3} tone="gpu" className="area-gpu flex flex-col" aria-labelledby="gpu-title">
          <div className="card-head">
            <CardTitle id="gpu-title">GPU</CardTitle>
            <span className="card-meta">{s.gpu.name?.replace('NVIDIA GeForce ', '') ?? '—'}</span>
          </div>
          <div className="flex-1 grid grid-cols-3 gap-1 justify-items-center content-center gauges">
            <Gauge value={s.gpu.temp} max={100} unit="°C" label="Temperatura" color={TONE.gpu} warn={80} crit={87} size={132} />
            <Gauge value={s.gpu.load} max={100} unit="%" label="Carga" color={TONE.gpu} size={132} />
            <Gauge value={s.gpu.vram} max={s.gpu.vramTotal ?? 16} unit="GB" decimals={1} label={s.gpu.vramTotal ? `VRAM de ${num(s.gpu.vramTotal)}` : 'VRAM'} color={TONE.gpu}
              warn={s.gpu.vramTotal ? s.gpu.vramTotal * 0.9 : undefined} crit={s.gpu.vramTotal ? s.gpu.vramTotal * 0.95 : undefined} size={132} />
          </div>
          <div>
            <Rows rows={[
              ['Punto caliente', <><Ticker value={s.gpu.hotspot} /> °C</>],
              ['Reloj', <><Ticker value={s.gpu.clock} /> MHz</>],
              ['Límite activo', s.gpu.limit ? <span className={'pill ' + (s.gpu.limit === 'Ninguno' ? 'pill-neutral' : 'pill-warn')}>{s.gpu.limit}</span> : <span className="label">—</span>],
            ]} />
            <Bar label="Consumo" value={s.gpu.power} max={s.gpu.powerLimit} unit="W" color={TONE.gpu} />
          </div>
        </Card>

        <Card i={4} tone="cpu" className="area-cpu flex flex-col" aria-labelledby="cpu-title">
          <div className="card-head">
            <CardTitle id="cpu-title">CPU</CardTitle>
            <span className="card-meta">{s.cpu.name?.replace('AMD ', '') ?? '—'}</span>
          </div>
          <div className="flex-1 grid grid-cols-3 gap-1 justify-items-center content-center gauges">
            <Gauge value={s.cpu.temp} max={100} unit="°C" label={s.cpu.temp == null && !s.agent.elevated ? 'requiere admin.' : 'Temperatura'} color={TONE.cpu} warn={80} crit={87} decimals={0} size={132} />
            <Gauge value={cpuAvg} max={100} unit="%" label="Carga media" color={TONE.cpu} size={132} />
            <Gauge value={s.cpu.power} max={162} unit="W" label={s.cpu.power == null && !s.agent.elevated ? 'requiere admin.' : 'Consumo'} color={TONE.cpu} size={132} />
          </div>
          <div>
            <CcdMap cores={s.cpu.cores} ccds={s.cpu.ccds} vcache={s.cpu.vcacheCcd} gameCcd={s.game ? s.cpu.gameCcd : null} />
            <CcdVerdict s={s} />
          </div>
        </Card>

        <RamCard s={s} i={5} />
      </div>
    </div>
  );
}

/** Recording state as a beacon: red and rippling while a session is being written. */
function RecState({ s, elapsedMin }: { s: LiveSnapshot; elapsedMin: number }) {
  const g = s.game;
  const [text, color] = !g ? ['En espera', 'var(--muted)'] : g.recording ? [`Grabando · ${duration(elapsedMin)}`, STATUS.neg] : ['Detectando…', STATUS.warn];
  return (
    <AnimatePresence mode="wait" initial={false}>
      <motion.span key={!g ? 'idle' : g.recording ? 'rec' : 'detect'} className="status" style={{ color }}
        initial={{ opacity: 0, y: -6 }} animate={{ opacity: 1, y: 0 }} exit={{ opacity: 0, y: 6 }} transition={{ duration: 0.25 }}>
        <span className={'beacon' + (g ? '' : ' still')} />
        <span className="num" style={{ letterSpacing: '.04em' }}>{text}</span>
      </motion.span>
    </AnimatePresence>
  );
}

/** GPU-busy share as a marker gliding between "waiting for the CPU" (left) and "GPU busy" (right). */
function Tug({ share }: { share: number | null }) {
  const p = share == null ? 0.5 : Math.max(0, Math.min(1, share));
  return (
    <div className="relative mt-3" style={{ height: 12 }} role="meter" aria-label="Parte de cada frame en la que la GPU está ocupada" aria-valuemin={0} aria-valuemax={100} aria-valuenow={share == null ? undefined : Math.round(p * 100)}>
      <div className="absolute inset-x-0" style={{ top: 3, height: 6, borderRadius: 999, background: `linear-gradient(90deg, ${TONE.cpu}, #2a2a33 50%, ${TONE.gpu})`, opacity: 0.55 }} />
      <div className="absolute" style={{ left: '85%', top: 0, bottom: 0, width: 1, background: 'rgba(255,255,255,.25)' }} title="85 %: por debajo limita la CPU" />
      <motion.div
        className="absolute" initial={false} animate={{ left: `${p * 100}%`, opacity: share == null ? 0 : 1 }}
        transition={{ type: 'spring', stiffness: 140, damping: 18 }}
        style={{ top: -1, width: 14, height: 14, marginLeft: -7, borderRadius: '50%', background: '#fff', boxShadow: `0 0 0 3px ${p < 0.85 ? TONE.cpu : TONE.gpu}, 0 0 16px ${p < 0.85 ? TONE.cpu : TONE.gpu}` }}
      />
    </div>
  );
}

function PingHero({ ping, target }: { ping: number | null; target: 'game' | 'internet' }) {
  const q = ping == null ? 0 : ping < 30 ? 4 : ping < 60 ? 3 : ping < 100 ? 2 : 1;
  const [word, color] = q === 4 ? ['Excelente', STATUS.pos] : q === 3 ? ['Bueno', TONE.net] : q === 2 ? ['Alto', STATUS.warn] : q === 1 ? ['Muy alto', STATUS.neg] : ['—', 'var(--muted)'];
  return (
    <div className="flex items-end justify-between gap-4">
      <div>
        <div className="label">{target === 'game' ? 'Ping al servidor' : 'Ping a internet'}</div>
        <div className="num" style={{ fontSize: 34, lineHeight: '40px', fontWeight: 700, letterSpacing: '-0.03em', textShadow: '0 0 28px rgba(184,227,90,.3)' }}>
          <Ticker value={ping} /><span className="unit">ms</span>
        </div>
      </div>
      <div className="flex items-center gap-3" style={{ marginBottom: 8 }}>
        <span style={{ color, fontWeight: 600, fontSize: 13 }}>{word}</span>
        <span className="bars" style={{ '--q': color } as CSSProperties} aria-hidden="true">
          {[6, 10, 14, 18].map((h, i) => <i key={h} className={i < q ? 'on' : ''} style={{ height: h }} />)}
        </span>
      </div>
    </div>
  );
}

function EmptyTrace({ text }: { text: string }) {
  return (
    <div className="empty-pulse label grid place-items-center text-center" style={{ height: '100%', minHeight: 120, borderRadius: 10, background: 'radial-gradient(60% 80% at 50% 50%, rgba(91,156,255,.07), transparent)', boxShadow: '0 0 0 1px var(--border) inset' }}>
      <svg viewBox="0 0 600 120" preserveAspectRatio="none" style={{ position: 'absolute', inset: '30px 0', width: '100%', height: 'calc(100% - 60px)', opacity: 0.55 }} aria-hidden="true">
        <path d="M0 70 H210 L232 70 L248 22 L268 108 L284 52 L296 70 H600" fill="none" stroke={TONE.frames} strokeWidth="2" vectorEffect="non-scaling-stroke" style={{ filter: `drop-shadow(0 0 6px ${TONE.frames})` }} />
      </svg>
      <span style={{ position: 'relative', fontSize: 14, color: 'var(--soft)', maxWidth: 360, padding: 16 }}>{text}</span>
    </div>
  );
}

function CcdVerdict({ s }: { s: LiveSnapshot }) {
  const { gameCcd, vcacheCcd, ccds } = s.cpu;
  if (ccds < 2) return null;
  let text: string, pill: ReactNode = null;
  if (!s.game) text = 'Sin juego: carga repartida';
  else if (gameCcd == null) text = `${s.game.exe} reparte la carga entre los dos CCD`;
  else {
    text = `${s.game.exe} corre sobre todo en el CCD${gameCcd}${gameCcd === vcacheCcd ? ' (V-Cache)' : ''}`;
    if (vcacheCcd != null) pill = gameCcd === vcacheCcd
      ? <span className="pill pill-pos"><span className="dot" />Correcto</span>
      : <span className="pill pill-warn"><span className="dot" />Sin V-Cache</span>;
  }
  return (
    <div className="flex items-center justify-between gap-3 mt-2">
      <span className="truncate" style={{ color: 'var(--text)', fontSize: 13 }} title={text}>{text}</span>
      {pill}
    </div>
  );
}

function Fig({ label, value, unit, decimals = 0, small, ratio }: { label: string; value: number | null; unit: string; decimals?: number; small?: boolean; ratio?: number | null }) {
  return (
    <div className="min-w-0">
      <div className="label truncate">{label}</div>
      <div style={{ fontSize: small ? 16 : 22, lineHeight: '30px', fontWeight: 500 }} className="whitespace-nowrap">
        <Ticker value={value} decimals={decimals} /><span className="unit">{unit}</span>
      </div>
      {ratio !== undefined && (
        <div style={{ width: 72, height: 3, borderRadius: 3, background: 'var(--raised)', marginTop: 4, overflow: 'hidden' }} title="Respecto a los FPS medios">
          <motion.div initial={{ scaleX: 0 }} animate={{ scaleX: ratio ?? 0 }} transition={{ type: 'spring', stiffness: 120, damping: 20 }}
            style={{ height: '100%', transformOrigin: 'left', background: (ratio ?? 0) < 0.5 ? STATUS.warn : TONE.frames, borderRadius: 3 }} />
        </div>
      )}
    </div>
  );
}

function Rows({ rows }: { rows: [string, ReactNode][] }) {
  return (
    <dl style={{ margin: '8px 0 0' }}>
      {rows.map(([k, v]) => (
        <div key={k} className="flex items-center justify-between" style={{ height: 30, borderTop: '1px solid var(--rule)' }}>
          <dt className="label" style={{ fontSize: 13 }}>{k}</dt>
          <dd className="num" style={{ margin: 0 }}>{v}</dd>
        </div>
      ))}
    </dl>
  );
}

function Bar({ label, value, max, unit, decimals = 0, color, warn }: { label: string; value: number | null; max: number | null; unit: string; decimals?: number; color: string; warn?: boolean }) {
  return (
    <div style={{ marginTop: 8 }}>
      <div className="flex justify-between" style={{ marginBottom: 5 }}>
        <span className="label" style={{ fontSize: 13 }}>{label}</span>
        <span className="num"><Ticker value={value} decimals={decimals} /> <span className="label">{max != null ? `/ ${num(max)} ${unit}` : unit}</span></span>
      </div>
      <Meter value={value ?? 0} max={max ?? Math.max(1, value ?? 1)} color={warn ? STATUS.warn : color} label={`${label}: ${num(value, decimals)}${max != null ? ` de ${num(max)}` : ''} ${unit}`} />
    </div>
  );
}

/** Signature element: per-core load, split by CCD on dual-CCD Ryzen (the X3D's V-Cache CCD marked, the game's CCD lit). */
function CcdMap({ cores, ccds, vcache, gameCcd }: { cores: number[]; ccds: number; vcache: number | null; gameCcd: number | null }) {
  if (cores.length === 0) return <div className="label" style={{ height: 56 }}>Sin datos de carga por núcleo.</div>;
  const size = ccds === 2 ? Math.ceil(cores.length / 2) : cores.length;
  const groups = ccds === 2 ? [0, 1] : [0];
  const avg = (gi: number) => Math.round(cores.slice(gi * size, gi * size + size).reduce((t, v) => t + v, 0) / size);
  const title = (gi: number) => ccds === 2 ? `CCD${gi} · ${vcache === gi ? 'V-Cache' : vcache != null ? 'frecuencia' : `${size} núcleos`}` : `${cores.length} núcleos`;
  return (
    <div className={'mt-2 ' + (ccds === 2 ? 'grid grid-cols-2 gap-4' : '')} role="img" aria-label={`Carga por núcleo. ${groups.map((gi) => `${title(gi)} media ${avg(gi)} %`).join('. ')}`}>
      {groups.map((gi) => {
        const lit = gameCcd === gi;
        return (
          <div className="min-w-0" key={gi} style={{ padding: 8, margin: -8, borderRadius: 10, transition: 'background .4s, box-shadow .4s', background: lit ? 'rgba(63,213,224,.06)' : 'transparent', boxShadow: lit ? '0 0 0 1px rgba(63,213,224,.25) inset' : 'none' }}>
            <div className="flex justify-between gap-2 label whitespace-nowrap" style={{ marginBottom: 6, fontSize: 12 }}>
              <span className="truncate" style={{ color: vcache === gi ? TONE.cpu : 'var(--soft)', fontWeight: vcache === gi ? 600 : 400 }}>{title(gi)}</span><span className="num" style={{ flex: 'none' }}>{avg(gi)} %</span>
            </div>
            <div className="grid gap-[3px]" style={{ gridTemplateColumns: `repeat(${Math.min(size, 16)}, minmax(0, 1fr))` }}>
              {cores.slice(gi * size, gi * size + size).map((v, i) => (
                <div key={i} title={`Núcleo ${gi * size + i}: ${Math.round(v)} %`} style={{ height: 32, borderRadius: 3, background: '#191920', position: 'relative', overflow: 'hidden' }}>
                  <motion.div
                    initial={{ scaleY: 0 }}
                    animate={{ scaleY: Math.max(0.02, v / 100) }}
                    transition={{ type: 'spring', stiffness: 140, damping: 20 }}
                    style={{
                      position: 'absolute', inset: 0, transformOrigin: 'bottom', borderRadius: 2,
                      background: `linear-gradient(to top, rgba(63,213,224,.25), rgba(63,213,224,${0.45 + (v / 100) * 0.55}))`,
                      boxShadow: v > 70 ? '0 -2px 10px rgba(63,213,224,.6)' : 'none',
                    }}
                  />
                </div>
              ))}
            </div>
          </div>
        );
      })}
    </div>
  );
}
