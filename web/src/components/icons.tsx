const base = { width: 18, height: 18, viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor', strokeWidth: 1.5, strokeLinecap: 'round' as const, strokeLinejoin: 'round' as const, 'aria-hidden': true };

export const IconLive = () => (
  <svg {...base}><path d="M3 12h4l2.5-6 4 12 2.5-6H21" /></svg>
);
export const IconAnalytics = () => (
  <svg {...base}><path d="M4 20V10M10 20V4M16 20v-7M21 20H3" /></svg>
);
export const IconPlay = () => (
  <svg {...base} width={14} height={14}><path d="M7 5l12 7-12 7V5z" /></svg>
);
export const IconPause = () => (
  <svg {...base} width={14} height={14}><path d="M8 5v14M16 5v14" /></svg>
);
export const IconBack = () => (
  <svg {...base} width={14} height={14}><path d="M15 6l-6 6 6 6" /></svg>
);
export const Mark = () => (
  <svg width="30" height="30" viewBox="0 0 32 32" aria-hidden="true">
    <defs>
      <linearGradient id="mark-g" x1="0" y1="0" x2="1" y2="1">
        <stop offset="0%" stopColor="#5b9cff" />
        <stop offset="100%" stopColor="#a78bfa" />
      </linearGradient>
    </defs>
    <rect width="32" height="32" rx="9" fill="#15151b" stroke="#2a2a34" />
    <path d="M5 19h6l3-9 4 14 3-8h6" fill="none" stroke="#2a3550" strokeWidth="2.6" strokeLinecap="round" strokeLinejoin="round" />
    <path className="mark-trace" d="M5 19h6l3-9 4 14 3-8h6" fill="none" stroke="url(#mark-g)" strokeWidth="2.6" strokeLinecap="round" strokeLinejoin="round" style={{ filter: 'drop-shadow(0 0 3px #5b9cff)' }} />
  </svg>
);
export const IconWidget = () => (
  <svg {...base} width={15} height={15}><rect x="3" y="4" width="18" height="15" rx="2" /><rect x="12" y="11" width="7" height="6" rx="1" fill="currentColor" stroke="none" /></svg>
);
