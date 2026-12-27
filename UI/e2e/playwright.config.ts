import { defineConfig } from '@playwright/test';

const desktop = { width: 1366, height: 768 };
const phone = { width: 412, height: 915 };

export default defineConfig({
  testDir: '.',
  outputDir: '../test-results',
  globalSetup: './setup.ts',
  fullyParallel: true,
  workers: process.env['CI'] ? 4 : 2,
  forbidOnly: !!process.env['CI'],
  reporter: process.env['CI'] ? [['list'], ['github'], ['html', { open: 'never', outputFolder: '../playwright-report' }]] : 'list',
  timeout: 120_000,
  expect: { timeout: 10_000 },
  use: {
    baseURL: process.env['E2E_URL'], // set by setup.ts
    timezoneId: 'Asia/Kolkata',
    contextOptions: { reducedMotion: 'reduce' },
    trace: 'retain-on-failure',
    // A second lock besides fixtures.ts: whatever is not on this computer goes to a proxy that doesn't exist
    launchOptions: { proxy: { server: 'http://127.0.0.1:9', bypass: 'localhost' } }
  },
  projects: [
    { name: 'desktop', use: { browserName: 'chromium', viewport: desktop } },
    { name: 'phone', use: { browserName: 'chromium', viewport: phone, hasTouch: true } },
    { name: 'firefox', use: { browserName: 'firefox', viewport: desktop } },
    { name: 'webkit', use: { browserName: 'webkit', viewport: phone } }
  ]
});
