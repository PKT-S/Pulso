/**
 * Live telemetry. Two sources with the same shape:
 *  - AgentLive: the Pulso agent's WebSocket (/ws/live) — real frames, sensors and network.
 *  - LiveSim: a simulator, used when no agent is running (prototype / design work).
 * `null` means "not available here / right now": the UI prints a dash, never a fake zero.
 */
import { useSyncExternalStore } from 'react';

export const WINDOW_S = 10;

export interface LiveEvent { id: number; at: number; ms: number; cause: string; detail: string; }
export interface LiveGame { name: string; exe: string; pid: number; sessionId: number; sessionStart: number; recording: boolean; }
type N = number | null;
export interface LiveSnapshot {
  now: number;
  game: LiveGame | null;
  chart: { x: number[]; y: number[] };
  fps: N; low1: N; low01: N; frametime: N;
  gpuBusy: N; // share of each frame the GPU is busy, 0..1
  latency: N;
  pacing: N; // share of frames within ±25 % of the median frametime, 0..1
  gpu: { name: string | null; temp: N; hotspot: N; power: N; powerLimit: N; clock: N; load: N; vram: N; vramTotal: N; limit: string | null; driver: string | null };
  cpu: { name: string | null; temp: N; power: N; cores: number[]; ccds: number; vcacheCcd: N; gameCcd: N };
  ram: RamInfo;
  net: {
    target: 'game' | 'internet'; targetName: string; server: string | null; serverAnswersPing: boolean;
    ping: N; jitter: N; loss: N; gatewayPing: N; internetPing: N; down: N; up: N; history: N[];
  };
  agent: { ram: number; cpu: number; elevated: boolean; pawnIo: boolean; presentMon: string };
  events: LiveEvent[];
  stutters60: number;
}

export interface RamProcess { name: string; gb: number; count: number }
export interface RamModule { slot: string; gb: number; type: string | null; ratedSpeed: N; configuredSpeed: N; maker: string | null; part: string | null; kitSpeed: N }
export interface RamInfo {
  used: N; total: N; available: N;
  /** Task Manager's breakdown (GB): modified, standby cache, free. */
  modified: N; standby: N; free: N;
  commit: N; commitLimit: N;
  /** Pages read back from disk per second (hard faults), whole system. */
  hardFaults: N;
  /** The game's own RAM: now, peak since it started, history (one value every `step` s) and hard faults per second. */
  game: { name: string; gb: N; hardFaults: N; peak: N; history: number[]; step: number } | null;
  /** The program using the most RAM apart from the game and Windows. */
  topOther: RamProcess | null;
  top: RamProcess[];
  modules: RamModule[];
  /** RAM in use, one value per second, oldest first (2 min). */
  history: N[];
}

interface Source {
  subscribe: (fn: () => void) => () => void;
  get: () => LiveSnapshot;
  setRate: (hz: number) => void;
}

// ------------------------------------------------------------------------------------------ agent
type AgentMessage = Omit<LiveSnapshot, 'chart'> & { frames: [number, number][] };

class AgentLive implements Source {
  private listeners = new Set<() => void>();
  private snap: LiveSnapshot | null = null;
  private x: number[] = [];
  private y: number[] = [];
  private pid = 0;
  private ws: WebSocket | null = null;
  private hz = 10;
  connected = false;

  constructor(private readonly url: string) { this.connect(); }

  private connect() {
    const ws = new WebSocket(this.url);
    this.ws = ws;
    ws.onopen = () => { this.connected = true; ws.send(JSON.stringify({ rate: this.hz })); };
    ws.onmessage = (e) => this.onMessage(JSON.parse(e.data) as AgentMessage);
    ws.onclose = () => {
      this.connected = false;
      this.listeners.forEach((l) => l());
      setTimeout(() => this.connect(), 2000);
    };
  }

  private onMessage(m: AgentMessage) {
    const pid = m.game?.pid ?? 0;
    const first = m.frames[0]?.[0];
    if (pid !== this.pid || (first !== undefined && this.x.length && first < this.x[this.x.length - 1] - 1)) {
      this.x = []; this.y = []; this.pid = pid;
    }
    for (const [t, ms] of m.frames) { this.x.push(t); this.y.push(ms); }
    const last = this.x[this.x.length - 1] ?? 0;
    let drop = 0;
    while (drop < this.x.length && this.x[drop] < last - WINDOW_S) drop++;
    if (drop) { this.x.splice(0, drop); this.y.splice(0, drop); }
    const { frames: _f, ...rest } = m;
    // An older agent sends fewer RAM fields: fill the rest with "unknown".
    const ram = { ...EMPTY.ram, ...rest.ram };
    if (ram.game) ram.game = Object.assign({ peak: null, history: [], step: 10 }, ram.game);
    this.snap = { ...rest, ram, chart: { x: this.x.slice(), y: this.y.slice() } };
    this.listeners.forEach((l) => l());
  }

  subscribe = (fn: () => void) => { this.listeners.add(fn); return () => { this.listeners.delete(fn); }; };
  get = () => this.snap ?? EMPTY;
  setRate(hz: number) {
    this.hz = hz;
    if (this.ws?.readyState === WebSocket.OPEN) this.ws.send(JSON.stringify({ rate: hz }));
  }
}

const EMPTY: LiveSnapshot = {
  now: Date.now(), game: null, chart: { x: [], y: [] }, fps: null, low1: null, low01: null, frametime: null, gpuBusy: null, latency: null, pacing: null,
  gpu: { name: null, temp: null, hotspot: null, power: null, powerLimit: null, clock: null, load: null, vram: null, vramTotal: null, limit: null, driver: null },
  cpu: { name: null, temp: null, power: null, cores: [], ccds: 1, vcacheCcd: null, gameCcd: null },
  ram: { used: null, total: null, available: null, modified: null, standby: null, free: null, commit: null, commitLimit: null, hardFaults: null, game: null, topOther: null, top: [], modules: [], history: [] },
  net: { target: 'internet', targetName: '1.1.1.1', server: null, serverAnswersPing: true, ping: null, jitter: null, loss: null, gatewayPing: null, internetPing: null, down: null, up: null, history: [] },
  agent: { ram: 0, cpu: 0, elevated: false, pawnIo: false, presentMon: 'starting' },
  events: [], stutters60: 0,
};

// ------------------------------------------------------------------------------------------ simulator
function gauss(mean: number, sd: number) {
  return mean + sd * ((Math.random() + Math.random() + Math.random() + Math.random() - 2) / 0.8165);
}
const lerp = (a: number, b: number, k: number) => a + (b - a) * k;
const SERVER = '155.133.246.68';

class LiveSim implements Source {
  private listeners = new Set<() => void>();
  private snap: LiveSnapshot;
  private x: number[] = [];
  private y: number[] = [];
  private simT = 0;
  private lastReal = performance.now();
  private nextStutter = 6 + Math.random() * 8;
  private nextPing = 0;
  private pendingPingSpike = 0;
  private eventId = 0;
  private timer: number | undefined;
  private hz = 10;

  constructor() {
    const now = Date.now();
    const t0 = now - (47 * 60 + 12) * 1000;
    this.simT = (now - t0) / 1000;
    const history: N[] = Array.from({ length: 60 }, () => Math.round(gauss(22, 1.6)));
    history[60 - 38] = 142;
    this.snap = {
      now,
      game: { name: 'Counter-Strike 2', exe: 'cs2.exe', pid: 1, sessionId: 0, sessionStart: t0, recording: true },
      chart: { x: [], y: [] }, fps: 0, low1: 0, low01: 0, frametime: 0, gpuBusy: 0.64, latency: 10.4, pacing: 0.99,
      gpu: { name: 'RTX 4080 SUPER', temp: 61, hotspot: 72, power: 196, powerLimit: 320, clock: 2760, load: 66, vram: 5.4, vramTotal: 16, limit: 'Ninguno', driver: null },
      cpu: { name: 'AMD Ryzen 9 7950X3D', temp: 72, power: 88, cores: Array.from({ length: 16 }, (_, i) => (i < 8 ? 55 : 6)), ccds: 2, vcacheCcd: 0, gameCcd: 0 },
      ram: {
        used: 15.2, total: 32, available: 16.6, modified: 0.12, standby: 14.4, free: 1.9, commit: 24.1, commitLimit: 40.9, hardFaults: 0,
        game: {
          name: 'cs2.exe', gb: 3.1, hardFaults: 0, peak: 3.24, step: 10,
          history: Array.from({ length: 283 }, (_, i) => Math.round((3.1 * (0.6 + 0.4 * (1 - Math.exp(-i / 20))) + 0.06 * Math.sin(i / 9)) * 100) / 100),
        },
        topOther: { name: 'chrome.exe', gb: 2.39, count: 24 },
        top: [
          { name: 'cs2.exe', gb: 3.1, count: 1 }, { name: 'chrome.exe', gb: 2.39, count: 24 }, { name: 'Discord.exe', gb: 0.67, count: 6 },
          { name: 'Memory Compression', gb: 0.56, count: 1 }, { name: 'Spotify.exe', gb: 0.33, count: 8 }, { name: 'svchost.exe', gb: 0.3, count: 88 },
          { name: 'steamwebhelper.exe', gb: 0.28, count: 9 },
        ],
        modules: [
          { slot: 'DIMMA2', gb: 16, type: 'DDR5', ratedSpeed: 4800, configuredSpeed: 4800, maker: 'Corsair', part: 'CMH32GX5M2B6000Z30', kitSpeed: 6000 },
          { slot: 'DIMMB2', gb: 16, type: 'DDR5', ratedSpeed: 4800, configuredSpeed: 4800, maker: 'Corsair', part: 'CMH32GX5M2B6000Z30', kitSpeed: 6000 },
        ],
        history: Array.from({ length: 120 }, (_, i) => Math.round((14.6 + i * 0.005 + gauss(0, 0.03)) * 100) / 100),
      },
      net: { target: 'game', targetName: SERVER, server: SERVER, serverAnswersPing: true, ping: 22, jitter: 1.4, loss: 0, gatewayPing: 1, internetPing: 17, down: 0.62, up: 0.15, history },
      agent: { ram: 59, cpu: 0.4, elevated: true, pawnIo: true, presentMon: 'running' },
      events: [
        { id: -1, at: now - 21_000, ms: 41, cause: 'Sin causa clara', detail: 'CPU, GPU y red normales: carga de datos o compilación de shaders' },
        { id: -2, at: now - 38_000, ms: 57, cause: 'Pico de ping', detail: `142 ms con ${SERVER} (normal 22 ms)` },
      ],
      stutters60: 2,
    };
    this.advance(WINDOW_S * 1000, true);
    this.publish();
  }

  setRate(hz: number) {
    this.hz = hz;
    if (this.timer !== undefined) {
      clearInterval(this.timer);
      this.timer = window.setInterval(() => this.tick(), 1000 / this.hz);
    }
  }

  subscribe = (fn: () => void) => {
    this.listeners.add(fn);
    if (this.timer === undefined) {
      this.lastReal = performance.now();
      this.timer = window.setInterval(() => this.tick(), 1000 / this.hz);
    }
    return () => {
      this.listeners.delete(fn);
      if (this.listeners.size === 0 && this.timer !== undefined) { clearInterval(this.timer); this.timer = undefined; }
    };
  };
  get = () => this.snap;

  private tick() {
    const real = performance.now();
    const dt = Math.min(1500, real - this.lastReal);
    this.lastReal = real;
    this.advance(dt, false);
    this.publish();
  }

  private advance(dtMs: number, silent: boolean) {
    const end = this.simT + dtMs / 1000;
    const s = this.snap;
    while (this.simT < end) {
      const base = 1000 / (430 * (1 + 0.07 * Math.sin(this.simT / 7) + 0.03 * Math.sin(this.simT / 1.3)));
      let ft = Math.max(1.4, base * gauss(1, 0.07));
      if (Math.random() < 0.004) ft *= 2.2;
      if (this.simT >= this.nextStutter) {
        this.nextStutter = this.simT + 9 + Math.random() * 16;
        if (!silent) {
          ft = 30 + Math.random() * 42;
          const r = Math.random();
          const ev: LiveEvent = { id: this.eventId++, at: Date.now(), ms: Math.round(ft), cause: '', detail: '' };
          if (r < 0.4) {
            this.pendingPingSpike = Math.round(118 + Math.random() * 50);
            ev.cause = 'Pico de ping'; ev.detail = `${this.pendingPingSpike} ms con ${SERVER} (normal 22 ms)`;
          } else if (r < 0.7) {
            ev.cause = 'Segundo plano'; ev.detail = 'MsMpEng.exe · 31 % de un núcleo';
          } else {
            ev.cause = 'Sin causa clara'; ev.detail = 'CPU, GPU y red normales: carga de datos o compilación de shaders';
          }
          s.events = [ev, ...s.events].slice(0, 6);
        }
      }
      this.simT += ft / 1000;
      this.x.push(this.simT);
      this.y.push(ft);
    }
    const cutoff = this.simT - WINDOW_S;
    let drop = 0;
    while (drop < this.x.length && this.x[drop] < cutoff) drop++;
    if (drop) { this.x.splice(0, drop); this.y.splice(0, drop); }

    const last1 = this.simT - 1;
    let frames1 = 0, sum1 = 0;
    for (let i = this.x.length - 1; i >= 0 && this.x[i] >= last1; i--) { frames1++; sum1 += this.y[i]; }
    const sorted = Float32Array.from(this.y).sort();
    const worst = (share: number) => {
      const n = Math.max(1, Math.floor(sorted.length * share));
      let t = 0;
      for (let i = sorted.length - n; i < sorted.length; i++) t += sorted[i];
      return 1000 / (t / n);
    };
    const median = sorted[Math.floor(sorted.length / 2)] ?? 0;
    let steady = 0;
    for (const v of this.y) if (Math.abs(v - median) <= median * 0.25) steady++;
    s.pacing = this.y.length ? steady / this.y.length : 1;
    s.fps = frames1;
    s.frametime = frames1 ? sum1 / frames1 : 0;
    s.low1 = worst(0.01);
    s.low01 = worst(0.001);
    s.chart = { x: this.x.slice(), y: this.y.slice() };
    s.now = Date.now();

    const k = Math.min(1, dtMs / 1500);
    s.gpuBusy = lerp(s.gpuBusy ?? 0.64, gauss(0.64, 0.03), k);
    s.latency = lerp(s.latency ?? 10, gauss(10.4, 0.6), k);
    s.gpu.temp = lerp(s.gpu.temp ?? 61, gauss(61.2, 0.5), k * 0.3);
    s.gpu.hotspot = (s.gpu.temp ?? 61) + 11.2;
    s.gpu.power = lerp(s.gpu.power ?? 196, gauss(196, 8), k);
    s.gpu.clock = Math.round(lerp(s.gpu.clock ?? 2765, gauss(2765, 14), k) / 15) * 15;
    s.gpu.load = lerp(s.gpu.load ?? 66, gauss(66, 3), k);
    s.cpu.temp = lerp(s.cpu.temp ?? 72, gauss(72.5, 0.8), k * 0.4);
    s.cpu.power = lerp(s.cpu.power ?? 88, gauss(88, 4), k);
    s.cpu.cores = s.cpu.cores.map((v, i) => {
      const target = i < 8 ? (i === 2 ? gauss(94, 3) : i === 4 ? gauss(81, 6) : gauss(48, 12)) : gauss(6, 3);
      return Math.max(1, Math.min(100, lerp(v, target, k)));
    });
    s.ram.used = lerp(s.ram.used ?? 15, gauss(15.2, 0.05), k * 0.2);
    s.agent.ram = lerp(s.agent.ram, gauss(59, 0.8), k * 0.2);
    s.agent.cpu = lerp(s.agent.cpu, gauss(0.4, 0.06), k);
    s.net.down = lerp(s.net.down ?? 0.6, gauss(0.62, 0.06), k);
    s.net.up = lerp(s.net.up ?? 0.15, gauss(0.15, 0.02), k);

    if (!silent && performance.now() >= this.nextPing) {
      this.nextPing = performance.now() + 1000;
      const p = this.pendingPingSpike || Math.max(14, Math.round(gauss(22, 1.6)));
      this.pendingPingSpike = 0;
      s.net.history = [...s.net.history.slice(1), p];
      s.net.ping = p;
      s.net.gatewayPing = Math.max(1, Math.round(gauss(1, 0.4)));
      s.net.internetPing = Math.max(12, Math.round(gauss(17, 1)));
      const h = s.net.history.filter((v): v is number => v != null);
      let j = 0;
      for (let i = 1; i < h.length; i++) j += Math.abs(h[i] - h[i - 1]);
      s.net.jitter = j / Math.max(1, h.length - 1);
      const r = s.ram;
      r.history = [...r.history.slice(1), r.used];
      r.available = (r.total ?? 32) - (r.used ?? 0);
      r.standby = Math.max(0, (r.available ?? 0) - (r.free ?? 0) - (r.modified ?? 0));
      r.hardFaults = Math.random() < 0.08 ? Math.round(gauss(40, 15)) : 0;
      if (r.game) r.game.hardFaults = Math.random() < 0.05 ? Math.round(gauss(30, 10)) : 0;
    }
    s.stutters60 = s.events.filter((e) => e.at >= s.now - 60_000).length;
  }

  private publish() {
    this.snap = { ...this.snap };
    this.listeners.forEach((l) => l());
  }
}

// ------------------------------------------------------------------------------------------ selection
let source: Source | null = null;
export let agentLive: AgentLive | null = null;

export function connectAgent() {
  const proto = location.protocol === 'https:' ? 'wss' : 'ws';
  agentLive = new AgentLive(`${proto}://${location.host}/ws/live`);
  source = agentLive;
}

function current(): Source {
  if (!source) source = new LiveSim();
  return source;
}

export const live = {
  subscribe: (fn: () => void) => current().subscribe(fn),
  get: () => current().get(),
  setRate: (hz: number) => current().setRate(hz),
};

export function useLive() {
  return useSyncExternalStore(live.subscribe, live.get);
}
