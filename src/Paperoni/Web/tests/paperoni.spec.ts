import { expect, test } from '@playwright/test'
import type { Album } from '../src/api'

const album: Album = {
  id: -1,
  name: 'Receipt',
  caption: 'Groceries',
  date: '2026-04-15T12:10:00Z',
  pages: 1,
  photoCount: 1,
  status: 'Ready',
  hasPreview: true,
  version: 'a',
  hasImages: true,
  hasPdf: true,
  hasMarkdown: true,
  pdfSize: 1234,
  archived: false,
  report: null,
}
const image = '../../../test/Paperoni.Ai.Tests/Images/example-doc.png'

test.beforeEach(async ({ page }) => {
  await page.route('**/config', (r) =>
    r.fulfill({ json: { summaryModel: 'summary', chatModel: 'chat' } }),
  )
  await page.route('**/albums', (r) =>
    r.fulfill({
      json: [
        album,
        {
          ...album,
          id: 'doc-x',
          name: 'Letter',
          archived: true,
          hasImages: false,
          hasPdf: false,
          photoCount: 0,
        },
      ],
    }),
  )
  await page.route('**/albums/search?*', (r) => r.fulfill({ json: ['doc-x'] }))
  await page.route('**/albums/*/md?*', (r) =>
    r.fulfill({ json: { html: '<pre>metadata</pre><h1>Example</h1>', markdown: 'Example' } }),
  )
  await page.route('**/albums/*/logs', (r) => r.fulfill({ json: { logText: 'Completed', status: 'Ready' } }))
  await page.route(/\/albums\/.*\/(thumbnail|pages|photos)/, (r) => r.fulfill({ path: image }))
  await page.route(/\/drafts\/[^/]+\/pages\/[^/]+\/(preview|source)/, (r) => r.fulfill({ path: image }))
  await page.route('**/drafts', (r) => {
    if (r.request().method() === 'POST') {
      return r.fulfill({
        json: { draftId: '0123456789abcdef0123456789abcdef', redoAlbumId: null, caption: '', keepOriginal: false, pages: [] },
      })
    }
    return r.fallback()
  })
  await page.route('**/drafts?redo=*', (r) =>
    r.fulfill({
      json: {
        draftId: '0123456789abcdef0123456789abcdef',
        redoAlbumId: -1,
        caption: 'Groceries',
        keepOriginal: false,
        pages: [
          {
            id: 'p1',
            bytes: 1234,
            rotation: 0,
            full: false,
            corners: null,
            detected: null,
            bestPreset: null,
            activePreset: null,
            presets: [],
            previewUrl: '/drafts/0123456789abcdef0123456789abcdef/pages/p1/preview?v=1',
            sourceUrl: '/drafts/0123456789abcdef0123456789abcdef/pages/p1/source?v=1',
          },
        ],
      },
    }),
  )
  await page.route('**/drafts/*/pages', (r) =>
    r.fulfill({
      json: {
        draftId: '0123456789abcdef0123456789abcdef',
        redoAlbumId: null,
        caption: '',
        keepOriginal: false,
        pages: [
          {
            id: 'p1',
            bytes: 1234,
            rotation: 0,
            full: false,
            corners: null,
            detected: null,
            bestPreset: null,
            activePreset: null,
            presets: [],
            previewUrl: '/drafts/0123456789abcdef0123456789abcdef/pages/p1/preview?v=1',
            sourceUrl: '/drafts/0123456789abcdef0123456789abcdef/pages/p1/source?v=1',
          },
        ],
      },
    }),
  )
  await page.route('**/drafts/*/submit', (r) => r.fulfill({ status: 202, json: { id: -2 } }))
  await page.route(/\/drafts\/[^/]+$/, (r) => {
    if (r.request().method() === 'DELETE') return r.fulfill({ status: 204 })
    if (r.request().method() === 'PATCH') {
      const body = r.request().postDataJSON() as { keepOriginal?: boolean }
      return r.fulfill({
        json: {
          draftId: '0123456789abcdef0123456789abcdef',
          redoAlbumId: null,
          caption: '',
          keepOriginal: Boolean(body?.keepOriginal),
          pages: [
            {
              id: 'p1',
              bytes: 1234,
              rotation: 0,
              full: false,
              corners: null,
              detected: null,
              bestPreset: null,
              activePreset: null,
              presets: [],
              previewUrl: '/drafts/0123456789abcdef0123456789abcdef/pages/p1/preview?v=2',
              sourceUrl: '/drafts/0123456789abcdef0123456789abcdef/pages/p1/source?v=2',
            },
          ],
        },
      })
    }
    return r.fallback()
  })
  await page.route('**/chat', (r) =>
    r.fulfill({
      json: { reply: 'See receipt', html: '<p>See receipt</p>', sources: [{ name: 'Receipt', albumId: -1 }] },
    }),
  )
  await page.goto('/')
  await expect(page.locator('.album-card')).toHaveCount(2)
})
test.afterEach(async ({ page }) => {
  expect(await page.pageErrors()).toEqual([])
})

test('search, language, and browser preferences', async ({ page }) => {
  const requests = await page.evaluate(() => performance.getEntriesByType('resource').map((e) => e.name))
  expect(requests.some((url) => /\/(upload-|Chat-|Viewer-|pdf.min|de-)/.test(url))).toBe(false)
  await page.locator('#themeToggle').click()
  await page.locator('#options').click()
  await expect(page.locator('#modelChat')).toHaveText('chat')
  await page.locator('#languageSelect').selectOption('de')
  await expect(page.locator('html')).toHaveAttribute('lang', 'de')
  await page.locator('#settings .close').click()
  await page.reload()
  await expect(page.locator('#settings-title')).toHaveText('Einstellungen')
  const input = page.locator('#searchInput')
  if (!(await input.isVisible())) await page.locator('#searchToggle').click()
  await input.fill('abstract')
  await expect(page.locator('.card-title')).toHaveText('Letter')
  await page.locator('.title-btn').click()
  await expect(page.locator('.frontmatter-box')).toContainText('metadata')
  await page.locator('#clearSearch').click()
  await expect(page.locator('.album-card')).toHaveCount(2)
})

test('viewer tabs, zoom and mobile dialog', async ({ page }) => {
  await page.locator('.pdf:visible').click()
  await expect(page.locator('#document img')).toBeVisible()
  await page.locator('#zoomIn').click()
  await expect(page.locator('#zoomReset')).toHaveText('125%')
  await page.locator('#md').click()
  await expect(page.locator('.markdown-sheet h1')).toHaveText('Example')
  await page.locator('#photosTab').click()
  await expect(page.locator('#document img')).toHaveAttribute('src', '/albums/-1/photos/1')
  await page.locator('#logsTab').click()
  await expect(page.locator('.log-console')).toHaveText('Completed')
  await page.setViewportSize({ width: 390, height: 844 })
  await expect(page.locator('#album:modal')).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(page.locator('#album')).toHaveCount(0)
  await page.locator('.pdf:visible').click()
  await expect(page.locator('#album:modal')).toBeVisible()
  await page.locator('#album .close').click()
  await expect(page.locator('#album')).toHaveCount(0)
})

test('chat reopens a cited document and preserves history', async ({ page }) => {
  await page.locator('#aiChatBtn').click()
  await page.locator('.ai-chip').first().click()
  await page.locator('.ai-sources a').click()
  await expect(page.locator('#title')).toHaveText('Receipt')
  await page.locator('#aiChatBtn').click()
  await expect(page.locator('.ai-msg-bot')).toContainText('See receipt')
  await page.locator('#aiChatClear').click()
  await expect(page.locator('#aiChatEmpty')).toBeVisible()
})

test('stage a photo, edit, upload, then reopen for redo', async ({ page }) => {
  await page.locator('#files').setInputFiles(image)
  await expect(page.locator('#camPreviewImg')).toBeVisible()
  await page.locator('#camEdit').click()
  await expect(page.locator('#editor')).toBeVisible()
  await page.locator('#editor .close').click()
  const request = page.waitForRequest((r) => r.method() === 'POST' && r.url().includes('/drafts/') && r.url().endsWith('/submit'))
  await page.locator('#generate').click()
  expect((await request).headers()['x-paperoni']).toBe('1')
  await expect(page.locator('#cameraModal')).not.toBeVisible()
  await page.locator('.retry:visible').click()
  await expect(page.locator('#generate')).toBeEnabled()
  await page.locator('#camClose').click()
  await page.locator('#confirmDiscard').click()
  await expect(page.locator('#cameraModal')).not.toBeVisible()
})

test('PDF.js renders a library PDF without server previews', async ({ page }) => {
  const pdf = await page.pdf({ pageRanges: '1' })
  await page.route('**/albums/doc-multi/pdf?*', (r) => r.fulfill({ body: pdf, contentType: 'application/pdf' }))
  await page.route('**/albums', (r) =>
    r.fulfill({
      json: [{ ...album, id: 'doc-multi', archived: true, hasImages: false, hasPreview: false, photoCount: 0, pages: 3 }],
    }),
  )
  await page.reload()
  await expect(page.locator('.more-pill')).toHaveText('+2')
  await page.locator('.more-badge').click()
  await expect(page.locator('#document canvas')).toBeVisible()
  await page.locator('#album .close').click()
  await expect(page.locator('#document')).toHaveCount(0)
})

test('camera capture stages a page and stops the video on discard', async ({ page }) => {
  await page.evaluate(() => {
    const canvas = document.createElement('canvas')
    canvas.width = 640
    canvas.height = 480
    const draw = canvas.getContext('2d')!
    draw.fillStyle = 'white'
    draw.fillRect(0, 0, 640, 480)
    const stream = canvas.captureStream(10)
    navigator.mediaDevices.getUserMedia = async () => stream
    Object.defineProperty(window, 'ImageCapture', { value: undefined })
  })
  await page.locator('#take').click()
  await page.locator('#camShutter').click()
  await expect(page.locator('#camStrip .cam-thumb')).toHaveCount(1)
  await page.locator('#camClose').click()
  await page.locator('#confirmDiscard').click()
  await expect(page.locator('#camVideo')).toHaveJSProperty('srcObject', null)
})

test('details tab delete button confirms, handles permission errors, and deletes album', async ({ page }) => {
  await page.locator('.pdf:visible').click()
  await page.locator('#logsTab').click()
  await expect(page.locator('#deleteAlbumBtn')).toBeVisible()
  await page.locator('#deleteAlbumBtn').click()
  await expect(page.locator('#confirmDeleteAlbumBtn')).toBeVisible()

  await page.route('**/albums/-1', (r) =>
    r.request().method() === 'DELETE'
      ? r.fulfill({ status: 403, json: { code: 'permission_denied', error: 'Access denied' } })
      : r.fallback(),
  )
  await page.locator('#confirmDeleteAlbumBtn').click()
  await expect(page.locator('#deleteError')).toContainText('missing write permissions')
  await expect(page.locator('#album')).toBeVisible()

  await page.unroute('**/albums/-1')
  let deleteHeader = ''
  await page.route('**/albums/-1', (r) => {
    if (r.request().method() === 'DELETE') {
      deleteHeader = r.request().headers()['x-paperoni'] || ''
      return r.fulfill({ status: 204 })
    }
    return r.fallback()
  })
  await page.locator('#confirmDeleteAlbumBtn').click()
  await expect(page.locator('#album')).toHaveCount(0)
  expect(deleteHeader).toBe('1')
})

test('crop editor uses Auto crop label and toggles keep original via server draft', async ({ page }) => {
  const detectedCorners = [
    { x: 0.1, y: 0.1 },
    { x: 0.9, y: 0.1 },
    { x: 0.9, y: 0.9 },
    { x: 0.1, y: 0.9 },
  ]
  await page.unroute('**/drafts/*/pages')
  await page.route('**/drafts/*/pages', (r) =>
    r.fulfill({
      json: {
        draftId: '0123456789abcdef0123456789abcdef',
        redoAlbumId: null,
        caption: '',
        keepOriginal: false,
        pages: [
          {
            id: 'p1',
            bytes: 1234,
            rotation: 0,
            full: false,
            corners: null,
            detected: detectedCorners,
            bestPreset: 'lines',
            activePreset: 'lines',
            presets: [
              {
                id: 'lines',
                label: 'Auto crop',
                cropPercent: 36,
                recommended: true,
                corners: detectedCorners,
              },
            ],
            previewUrl: '/drafts/0123456789abcdef0123456789abcdef/pages/p1/preview?v=1',
            sourceUrl: '/drafts/0123456789abcdef0123456789abcdef/pages/p1/source?v=1',
          },
        ],
      },
    }),
  )

  await page.locator('#files').setInputFiles(image)
  await expect(page.locator('#colorAutoLevel')).toHaveAttribute('aria-pressed', 'true')
  await expect(page.locator('#colorKeepOriginal')).toHaveAttribute('aria-pressed', 'false')

  await page.locator('#camEdit').click()
  await expect(page.locator('#presets .preset-chip').first()).toContainText('Auto crop')
  await expect(page.locator('#presets .preset-chip').first()).not.toContainText('Lines')
  await page.locator('#editor .close').click()

  const patchPromise = page.waitForRequest((r) => r.method() === 'PATCH' && r.url().includes('/drafts/'))
  await page.locator('#colorKeepOriginal').click()
  expect((await patchPromise).postDataJSON()).toEqual({ keepOriginal: true })
  await expect(page.locator('#colorKeepOriginal')).toHaveAttribute('aria-pressed', 'true')

  const submitPromise = page.waitForRequest((r) => r.method() === 'POST' && r.url().endsWith('/submit'))
  await page.locator('#generate').click()
  expect((await submitPromise).headers()['x-paperoni']).toBe('1')
})
