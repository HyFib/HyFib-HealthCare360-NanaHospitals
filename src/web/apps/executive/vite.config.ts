import { fileURLToPath, URL } from 'node:url';
import react from '@vitejs/plugin-react';
import { defineConfig } from 'vite';
import { configDefaults } from 'vitest/config';

// The executive dashboard is served by the HC360 Server at /executive on an address of its own (port 7363, which listens
// on the server PC alone): a Cloudflare Tunnel, or Tailscale, carries it to the internet, and it answers nothing but the
// dashboard and its sign-in (DEPLOYMENT.md, "The executive dashboard from outside the hospital"). During development Vite
// proxies /api to that address of the local server (self-signed LAN certificate → secure: false), so start the server
// with ExecutiveDashboard:Enabled set.
const server = process.env.HC360_EXECUTIVE_SERVER ?? 'https://localhost:7363';

export default defineConfig({
  base: '/executive/',
  plugins: [react()],
  resolve: {
    alias: { '@': fileURLToPath(new URL('./src', import.meta.url)) },
  },
  server: {
    port: 5363,
    strictPort: true,
    proxy: {
      '/api': { target: server, changeOrigin: true, secure: false },
    },
  },
  build: {
    // The dashboard owns this folder only; the staff app builds into the parent wwwroot and never touches it.
    outDir: '../../../server/HyFib.HealthCare360.Server/wwwroot/executive',
    emptyOutDir: true,
    sourcemap: false,
    // One script of about 180 kB compressed, read once and then kept (/executive/assets is cached as immutable).
    chunkSizeWarningLimit: 1200,
  },
  test: {
    environment: 'jsdom',
    globals: true,
    setupFiles: ['./src/test/setup.ts'],
    // a11y/*.spec.ts are Playwright's: the built app in a browser (pnpm test:a11y).
    exclude: [...configDefaults.exclude, 'a11y/**'],
    // As in the staff app and the portal: when the suites run side by side (pnpm -r test, as CI does) a test that drives
    // Fluent components can take longer than the 5 s default.
    testTimeout: 20_000,
  },
});
