import { defineConfig } from '@playwright/test'
const baseURL = process.env.PAPERONI_URL ?? 'http://127.0.0.1:4173'
export default defineConfig({
  testDir: 'tests',
  use: { baseURL, locale: 'en-US', launchOptions: { executablePath: process.env.CHROMIUM_PATH } },
  webServer: process.env.PAPERONI_URL
    ? undefined
    : { command: 'vite preview --host 127.0.0.1 --port 4173 --strictPort', url: baseURL },
  timeout: 15000,
})
