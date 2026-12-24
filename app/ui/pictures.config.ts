import { defineConfig } from '@playwright/test';

const port = 5191;

/** When the pictures are taken. The forecast of the samples has rain and snow, so it is November. */
export const MOMENT = '2026-11-12T09:00:00Z';

export default defineConfig({
  testDir: 'pictures',
  fullyParallel: true,
  workers: 3,
  forbidOnly: !!process.env.CI,
  reporter: 'list',
  use: { baseURL: `http://localhost:${port}`, locale: 'en-GB', timezoneId: 'Europe/Vienna', contextOptions: { reducedMotion: 'reduce' } },
  webServer: { command: `pnpm dev --port ${port} --strictPort`, port, reuseExistingServer: false, env: { MOCK_NOW: MOMENT } },
});
