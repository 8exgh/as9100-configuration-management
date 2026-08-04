import { defineConfig, devices } from '@playwright/test'

/**
 * Runs against a fully deployed stack (web + api + postgres) — nothing is mocked. Point
 * E2E_BASE_URL at the SPA origin; it defaults to the Vite dev server. In the dockerized
 * run (docker-compose.e2e.yml) it is http://web, the nginx container.
 */
export default defineConfig({
  timeout: 60_000,
  expect: { timeout: 15_000 },
  // One worker: every test shares the same event store, and the specs read the register
  // and approval queue as whole views.
  workers: 1,
  retries: process.env.CI ? 1 : 0,
  reporter: [['list'], ['html', { open: 'never' }]],
  globalSetup: './global-setup.ts',
  use: {
    baseURL: process.env.E2E_BASE_URL ?? 'http://localhost:5173',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    ...devices['Desktop Chrome'],
  },
  projects: [
    { name: 'e2e', testDir: './tests' },
    {
      name: 'screenshots',
      testDir: './screenshots',
      use: {
        ...devices['Desktop Chrome'],
        viewport: { width: 1440, height: 960 },
        deviceScaleFactor: 2,
      },
    },
  ],
})
