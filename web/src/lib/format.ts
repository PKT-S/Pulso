const nf = new Map<number, Intl.NumberFormat>();
function fmt(d: number) {
  let f = nf.get(d);
  if (!f) {
    f = new Intl.NumberFormat('es-ES', { minimumFractionDigits: d, maximumFractionDigits: d, useGrouping: true });
    nf.set(d, f);
  }
  return f;
}

/** Number in es-ES with fixed decimals. `null`/NaN → em dash (missing, never a fake zero). */
export function num(v: number | null | undefined, decimals = 0): string {
  if (v == null || !Number.isFinite(v)) return '—';
  return fmt(decimals).format(v);
}

/** Signed change: +3, −1,2. Zero is printed unsigned. */
export function signed(v: number, decimals = 0): string {
  const s = fmt(decimals).format(Math.abs(v));
  if (Math.abs(v) < Math.pow(10, -decimals) / 2) return fmt(decimals).format(0);
  return (v > 0 ? '+' : '−') + s;
}

/** 437 min → "7 h 17 min"; 42 → "42 min". */
export function duration(minutes: number): string {
  const m = Math.round(minutes);
  const h = Math.floor(m / 60);
  const r = m % 60;
  if (h === 0) return `${r} min`;
  if (r === 0) return `${h} h`;
  return `${h} h ${r} min`;
}

/** Hours with one decimal for charts/tooltips. */
export function hours(minutes: number): string {
  return `${num(minutes / 60, 1)} h`;
}

const MONTHS = ['ene', 'feb', 'mar', 'abr', 'may', 'jun', 'jul', 'ago', 'sept', 'oct', 'nov', 'dic'];
const WEEKDAYS = ['dom', 'lun', 'mar', 'mié', 'jue', 'vie', 'sáb'];

export function isoDate(d: Date): string {
  const p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}`;
}
export function clock(d: Date, seconds = false): string {
  const p = (n: number) => String(n).padStart(2, '0');
  return `${p(d.getHours())}:${p(d.getMinutes())}${seconds ? ':' + p(d.getSeconds()) : ''}`;
}
export function shortDate(d: Date): string {
  return `${d.getDate()} ${MONTHS[d.getMonth()]}`;
}
export function longDate(d: Date): string {
  return `${WEEKDAYS[d.getDay()]} ${d.getDate()} ${MONTHS[d.getMonth()]} ${d.getFullYear()}`;
}
export function mmss(totalSeconds: number): string {
  const s = Math.max(0, Math.round(totalSeconds));
  const h = Math.floor(s / 3600);
  const m = Math.floor((s % 3600) / 60);
  const r = s % 60;
  const p = (n: number) => String(n).padStart(2, '0');
  return h > 0 ? `${h}:${p(m)}:${p(r)}` : `${m}:${p(r)}`;
}
export { MONTHS, WEEKDAYS };
