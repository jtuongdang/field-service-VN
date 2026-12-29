import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: 'e2e', timeout: 60_000, fullyParallel: true, workers: 4, retries: 0, reporter: [['list']],
  outputDir: (process.env.FSVN_E2E_OUT ?? 'test-results') + '/artifacts',
  use: {
    baseURL: process.env.FSVN_E2E_URL ?? 'http://localhost:5187', channel: 'chrome', locale: 'vi-VN', timezoneId: 'Asia/Ho_Chi_Minh', trace: 'retain-on-failure', screenshot: 'only-on-failure', actionTimeout: 10_000,
  },
});
