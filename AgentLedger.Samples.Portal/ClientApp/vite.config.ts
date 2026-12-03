import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// The BFF host; the dev server forwards everything it serves so the app also works on port 5173.
const portal = 'http://localhost:8082';
const proxied = ['/bff', '/api', '/signin-oidc', '/signout-callback-oidc', '/health'];

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    strictPort: true,
    proxy: Object.fromEntries(proxied.map((path) => [path, { target: portal }])),
  },
  build: {
    outDir: 'dist',
    emptyOutDir: true,
    rolldownOptions: {
      output: {
        // The libraries change less often than the app, so browsers keep them cached across releases.
        codeSplitting: {
          groups: [
            { name: 'mui', test: /[\\/]node_modules[\\/](@mui|@emotion)[\\/]/ },
            { name: 'vendor', test: /[\\/]node_modules[\\/]/ },
          ],
        },
      },
    },
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    include: ['src/**/*.test.{ts,tsx}'],
    restoreMocks: true,
  },
});
