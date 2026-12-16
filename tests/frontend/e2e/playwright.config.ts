import path from 'node:path';
import { defineConfig } from '@playwright/test';

const appDir = path.resolve(__dirname, '../../../src/frontend/sankrav-garage');

export default defineConfig({
  testDir: '.',
  workers: 1,
  fullyParallel: false,
  retries: 0,
  use: {
    baseURL: 'http://127.0.0.1:4300',
    browserName: 'chromium',
    viewport: { width: 360, height: 800 },
    locale: 'en-IN',
    timezoneId: 'Asia/Kolkata',
    serviceWorkers: 'block',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  webServer: {
    cwd: appDir,
    command: 'bun x ng serve --host 127.0.0.1 --port 4300',
    url: 'http://127.0.0.1:4300',
    timeout: 120_000,
    reuseExistingServer: false,
  },
});
