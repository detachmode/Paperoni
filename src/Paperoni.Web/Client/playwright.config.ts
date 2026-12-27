import {defineConfig} from '@playwright/test'

const integration = process.env.PAPERONI_INTEGRATION_URL
const baseURL = integration ?? process.env.PAPERONI_URL ?? 'http://127.0.0.1:4173'
export default defineConfig({
    testDir: 'tests',
    testMatch: integration ? '**/*.integration.ts' : '**/*.spec.ts',
    use: {baseURL, locale: 'en-US', launchOptions: {executablePath: process.env.CHROMIUM_PATH}},
    webServer:
        integration || process.env.PAPERONI_URL
            ? undefined
            : {command: 'vite preview --host 127.0.0.1 --port 4173 --strictPort', url: baseURL},
    timeout: integration ? 90000 : 15000,
})
