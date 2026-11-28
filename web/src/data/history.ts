/**
 * Play history. With the Pulso agent running it comes from its SQLite store (/api/sessions); without it,
 * a deterministic sample of ~6 months (seeded) so the screens can be designed and demoed.
 * Every total shown on screen is computed from these rows, never typed in.
 */
import { rng } from '../lib/rng';

export type GameId = string;
export let SOURCE: 'sim' | 'agent' = 'sim';
export interface Game {
  id: GameId;
  name: string;
  short: string;
  /** The agent has its icon, read from the game's exe (/api/icons/{id}). */
  icon?: boolean;
  online: boolean;
  fps: number;
  low: number;
  ping: number | null;
  gpuTemp: number;
  cpuTemp: number;
  minutes: [mean: number, sd: number];
  stutterPerHour: number;
}

const SIM_GAMES: Game[] = [
  { id: 'cs2', name: 'Counter-Strike 2', short: 'CS', online: true, fps: 431, low: 204, ping: 22, gpuTemp: 61, cpuTemp: 74, minutes: [72, 28], stutterPerHour: 1.4 },
  { id: 'cp77', name: 'Cyberpunk 2077', short: 'CP', online: false, fps: 112, low: 71, ping: null, gpuTemp: 71, cpuTemp: 69, minutes: [108, 38], stutterPerHour: 2.2 },
  { id: 'bg3', name: "Baldur's Gate 3", short: 'BG', online: false, fps: 138, low: 84, ping: null, gpuTemp: 66, cpuTemp: 72, minutes: [138, 48], stutterPerHour: 1.8 },
  { id: 'hd2', name: 'Helldivers 2', short: 'HD', online: true, fps: 121, low: 69, ping: 44, gpuTemp: 68, cpuTemp: 76, minutes: [82, 24], stutterPerHour: 3.6 },
  { id: 'fh5', name: 'Forza Horizon 5', short: 'FH', online: true, fps: 168, low: 131, ping: 37, gpuTemp: 64, cpuTemp: 66, minutes: [58, 20], stutterPerHour: 0.9 },
  { id: 'er', name: 'Elden Ring', short: 'ER', online: false, fps: 60, low: 54, ping: null, gpuTemp: 58, cpuTemp: 63, minutes: [92, 30], stutterPerHour: 2.0 },
];
export let GAMES: Game[] = SIM_GAMES;
export let gameById: Record<GameId, Game> = Object.fromEntries(GAMES.map((g) => [g.id, g]));

export interface Session {
  id: string;
  game: GameId;
  start: Date;
  minutes: number;
  fps: number | null;
  low: number | null;
  gpuMax: number | null;
  cpuMax: number | null;
  ping: number | null;
  stutters: number;
  driver?: string | null;
  /** Highest RAM the game used, and RAM in use on the whole PC (GB). Missing on sessions recorded before. */
  gameRamMax?: number | null;
  ramMax?: number | null;
}

export const DAYS_OF_HISTORY = 182;

function startOfDay(d: Date) {
  return new Date(d.getFullYear(), d.getMonth(), d.getDate());
}
function addDays(d: Date, n: number) {
  return new Date(d.getFullYear(), d.getMonth(), d.getDate() + n);
}

export const TODAY = startOfDay(new Date());
/** The day the NVIDIA driver was updated in the sample data (40 days ago). */
export let DRIVER_DAY: Date | null = addDays(TODAY, -40);

/** How each game's share moves over the months, so the ranking really changes with the range. */
function phase(game: GameId, daysAgo: number): number {
  switch (game) {
    case 'cs2': return 1.25;
    case 'cp77': return daysAgo < 45 ? 3.2 : 0.35;
    case 'bg3': return daysAgo > 120 ? 3.0 : daysAgo > 80 ? 1.0 : 0.25;
    case 'hd2': return daysAgo >= 55 && daysAgo <= 130 ? 2.3 : 0.5;
    case 'fh5': return 0.8;
    case 'er': return daysAgo > 150 ? 2.2 : 0.2;
    default: return 1;
  }
}

function build(): Session[] {
  const r = rng(20261121);
  const out: Session[] = [];
  for (let daysAgo = DAYS_OF_HISTORY - 1; daysAgo >= 1; daysAgo--) {
    const day = addDays(TODAY, -daysAgo);
    const wd = day.getDay();
    const weekend = wd === 0 || wd === 6;
    const friday = wd === 5;
    if (daysAgo >= 96 && daysAgo <= 104) continue; // a week away from the PC
    if (r.next() > (weekend ? 0.88 : friday ? 0.8 : 0.6)) continue;

    const n = weekend ? r.int(1, 3) : r.int(1, 2);
    let cursor = weekend ? r.int(11, 16) * 60 + r.int(0, 59) : r.int(19, 21) * 60 + r.int(0, 59);
    for (let k = 0; k < n; k++) {
      const weights = SIM_GAMES.map((g) => phase(g.id, daysAgo));
      const g = r.pick(SIM_GAMES, weights);
      const minutes = Math.round(Math.min(240, Math.max(18, r.gauss(g.minutes[0], g.minutes[1]))));
      if (cursor + minutes > 26 * 60) break;
      const afterDriver = daysAgo < 40;
      const lowFactor = afterDriver ? (g.id === 'cp77' ? 1.17 : 1.03) : 1;
      const fpsFactor = afterDriver ? (g.id === 'cp77' ? 1.05 : 1.01) : 1;
      const month = day.getMonth();
      const summer = month >= 5 && month <= 7 ? 3 : 0;
      const evening = cursor > 20 * 60 ? 4 : 0;
      const capped = g.id === 'er';
      const fps = capped ? 60 : Math.round(g.fps * r.gauss(1, 0.035) * fpsFactor);
      const low = capped ? Math.round(Math.min(59, g.low * r.gauss(1, 0.04))) : Math.round(g.low * r.gauss(1, 0.06) * lowFactor);
      out.push({
        id: `s-${day.getTime().toString(36)}-${k}`,
        game: g.id,
        start: new Date(day.getTime() + cursor * 60_000),
        minutes,
        fps,
        low,
        gpuMax: Math.round(g.gpuTemp + summer + r.gauss(4, 1.5)),
        cpuMax: Math.round(g.cpuTemp + summer + r.gauss(3, 1.5)),
        ping: g.ping == null ? null : Math.max(9, Math.round(r.gauss(g.ping + evening, 3))),
        stutters: Math.max(0, Math.round((g.stutterPerHour * minutes) / 60 + r.gauss(0, 1.1))),
      });
      cursor += minutes + r.int(25, 150);
    }
  }
  // Today: one finished morning session. The Counter-Strike 2 session running now lives in the live view.
  out.push({
    id: `s-${TODAY.getTime().toString(36)}-0`, game: 'cp77', start: new Date(TODAY.getTime() + (11 * 60 + 5) * 60_000),
    minutes: 96, fps: 118, low: 84, gpuMax: 73, cpuMax: 70, ping: null, stutters: 3,
  });
  return out.sort((a, b) => a.start.getTime() - b.start.getTime());
}

export let SESSIONS: Session[] = build();
export let sessionById = new Map(SESSIONS.map((s) => [s.id, s]));

/** Minutes per calendar day, all history (keyed by local midnight ms). Sessions are counted on the day they start. */
export let MINUTES_BY_DAY: Map<number, number> = minutesByDay();
function minutesByDay() {
  const m = new Map<number, number>();
  for (let i = 0; i < DAYS_OF_HISTORY; i++) m.set(addDays(TODAY, -i).getTime(), 0);
  for (const s of SESSIONS) {
    const k = startOfDay(s.start).getTime();
    if (m.has(k)) m.set(k, (m.get(k) ?? 0) + s.minutes);
  }
  return m;
}

export const RANGES = [
  { days: 7, label: '7 d' },
  { days: 30, label: '30 d' },
  { days: 90, label: '90 d' },
  { days: 180, label: '6 meses' },
] as const;

export interface Summary {
  days: number;
  from: Date;
  sessions: Session[];
  total: number;
  prevTotal: number | null;
  count: number;
  avg: number;
  perGame: { game: Game; minutes: number; sessions: number; share: number }[];
  /** [weekday Monday=0..Sunday=6][hour 0..23] → minutes */
  dayHour: number[][];
  longest: Session | null;
}

export function summarize(days: number): Summary {
  const from = addDays(TODAY, -(days - 1));
  const prevFrom = addDays(from, -days);
  const sessions = SESSIONS.filter((s) => s.start >= from);
  const prevAvailable = prevFrom.getTime() >= addDays(TODAY, -(DAYS_OF_HISTORY - 1)).getTime();
  const prevTotal = prevAvailable
    ? SESSIONS.filter((s) => s.start >= prevFrom && s.start < from).reduce((t, s) => t + s.minutes, 0)
    : null;
  const total = sessions.reduce((t, s) => t + s.minutes, 0);

  const perGameMap = new Map<GameId, { minutes: number; sessions: number }>();
  for (const s of sessions) {
    const e = perGameMap.get(s.game) ?? { minutes: 0, sessions: 0 };
    e.minutes += s.minutes;
    e.sessions += 1;
    perGameMap.set(s.game, e);
  }
  const perGame = [...perGameMap.entries()]
    .map(([id, e]) => ({ game: gameById[id], ...e, share: total ? e.minutes / total : 0 }))
    .sort((a, b) => b.minutes - a.minutes);

  const dayHour = Array.from({ length: 7 }, () => new Array(24).fill(0));
  for (const s of sessions) {
    let t = s.start.getTime();
    let left = s.minutes;
    while (left > 0) {
      const d = new Date(t);
      const intoHour = d.getMinutes();
      const chunk = Math.min(left, 60 - intoHour);
      const row = (d.getDay() + 6) % 7;
      dayHour[row][d.getHours()] += chunk;
      left -= chunk;
      t += chunk * 60_000;
    }
  }

  console.assert(perGame.reduce((t, g) => t + g.minutes, 0) === total, 'per-game minutes must sum to the total');
  console.assert(Math.round(dayHour.flat().reduce((a, b) => a + b, 0)) === total, 'day×hour minutes must sum to the total');

  const longest = sessions.reduce<Session | null>((a, s) => (!a || s.minutes > a.minutes ? s : a), null);
  return { days, from, sessions, total, prevTotal, count: sessions.length, avg: sessions.length ? total / sessions.length : 0, perGame, dayHour, longest };
}

/** Consecutive days with play, ending today (or yesterday if nothing yet today). */
export function currentStreak(): number {
  let n = 0;
  let i = (MINUTES_BY_DAY.get(TODAY.getTime()) ?? 0) > 0 ? 0 : 1;
  for (; i < DAYS_OF_HISTORY; i++) {
    if ((MINUTES_BY_DAY.get(addDays(TODAY, -i).getTime()) ?? 0) > 0) n++;
    else break;
  }
  return n;
}

/** Mean of a metric for one game before and after the driver update (whole history). */
export function driverEffect(game: GameId, key: 'low' | 'fps') {
  const day = DRIVER_DAY;
  if (!day) return null;
  const rows = SESSIONS.filter((s) => s.game === game && s[key] != null);
  const before = rows.filter((s) => s.start < day);
  const after = rows.filter((s) => s.start >= day);
  if (before.length < 3 || after.length < 3) return null;
  const mean = (xs: Session[]) => xs.reduce((t, s) => t + (s[key] ?? 0), 0) / xs.length;
  const b = Math.round(mean(before));
  const a = Math.round(mean(after));
  return { before: b, after: a, change: (a - b) / b };
}

// ---------------------------------------------------------------- session replay
export interface StutterEvent { i: number; ms: number; cause: string; detail?: string; }
export interface SessionSeries {
  step: number; // seconds per point
  t: number[]; // seconds from start
  fps: number[];
  gpu: number[];
  cpu: number[];
  ping: (number | null)[];
  gameRam: (number | null)[];
  ram: (number | null)[];
  hardFaults: (number | null)[];
  events: StutterEvent[];
}
export interface SeriesData {
  step: number;
  t: number[];
  fps: (number | null)[];
  gpu: (number | null)[];
  cpu: (number | null)[];
  ping: (number | null)[];
  /** Game RAM and whole-PC RAM in use (GB), and the game's hard faults per second (pages read from disk). */
  gameRam: (number | null)[];
  ram: (number | null)[];
  hardFaults: (number | null)[];
  events: StutterEvent[];
}

const GAME_RAM: Record<string, number> = { cs2: 3.1, cp77: 9.4, bg3: 7.2, hd2: 8.1, fh5: 10.3, er: 6.0 };

function hash(s: string) {
  let h = 2166136261;
  for (let i = 0; i < s.length; i++) h = Math.imul(h ^ s.charCodeAt(i), 16777619);
  return h >>> 0;
}

const CAUSES_OFFLINE = ['Compilación de shaders', 'Carga de zona (lectura de disco)', 'Segundo plano: MsMpEng.exe', 'VRAM al 96 %'];
const CAUSES_ONLINE = ['Pico de ping', 'Pico de ping', 'Compilación de shaders', 'Segundo plano: MsMpEng.exe'];

/** Per-10-second series for one session. Shifted so its mean / max equal the session's summary exactly. */
export function sessionSeries(s: Session): SessionSeries {
  const r = rng(hash(s.id));
  const g = gameById[s.game];
  const step = 10;
  const n = Math.max(6, Math.round((s.minutes * 60) / step));
  const t = Array.from({ length: n }, (_, i) => i * step);
  const capped = s.game === 'er';
  const avgFps = s.fps ?? 0;
  const scene = r.range(0, Math.PI * 2);
  let fps = t.map((sec) => {
    if (capped) return Math.min(60, 60 - Math.max(0, r.gauss(0.4, 0.6)));
    return avgFps * (1 + 0.07 * Math.sin(sec / 420 + scene) + 0.03 * Math.sin(sec / 57)) * r.gauss(1, 0.02);
  });
  const events: StutterEvent[] = [];
  const used = new Set<number>();
  for (let k = 0; k < s.stutters; k++) {
    let i = r.int(3, n - 2);
    while (used.has(i)) i = (i + 7) % (n - 2) + 1;
    used.add(i);
    const causes = g.online ? CAUSES_ONLINE : CAUSES_OFFLINE;
    events.push({ i, ms: Math.round(r.range(32, 94)), cause: causes[r.int(0, causes.length - 1)] });
    fps[i] *= r.range(0.7, 0.85);
  }
  events.sort((a, b) => a.i - b.i);
  if (!capped) {
    const mean = fps.reduce((a, b) => a + b, 0) / n;
    fps = fps.map((v) => v * (avgFps / mean));
  }

  const warm = (start: number, max: number) => {
    const raw = t.map((sec) => start + (max - start) * (1 - Math.exp(-sec / 360)) + r.gauss(0, 0.6));
    const peak = Math.max(...raw);
    return raw.map((v) => v + (max - peak));
  };
  const gpu = warm(44, s.gpuMax ?? 60);
  const cpu = warm(52, s.cpuMax ?? 70);

  let ping: (number | null)[] = t.map(() => null);
  if (s.ping != null) {
    const raw = t.map(() => Math.max(6, r.gauss(s.ping!, 1.8)));
    for (const e of events) if (e.cause === 'Pico de ping') raw[e.i] = r.range(110, 175);
    const mean = raw.reduce((a, b) => a + b, 0) / n;
    ping = raw.map((v) => v + (s.ping! - mean));
  }
  // Game RAM: climbs while it loads, then holds with small swings; zone loads read from disk (hard faults).
  const base = GAME_RAM[s.game] ?? 6;
  const gameRam = t.map((sec) => Math.round((base * (0.55 + 0.45 * (1 - Math.exp(-sec / 240))) + 0.15 * Math.sin(sec / 300) + r.gauss(0, 0.03)) * 100) / 100);
  const ram = gameRam.map((v) => Math.round((v + 11.2 + r.gauss(0, 0.1)) * 10) / 10);
  const hardFaults = t.map((sec) => (sec < 60 ? Math.round(r.range(200, 900)) : r.next() < 0.03 ? Math.round(r.range(60, 400)) : Math.round(Math.max(0, r.gauss(4, 4)))));
  for (const e of events) if (e.cause.startsWith('Carga de zona')) hardFaults[e.i] = Math.round(r.range(500, 1400));
  return { step, t, fps, gpu, cpu, ping, gameRam, ram, hardFaults, events };
}

/** This game's averages over every other session, to compare one session against. */
export function gameAverages(game: GameId, excludeId: string) {
  const rows = SESSIONS.filter((s) => s.game === game && s.id !== excludeId);
  if (rows.length === 0) return null;
  const mean = (f: (s: Session) => number | null) => {
    const v = rows.map(f).filter((x): x is number => x != null);
    return v.length ? v.reduce((a, b) => a + b, 0) / v.length : NaN;
  };
  const minutes = rows.reduce((t, s) => t + s.minutes, 0);
  return {
    count: rows.length,
    fps: Math.round(mean((s) => s.fps)),
    low: Math.round(mean((s) => s.low)),
    gpuMax: Math.round(mean((s) => s.gpuMax)),
    cpuMax: Math.round(mean((s) => s.cpuMax)),
    stuttersPerHour: rows.reduce((t, s) => t + s.stutters, 0) / (minutes / 60),
  };
}

// ---------------------------------------------------------------- agent

interface ApiSession {
  id: number; exe: string; name: string; start: number; minutes: number; fps: number | null; low: number | null;
  low01: number | null; gpuMax: number | null; cpuMax: number | null; ping: number | null; stutters: number;
  server: string | null; driver: string | null; gameRamMax?: number | null; ramMax?: number | null; icon?: boolean;
}

function initials(name: string) {
  const words = name.replace(/[^\p{L}\p{N} ]/gu, ' ').split(/\s+/).filter(Boolean);
  const s = words.length >= 2 ? words[0][0] + words[1][0] : (words[0] ?? '?').slice(0, 2);
  return s.toUpperCase();
}

/** Replace the sample data with the agent's real sessions. */
export async function loadAgentHistory() {
  const rows = (await fetch('/api/sessions').then((r) => r.json())) as ApiSession[];
  SOURCE = 'agent';
  SESSIONS = rows.map((r) => ({
    id: String(r.id), game: r.exe.toLowerCase(), start: new Date(r.start), minutes: Math.round(r.minutes),
    fps: r.fps == null ? null : Math.round(r.fps), low: r.low == null ? null : Math.round(r.low),
    gpuMax: r.gpuMax == null ? null : Math.round(r.gpuMax), cpuMax: r.cpuMax == null ? null : Math.round(r.cpuMax),
    ping: r.ping == null ? null : Math.round(r.ping), stutters: r.stutters, driver: r.driver,
    gameRamMax: r.gameRamMax ?? null, ramMax: r.ramMax ?? null,
  }));
  const games = new Map<string, Game>();
  for (const r of rows) {
    const id = r.exe.toLowerCase();
    games.set(id, {
      id, name: r.name, short: initials(r.name), icon: r.icon === true || games.get(id)?.icon === true, online: r.ping != null || (games.get(id)?.online ?? false),
      fps: 0, low: 0, ping: null, gpuTemp: 0, cpuTemp: 0, minutes: [0, 0], stutterPerHour: 0,
    });
  }
  GAMES = [...games.values()];
  gameById = Object.fromEntries(GAMES.map((g) => [g.id, g]));
  sessionById = new Map(SESSIONS.map((s) => [s.id, s]));
  MINUTES_BY_DAY = minutesByDay();
  // The most recent change of GPU driver, if the history spans one.
  DRIVER_DAY = null;
  let prev: string | null = null;
  for (const s of SESSIONS) {
    if (!s.driver) continue;
    if (prev && s.driver !== prev) DRIVER_DAY = new Date(s.start.getFullYear(), s.start.getMonth(), s.start.getDate());
    prev = s.driver;
  }
}

/** Per-10-second series of a real session, from the agent. */
export async function fetchSeries(s: Session): Promise<SeriesData | null> {
  const r = await fetch(`/api/sessions/${s.id}/series`);
  if (!r.ok) return null;
  const d = (await r.json()) as {
    step: number; t: number[]; fps: (number | null)[]; gpu: (number | null)[]; cpu: (number | null)[]; ping: (number | null)[];
    gameRam?: (number | null)[]; ram?: (number | null)[]; hardFaults?: (number | null)[];
    events: { t: number; ms: number; cause: string; detail: string }[];
  };
  const none = d.t.map(() => null);
  const events = d.events.map((e) => ({
    i: Math.max(0, Math.min(d.t.length - 1, Math.round(e.t / d.step))), ms: Math.round(e.ms), cause: e.cause, detail: e.detail,
  }));
  return { ...d, gameRam: d.gameRam ?? none, ram: d.ram ?? none, hardFaults: d.hardFaults ?? none, events };
}
