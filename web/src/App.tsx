import { useCallback, useEffect, useState, type ReactNode } from 'react';
import { AnimatePresence, MotionConfig, motion } from 'motion/react';
import { Switch } from 'react-aria-components';
import { CalmContext, Ticker } from './components/ui';
import { IconAnalytics, IconLive, IconWidget, Mark } from './components/icons';
import { agentLive, live, useLive } from './data/live';
import { SOURCE, sessionById } from './data/history';
import { Live } from './views/Live';
import { Analytics } from './views/Analytics';
import { Session } from './views/Session';
import { WidgetPanel } from './views/Widget';

type Route = { name: 'live' } | { name: 'analytics' } | { name: 'session'; id: string };

function parse(hash: string): Route {
  const [, a, b] = hash.replace(/^#/, '').split('/');
  if (a === 'analisis') return { name: 'analytics' };
  if (a === 'sesion' && b && sessionById.has(b)) return { name: 'session', id: b };
  return { name: 'live' };
}

const isWidgetPage = () => location.hash.startsWith('#/widget');

/** `#/widget` is the widget on its own (the pop-up fallback); everything else is the dashboard. */
export default function Root() {
  return isWidgetPage() ? <StandaloneWidget /> : <App />;
}

function StandaloneWidget() {
  useEffect(() => { live.setRate(4); document.title = 'Pulso · widget'; }, []);
  return <WidgetTree />;
}

/** The widget is always calm: no rAF animation, so it keeps updating while the dashboard tab is hidden. */
function WidgetTree() {
  return (
    <MotionConfig reducedMotion="always">
      <CalmContext.Provider value={true}><WidgetPanel /></CalmContext.Provider>
    </MotionConfig>
  );
}

/**
 * The widget is a native always-on-top window (Pulso.Widget.exe) that the agent opens as the normal user:
 * no browser frame, no address bar. Only available with the agent running.
 */
function useWidget() {
  const [state, setState] = useState<'idle' | 'opening' | 'error'>('idle');
  const open = useCallback(async () => {
    setState('opening');
    try {
      const r = await fetch('/api/widget', { method: 'POST', headers: { 'X-Pulso': '1' } });
      setState(r.ok ? 'idle' : 'error');
      if (!r.ok) setTimeout(() => setState('idle'), 3500);
    } catch {
      setState('error');
      setTimeout(() => setState('idle'), 3500);
    }
  }, []);
  return { state, open };
}

function App() {
  const [route, setRoute] = useState<Route>(() => parse(location.hash));
  const [calm, setCalm] = useState(false);
  const [hidden, setHidden] = useState(document.hidden);
  const widget = useWidget();

  useEffect(() => {
    const f = () => setRoute(parse(location.hash));
    window.addEventListener('hashchange', f);
    return () => window.removeEventListener('hashchange', f);
  }, []);
  useEffect(() => {
    const f = () => setHidden(document.hidden);
    document.addEventListener('visibilitychange', f);
    return () => document.removeEventListener('visibilitychange', f);
  }, []);
  // Dashboard on screen: 10 Hz. Tab hidden or Modo en partida: 2 Hz (the widget has its own feed).
  useEffect(() => { live.setRate(calm || hidden ? 2 : 10); }, [calm, hidden]);
  useEffect(() => {
    if (calm) document.documentElement.dataset.calm = ''; else delete document.documentElement.dataset.calm;
  }, [calm]);

  const go = (h: string) => {
    if (location.hash !== h) location.hash = h;
    window.scrollTo({ top: 0 });
  };

  let view: ReactNode;
  if (route.name === 'live') view = <Live />;
  else if (route.name === 'analytics') view = <Analytics openSession={(id) => go(`#/sesion/${id}`)} />;
  else view = <Session session={sessionById.get(route.id)!} back={() => history.length > 1 ? history.back() : go('#/analisis')} />;

  return (
    <MotionConfig reducedMotion={calm ? 'always' : 'user'}>
      <CalmContext.Provider value={calm}>
        <div className="ambient" aria-hidden="true"><i /><i /><i /></div>
        <div className="shell">
          <nav className="rail" aria-label="Secciones">
            <div className="rail-brand" title="Pulso" style={{ marginBottom: 14 }}><Mark /></div>
            <RailButton label="En vivo" icon={<IconLive />} active={route.name === 'live'} onClick={() => go('#/live')} />
            <RailButton label="Análisis" icon={<IconAnalytics />} active={route.name !== 'live'} onClick={() => go('#/analisis')} />
          </nav>
          <main className={'canvas' + (route.name === 'live' ? ' canvas-live' : '')}>
            <TopBar calm={calm} setCalm={setCalm} widget={widget} />
            <AnimatePresence mode="wait" initial={false}>
              <motion.div
                className="page"
                key={route.name === 'session' ? route.id : route.name}
                initial={{ opacity: 0, y: 14 }} animate={{ opacity: 1, y: 0 }} exit={{ opacity: 0, y: -8 }}
                transition={{ duration: 0.28, ease: [0.22, 1, 0.36, 1] }}
              >
                {view}
              </motion.div>
            </AnimatePresence>
          </main>
        </div>
      </CalmContext.Provider>
    </MotionConfig>
  );
}

function RailButton({ label, icon, active, onClick }: { label: string; icon: ReactNode; active: boolean; onClick: () => void }) {
  return (
    <button type="button" className="rail-btn" aria-label={label} title={label} aria-current={active ? 'page' : undefined} onClick={onClick}>
      {active && <motion.span layoutId="rail-pill" className="rail-pill" transition={{ type: 'spring', stiffness: 420, damping: 32 }} />}
      {active && <motion.span layoutId="rail-mark" className="rail-mark" transition={{ type: 'spring', stiffness: 420, damping: 32 }} />}
      {icon}
      <span className="rail-text">{label}</span>
    </button>
  );
}

/** This PC as the agent reads it ("Tu PC · RTX 4080 SUPER · Ryzen 9 7950X3D · 32 GB"): its own component, so the
 *  live feed re-renders only this line. */
function PcLabel() {
  const s = useLive();
  const gpu = s.gpu.name?.replace(/^NVIDIA GeForce /, '').replace(/^AMD Radeon /, 'Radeon ');
  const cpu = s.cpu.name?.replace(/^AMD /, '').replace(/^Intel\(R\) Core\(TM\) /, 'Core ').replace(/\s+\d+-Core Processor$/, '');
  const ram = s.ram.total != null ? `${Math.round(s.ram.total)} GB` : null;
  const parts = [gpu, cpu, ram].filter(Boolean);
  return <span className="label truncate" style={{ fontSize: 13 }}>{['Tu PC', ...parts].join(' · ')}</span>;
}

function TopBar({ calm, setCalm, widget }: { calm: boolean; setCalm: (v: boolean) => void; widget: ReturnType<typeof useWidget> }) {
  return (
    <header className="flex items-center justify-between gap-4 flex-wrap" style={{ minHeight: 34, marginBottom: 14 }}>
      <div className="flex items-center gap-3 min-w-0">
        <span style={{ fontWeight: 800, fontSize: 15, letterSpacing: '-0.01em' }}>Pulso</span>
        <LiveDot />
        <PcLabel />
      </div>
      <div className="flex items-center gap-5 flex-wrap">
        <Footprint />
        {SOURCE === 'agent' && (
          <button type="button" className="btn" style={{ height: 30 }} onClick={widget.open} disabled={widget.state === 'opening'}
            title="Ventana pequeña sin bordes, siempre encima y sin quitar el foco al juego. Clic derecho en ella para sus opciones.">
            <IconWidget />{widget.state === 'opening' ? 'Abriendo…' : widget.state === 'error' ? 'Widget no disponible' : 'Widget'}
          </button>
        )}
        <Switch isSelected={calm} onChange={setCalm} className="switch">
          <span className="switch-track">
            <motion.span className="switch-thumb" initial={false} animate={{ x: calm ? 16 : 0 }} transition={{ type: 'spring', stiffness: 600, damping: 30 }} />
          </span>
          Modo en partida
        </Switch>
      </div>
    </header>
  );
}

/** "En directo" while the agent feeds live data; the beacon stops in sample mode or when disconnected. */
function LiveDot() {
  useLive();
  const on = SOURCE === 'agent' && !!agentLive?.connected;
  return (
    <span className="flex items-center gap-2 label" style={{ fontSize: 12, color: on ? 'var(--positive)' : 'var(--muted)' }}>
      <span className={'beacon' + (on ? '' : ' still')} style={{ width: 6, height: 6 }} />
      {on ? 'En directo' : SOURCE === 'agent' ? 'Sin conexión' : 'Simulación'}
    </span>
  );
}

/** Where the data comes from, what is missing, and what the agent itself costs (always visible). */
function Footprint() {
  const s = useLive();
  let notice: string | null = null;
  if (SOURCE === 'sim') notice = 'Sin agente · datos de ejemplo';
  else if (agentLive && !agentLive.connected) notice = 'Agente desconectado · reintentando';
  else if (!s.agent.elevated) notice = 'Sin administrador: sin temperatura de CPU';
  else if (s.agent.presentMon !== 'running') notice = `PresentMon: ${s.agent.presentMon}`;
  return (
    <>
      {notice && <span className="notice">{notice}</span>}
      {(SOURCE === 'agent' || notice) && (
        <span className="label num" title="Memoria (working set) y CPU que usan el agente de Pulso y PresentMon">
          Agente <Ticker value={s.agent.ram} /> MB · <Ticker value={s.agent.cpu} decimals={1} /> % CPU
        </span>
      )}
    </>
  );
}
