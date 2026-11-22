import type { CSSProperties, ReactNode } from 'react';
import { motion } from 'motion/react';
import type { LiveSnapshot, RamInfo, RamModule } from '../data/live';
import { LiveLine } from '../charts/LiveLine';
import { Card, CardTitle, Gauge, Meter, STATUS, TONE, Ticker } from '../components/ui';
import { num, signed } from '../lib/format';

const NAMES: Record<string, string> = { 'Memory Compression': 'Compresión de memoria (Windows)', 'MsMpEng.exe': 'Microsoft Defender' };
const pretty = (n: string) => NAMES[n] ?? n.replace(/\.exe$/i, '');

/** Memory: how full, what it is made of, what is using it, how it has moved, and whether the kit runs at its speed. */
export function RamCard({ s, i }: { s: LiveSnapshot; i: number }) {
  const r = s.ram;
  const total = r.total ?? null;
  const mods = r.modules;
  const kit = summarizeModules(mods);
  const hist = r.history;

  // Task Manager's split: in use, modified, standby (cache), free. They add up to the installed total.
  const parts = [
    { key: 'used', label: 'En uso', v: r.used, color: TONE.ram, hint: 'Programas y Windows' },
    { key: 'mod', label: 'Modificada', v: r.modified, color: '#b25aa0', hint: 'Por escribir a disco' },
    { key: 'standby', label: 'En caché', v: r.standby, color: '#6b3b62', hint: 'Libre si alguien la pide' },
    { key: 'free', label: 'Libre', v: r.free, color: '#2a2a33', hint: 'Sin usar' },
  ];
  const sum = parts.reduce((t, p) => t + (p.v ?? 0), 0) || 1;
  const faults = r.hardFaults;
  const gameFaults = r.game?.hardFaults ?? null;

  return (
    <Card i={i} tone="ram" className="area-ram flex flex-col" aria-labelledby="ram-title">
      <div className="card-head">
        <CardTitle id="ram-title">Memoria</CardTitle>
        <span className="card-meta">{kit.line ?? (total ? `${num(total)} GB` : '—')}</span>
      </div>

      <div className="ram-body flex-1 min-h-0">
        {/* How full */}
        <div className="flex flex-col items-center min-w-0 min-h-0">
          <div className="w-full flex-1 flex items-center justify-center gauges"><Gauge value={r.used} max={total ?? 32} unit="GB" decimals={1} size={140} label={total ? `en uso de ${num(total)} GB` : 'en uso'} color={TONE.ram}
            warn={total ? total * 0.85 : undefined} crit={total ? total * 0.95 : undefined} /></div>
          <div className="w-full mt-1">
            <Line k="Disponible" v={<><Ticker value={r.available} decimals={1} /> GB</>} />
            <Line k="Comprometida" v={<><Ticker value={r.commit} decimals={0} /> <span className="label">/ {num(r.commitLimit, 0)} GB</span></>}
              title="Memoria que los programas han reservado (RAM + archivo de paginación). Si llega al límite, Windows cierra programas o falla." />
            {r.commit != null && r.commitLimit != null && (
              <div className="mt-1"><Meter value={r.commit} max={r.commitLimit} color={r.commit / r.commitLimit > 0.9 ? STATUS.warn : TONE.ram} label="Memoria comprometida respecto al límite" /></div>
            )}
          </div>
        </div>

        {/* What it is made of, and how it moved */}
        <div className="flex flex-col min-w-0 min-h-0">
          <div className="flex w-full overflow-hidden" style={{ height: 12, borderRadius: 999, gap: 2, background: 'var(--surface)' }} role="img"
            aria-label={parts.map((p) => `${p.label} ${num(p.v, 1)} GB`).join(', ')}>
            {parts.map((p) => (
              <motion.div key={p.key} initial={{ flexGrow: 0 }} animate={{ flexGrow: (p.v ?? 0) / sum }} transition={{ type: 'spring', stiffness: 90, damping: 20 }}
                style={{ flexBasis: 0, minWidth: p.v ? 3 : 0, background: p.color, boxShadow: p.key === 'used' ? `0 0 12px ${TONE.ram}88` : 'none' }} title={`${p.label}: ${num(p.v, 1)} GB`} />
            ))}
          </div>
          <div className="ram-legend grid grid-cols-2 gap-x-3 gap-y-1 mt-2">
            {parts.map((p) => (
              <div key={p.key} className="flex items-center justify-between gap-2 min-w-0" title={p.hint}>
                <span className="flex items-center gap-2 label truncate" style={{ fontSize: 12 }}><span style={{ width: 8, height: 8, borderRadius: 2, background: p.color, flex: 'none', boxShadow: p.key === 'free' ? '0 0 0 1px #44444f inset' : 'none' }} />{p.label}</span>
                <span className="num" style={{ fontSize: 13 }}><Ticker value={p.v} decimals={1} /></span>
              </div>
            ))}
          </div>
          <div className="ram-chart flex flex-wrap items-baseline justify-between gap-x-3 mt-2">
            <span className="label" style={{ fontSize: 12 }}>Últimos 2 min</span>
            <span className="label num" style={{ fontSize: 12 }} title="Páginas que Windows tuvo que leer del disco porque no estaban en RAM. Con un juego abierto, si sube, hay tirones.">
              Fallos duros <span style={{ color: (faults ?? 0) >= 300 ? STATUS.warn : 'var(--text)' }}><Ticker value={faults} /></span>/s
              {gameFaults != null && <> · juego <span style={{ color: gameFaults >= 300 ? STATUS.warn : 'var(--text)' }}><Ticker value={gameFaults} /></span>/s</>}
            </span>
          </div>
          <div className="ram-chart chart-fill" style={{ '--h': '110px' } as CSSProperties}>
            <LiveLine
              x={hist.map((_, k) => k - (hist.length - 1))} y={hist} color={TONE.ram}
              threshold={total ? total * 0.9 : undefined} windowS={120} yFloor={total ?? 32} yUnit="GB"
              label="RAM en uso en los últimos 2 minutos"
            />
          </div>
        </div>

        {/* The game's own memory: the part that matters while playing */}
        <GameMem r={r} total={total} />
      </div>

      {/* The modules, and whether they run at the speed on the box */}
      {mods.length > 0 && (
        <div className="flex items-center gap-2 mt-2 min-w-0" style={{ borderTop: '1px solid var(--rule)', paddingTop: 8 }}>
          <span className="label num truncate" style={{ fontSize: 12 }} title={mods.map((m) => `${m.slot}: ${num(m.gb)} GB ${m.type ?? ''} a ${num(m.configuredSpeed)} MT/s`).join(' · ')}>
            {kit.maker ? `${kit.maker} ` : ''}{kit.part ?? ''}{kit.kitSpeed ? ` · kit de ${num(kit.kitSpeed)} MT/s` : ''}
          </span>
          <span className="ml-auto" style={{ flex: 'none' }}>
            {kit.slow
              ? <span className="pill pill-warn" title={`Tu kit es de ${num(kit.kitSpeed)} MT/s pero funciona a ${num(kit.speed)} MT/s. Activa el perfil EXPO (o XMP) en la BIOS: en un Ryzen 7000 suele subir los 1% low en juegos que dependen de la CPU.`}>
                  <span className="dot" />EXPO desactivado: va a {num(kit.speed)} MT/s, actívalo en la BIOS
                </span>
              : kit.ok ? <span className="pill pill-pos"><span className="dot" />A su velocidad · {num(kit.speed)} MT/s</span> : null}
          </span>
        </div>
      )}
    </Card>
  );
}

function Line({ k, v, title }: { k: string; v: ReactNode; title?: string }) {
  return (
    <div className="flex items-center justify-between gap-2 min-w-0" style={{ height: 28, borderTop: '1px solid var(--rule)', fontSize: 13 }} title={title}>
      <span className="label truncate">{k}</span>
      <span className="num whitespace-nowrap">{v}</span>
    </div>
  );
}

function summarizeModules(mods: RamModule[]) {
  if (mods.length === 0) return { line: null as string | null, slow: false, ok: false, speed: null as number | null, kitSpeed: null as number | null, part: null as string | null, maker: null as string | null };
  const sizes = [...new Set(mods.map((m) => m.gb))];
  const type = mods[0].type ?? '';
  const speed = Math.min(...mods.map((m) => m.configuredSpeed ?? Infinity));
  const kitSpeed = mods[0].kitSpeed;
  const sp = Number.isFinite(speed) ? speed : null;
  const line = `${sizes.length === 1 ? `${mods.length} × ${num(sizes[0])} GB` : mods.map((m) => `${num(m.gb)}`).join(' + ') + ' GB'} ${type}${sp ? ` · ${num(sp)} MT/s` : ''}`;
  const slow = sp != null && kitSpeed != null && sp < kitSpeed - 100;
  const ok = sp != null && kitSpeed != null && !slow;
  return { line, slow, ok, speed: sp, kitSpeed, part: mods[0].part, maker: mods[0].maker };
}

/**
 * The game's memory, while playing: how much it uses and whether it keeps growing, whether it is reading pages back
 * from disk (hard faults), what the rest of the PC takes, and, only when memory is getting tight, who to close.
 */
function GameMem({ r, total }: { r: RamInfo; total: number | null }) {
  const g = r.game;
  if (!g) {
    return (
      <div className="flex flex-col min-w-0 min-h-0">
        <div className="label">Juego</div>
        <p style={{ margin: '6px 0 0', fontSize: 13, color: 'var(--soft)' }}>
          Sin juego. Al jugar verás aquí cuánta RAM usa, si va creciendo y si le falta memoria.
        </p>
      </div>
    );
  }
  const hf = g.hardFaults;
  const [hfWord, hfColor] = hf == null ? ['—', 'var(--muted)'] : hf >= 300 ? ['Paginando', STATUS.neg] : hf >= 50 ? ['Leyendo del disco', STATUS.warn] : ['Sin paginar', STATUS.pos];
  const usedShare = total && r.used != null ? r.used / total : 0;
  const tight = usedShare >= 0.85 || (r.commit != null && r.commitLimit ? r.commit / r.commitLimit > 0.9 : false);
  const other = r.topOther;
  const blame = other != null && other.gb >= 0.5 && (tight || (hf ?? 0) >= 100);
  const rest = r.used != null && g.gb != null ? r.used - g.gb : null;
  // Growth over the last 10 minutes (after the first 10, when loading is over).
  const h = g.history;
  const per = Math.max(1, Math.round(600 / g.step));
  const delta = h.length > per * 2 ? h[h.length - 1] - h[h.length - 1 - per] : null;
  const growing = delta != null && delta >= 0.5;

  return (
    <div className="flex flex-col min-w-0 min-h-0">
      <div className="flex items-baseline justify-between gap-2">
        <span className="label">Juego</span>
        <span className="label truncate" style={{ fontSize: 12 }}>{pretty(g.name)}</span>
      </div>
      <div className="flex items-end gap-3">
        <div className="num" style={{ fontSize: 26, lineHeight: '32px', fontWeight: 700 }}>
          <Ticker value={g.gb} decimals={2} /><span className="unit">GB</span>
        </div>
        <span className="label num whitespace-nowrap" style={{ fontSize: 12, paddingBottom: 4 }}>pico {num(g.peak, 1)} GB</span>
      </div>
      <MiniSpark values={h} color={TONE.frames} />
      <div className="label" style={{ fontSize: 12 }}>
        {delta == null ? 'Desde que empezó la partida' : (
          <><span className="num" style={{ color: growing ? STATUS.warn : 'var(--text)' }}>{signed(delta, 2)} GB</span> en los últimos 10 min{growing ? ': no deja de crecer' : ''}</>
        )}
      </div>
      <Line k="Fallos duros" title="Páginas que el juego tuvo que leer del disco. Al cargar zonas es normal; si pasa con la RAM llena, le falta memoria y hay tirones."
        v={<><span className="hf-word" style={{ color: hfColor, fontFamily: 'var(--font-sans)', fontSize: 12, marginRight: 6 }}>{hfWord}</span><Ticker value={hf} />/s</>} />
      <Line k="Resto del PC" v={<><Ticker value={rest} decimals={1} /> GB</>} title="RAM que usan Windows y los demás programas" />
      {blame && other && (
        <div className="notice mt-2" style={{ borderRadius: 8, whiteSpace: 'normal', lineHeight: '16px' }}>
          {pretty(other.name)} ocupa {num(other.gb, 1)} GB{other.count > 1 ? ` (${other.count} procesos)` : ''}: ciérralo si notas tirones.
        </div>
      )}
    </div>
  );
}

/** A small area line of the game's RAM since it started (the y-axis starts at zero, so growth is to scale). */
function MiniSpark({ values, color }: { values: number[]; color: string }) {
  if (values.length < 2) return <div style={{ height: 34 }} />;
  const max = Math.max(...values) * 1.1 || 1;
  const n = values.length - 1;
  const pts = values.map((v, k) => `${((k / n) * 100).toFixed(2)},${(34 - (v / max) * 32).toFixed(2)}`);
  return (
    <svg viewBox="0 0 100 34" preserveAspectRatio="none" style={{ width: '100%', height: 34, display: 'block', margin: '4px 0 2px' }} aria-hidden="true">
      <polygon points={`0,34 ${pts.join(' ')} 100,34`} fill={color} opacity={0.14} />
      <polyline points={pts.join(' ')} fill="none" stroke={color} strokeWidth={1.5} vectorEffect="non-scaling-stroke" />
    </svg>
  );
}
