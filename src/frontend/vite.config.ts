import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

const target = 'http://localhost:5080';

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    strictPort: true,
    proxy: {
      '/api': { target, changeOrigin: true },
      '/hubs': { target, ws: true, changeOrigin: true },
      '/route': { target, changeOrigin: true },
    },
  },
});
