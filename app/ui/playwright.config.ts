import { defineConfig } from '@playwright/test';

const port = 5196;

export default defineConfig({
  testDir: 'e2e',
  // All tests share the memory of one mock server.
  workers: 1,
  forbidOnly: !!process.env.CI,
  reporter: 'list',
  use: { baseURL: `http://localhost:${port}`, locale: 'de-AT', timezoneId: 'Europe/Vienna', trace: 'retain-on-failure' },
  webServer: { command: `pnpm dev --port ${port} --strictPort`, port, reuseExistingServer: false },
});
