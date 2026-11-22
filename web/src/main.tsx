import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import './styles.css';
import App from './App';
import { loadAgentHistory } from './data/history';
import { connectAgent } from './data/live';

/** Use the Pulso agent when it answers; otherwise fall back to sample data so the UI still works. */
async function bootstrap() {
  try {
    const r = await fetch('/api/status', { signal: AbortSignal.timeout(1500) });
    const s = r.ok ? await r.json() : null;
    if (s?.agent === 'Pulso') {
      await loadAgentHistory();
      connectAgent();
    }
  } catch { /* no agent: sample data */ }
  createRoot(document.getElementById('root')!).render(
    <StrictMode>
      <App />
    </StrictMode>,
  );
}
void bootstrap();
