import { defineConfig, devices } from '@playwright/test';

// The walkthrough runs against the live system (portal, refund agent, identity provider), so it
// is not part of `npm run check`; start the system first, then run `npm run e2e`.
const baseURL = process.env.PORTAL_URL ?? 'http://localhost:8082';
const slowMo = Number(process.env.DEMO_SLOW_MO ?? '400');

export default defineConfig({
  testDir: './e2e',
  outputDir: './test-results',
  fullyParallel: false,
  workers: 1,
  retries: 0,
  timeout: 5 * 60_000,
  expect: { timeout: 30_000 },
  reporter: [['list'], ['html', { open: 'never', outputFolder: './playwright-report' }]],
  use: {
    baseURL,
    video: 'on',
    trace: 'retain-on-failure',
    launchOptions: { slowMo },
  },
  projects: [
    {
      name: 'chromium',
      use: { ...devices['Desktop Chrome'], viewport: { width: 1280, height: 800 } },
    },
  ],
});
