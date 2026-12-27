import { expect, test } from '@playwright/test'

test('keeps pages beyond the AI limit and shows the configured range', async ({ page }) => {
  await page.route('**/config', (route) => route.fulfill({ json: { aiMaxPages: 2 } }))
  await page.route('**/albums', (route) => route.fulfill({ json: [] }))
  await page.route('**/corners', (route) => route.fulfill({ json: { presets: [] } }))
  const config = page.waitForResponse('**/config')
  await page.goto('/')
  await config
  const image = '../../../test/Paperoni.Ai.Tests/Images/red.png'
  await page.locator('#files').setInputFiles(Array(21).fill(image))
  await expect(page.locator('.cam-thumb')).toHaveCount(21)
  await expect(page.locator('#camHint')).toHaveText('AI sees pages 1–2. The PDF includes all pages.')
  await expect(page.locator('#camAddFiles')).toBeEnabled()
  await expect(page.locator('#generate')).toBeEnabled()
})
