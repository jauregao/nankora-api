import { defineConfig, devices } from '@playwright/test';
import './support/dns.ts';

export default defineConfig({
  testDir: './tests',
  globalSetup: './support/limpar-agenda.ts',
  outputDir: './results',
  // Os testes param e religam peças do mesmo ambiente: um de cada vez.
  workers: 1,
  fullyParallel: false,
  timeout: 120_000,
  expect: { timeout: 30_000 },
  forbidOnly: !!process.env.CI,
  // No CI a suíte roda em partes: cada uma grava um blob, e um job junta tudo no relatório.
  reporter: process.env.CI
    ? [['list'], ['blob']]
    : [
        ['list'],
        ['html', { outputFolder: './report', open: 'never' }],
        ['./support/summary-reporter.ts'],
      ],
  use: {
    ...devices['Desktop Chrome'],
    baseURL: 'http://localhost:5253',
    screenshot: 'on',
    video: 'on',
    trace: 'on',
  },
});
