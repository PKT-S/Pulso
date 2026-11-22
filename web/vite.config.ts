import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';

export default defineConfig({
  plugins: [react(), tailwindcss()],
  // Solo localhost por ahora; el acceso desde el móvil (LAN) se activará a propósito más adelante.
  server: {
    host: '127.0.0.1', port: 5173, strictPort: true,
    // In development the agent (port 7461) serves the API and the live feed.
    proxy: {
      '/api': 'http://127.0.0.1:7461',
      '/ws': { target: 'ws://127.0.0.1:7461', ws: true },
    },
  },
  preview: { host: '127.0.0.1', port: 4173, strictPort: true },
});
