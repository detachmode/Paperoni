import {expect, test} from '@playwright/test'
import type {Album} from '../src/shared/api'

const album: Album = {
    id: -1,
    name: 'Receipt',
    userInstruction: 'Groceries',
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
const image = '../../../test/Images/example-doc.png'

test.beforeEach(async ({page}) => {
    await page.route('**/config', (r) =>
        r.fulfill({json: {summaryModel: 'summary', chatModel: 'chat'}}),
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
    await page.route('**/albums/search?*', (r) => r.fulfill({json: ['doc-x']}))
    await page.route('**/albums/*/md?*', (r) =>
        r.fulfill({json: {html: '<pre>metadata</pre><h1>Example</h1>', markdown: 'Example'}}),
    )
    await page.route('**/albums/*/logs', (r) => r.fulfill({json: {logText: 'Completed', status: 'Ready'}}))
    await page.route(/\/albums\/.*\/(thumbnail|pages|photos)/, (r) => r.fulfill({path: image}))
    await page.route('**/corners', (r) => r.fulfill({json: {presets: []}}))
    await page.route('**/chat', (r) =>
        r.fulfill({
            json: {reply: 'See receipt', html: '<p>See receipt</p>', sources: [{name: 'Receipt', albumId: -1}]},
        }),
    )
    await page.goto('/')
    await expect(page.locator('.album-card')).toHaveCount(2)
})
test.afterEach(async ({page}) => {
    expect(await page.pageErrors()).toEqual([])
})

test('search, language, and browser preferences', async ({page}) => {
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

test('viewer tabs, zoom and mobile dialog', async ({page}) => {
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
    await page.setViewportSize({width: 390, height: 844})
    await expect(page.locator('#album:modal')).toBeVisible()
    await page.keyboard.press('Escape')
    await expect(page.locator('#album')).toHaveCount(0)
    await page.locator('.pdf:visible').click()
    await expect(page.locator('#album:modal')).toBeVisible()
    await page.locator('#album .close').click()
    await expect(page.locator('#album')).toHaveCount(0)
})

test('chat reopens a cited document and preserves history', async ({page}) => {
    await page.locator('#aiChatBtn').click()
    await page.locator('.ai-chip').first().click()
    await page.locator('.ai-sources a').click()
    await expect(page.locator('#title')).toHaveText('Receipt')
    await page.locator('#aiChatBtn').click()
    await expect(page.locator('.ai-msg-bot')).toContainText('See receipt')
    await page.locator('#aiChatClear').click()
    await expect(page.locator('#aiChatEmpty')).toBeVisible()
})

test('chat opens an unmatched cited document via JSON in the viewer', async ({page}) => {
    await page.route('**/chat', (r) =>
        r.fulfill({
            json: {
                reply: 'See external note',
                html: '<p>See external note</p>',
                sources: [{name: 'External Note'}],
            },
        }),
    )
    await page.route('**/chat/document?*', (r) =>
        r.fulfill({
            json: {
                name: 'External Note',
                html: '<pre>date: 2026-12-25</pre><h1>External Note</h1><p>Total: 72.31 EUR</p>',
                markdown: '---\ndate: 2026-12-25\n---\n# External Note\nTotal: 72.31 EUR',
            },
        }),
    )
    await page.locator('#aiChatBtn').click()
    await page.locator('.ai-chip').first().click()
    await page.locator('.ai-sources a').click()
    await expect(page.locator('#title')).toHaveText('External Note')
    await expect(page.locator('.frontmatter-box')).toContainText('date: 2026-12-25')
    await expect(page.locator('.markdown-sheet')).toContainText('Total: 72.31 EUR')
    await expect(page.locator('#download')).toHaveAttribute(
        'href',
        '/chat/document?name=External+Note&download=true',
    )
})

test('stage a photo, edit, upload, then reopen for redo', async ({page}) => {
    await page.locator('#files').setInputFiles(image)
    await page.locator('#camEdit').click()
    await expect(page.locator('#editor')).toBeVisible()
    await page.locator('#editor .close').click()
    await page.route('**/albums', (r) =>
        r.request().method() === 'POST' ? r.fulfill({status: 202, json: {id: -2}}) : r.fallback(),
    )
    const request = page.waitForRequest((r) => r.method() === 'POST' && r.url().endsWith('/albums'))
    await page.locator('#generate').click()
    expect((await request).headers()['x-paperoni']).toBe('1')
    await expect(page.locator('#cameraModal')).not.toBeVisible()
    await page.locator('.retry:visible').click()
    await expect(page.locator('#generate')).toBeEnabled()
    await page.locator('#camClose').click()
    await page.locator('#confirmDiscard').click()
    await expect(page.locator('#cameraModal')).not.toBeVisible()
})

test('PDF.js renders a library PDF without server previews', async ({page}) => {
    const pdf = await page.pdf({pageRanges: '1'})
    await page.route('**/albums/doc-multi/pdf?*', (r) => r.fulfill({body: pdf, contentType: 'application/pdf'}))
    await page.route('**/albums', (r) =>
        r.fulfill({
            json: [{
                ...album,
                id: 'doc-multi',
                archived: true,
                hasImages: false,
                hasPreview: false,
                photoCount: 0,
                pages: 3
            }],
        }),
    )
    await page.reload()
    await expect(page.locator('.more-pill')).toHaveText('+2')
    await page.locator('.more-badge').click()
    await expect(page.locator('#document canvas')).toBeVisible()
    await page.locator('#album .close').click()
    await expect(page.locator('#document')).toHaveCount(0)
})

test('camera capture stages a page, toggles flash when supported, and stops the video on discard', async ({
                                                                                                              page,
                                                                                                          }) => {
    await page.evaluate(() => {
        const canvas = document.createElement('canvas')
        canvas.width = 640
        canvas.height = 480
        const draw = canvas.getContext('2d')!
        draw.fillStyle = 'white'
        draw.fillRect(0, 0, 640, 480)
        const stream = canvas.captureStream(10)
        const track = stream.getVideoTracks()[0] as MediaStreamTrack & {
            getCapabilities?: () => Record<string, unknown>
            applyConstraints?: (constraints: unknown) => Promise<void>
        }
        const calls: unknown[] = []
        ;(window as unknown as { __torchCalls: unknown[] }).__torchCalls = calls
        track.getCapabilities = () => ({torch: true})
        track.applyConstraints = async (constraints: unknown) => {
            calls.push(constraints)
        }
        navigator.mediaDevices.getUserMedia = async () => stream
        Object.defineProperty(window, 'ImageCapture', {value: undefined})
    })
    await page.locator('#take').click()
    await expect(page.locator('#camTorch')).toBeVisible()
    await expect(page.locator('#camTorch')).toHaveAttribute('aria-pressed', 'false')
    await page.locator('#camTorch').click()
    await expect(page.locator('#camTorch')).toHaveAttribute('aria-pressed', 'true')
    await page.locator('#camTorch').click()
    await expect(page.locator('#camTorch')).toHaveAttribute('aria-pressed', 'false')
    const torchCalls = await page.evaluate(
        () => (window as unknown as { __torchCalls: unknown[] }).__torchCalls,
    )
    expect(torchCalls).toEqual([{advanced: [{torch: true}]}, {advanced: [{torch: false}]}])

    await page.locator('#camShutter').click()
    await expect(page.locator('#camStrip .cam-thumb')).toHaveCount(1)
    await page.locator('#camClose').click()
    await page.locator('#confirmDiscard').click()
    await expect(page.locator('#camVideo')).toHaveJSProperty('srcObject', null)
})

test('details tab delete button confirms, handles permission errors, and deletes album', async ({page}) => {
    await page.locator('.pdf:visible').click()
    await page.locator('#logsTab').click()
    await expect(page.locator('#deleteAlbumBtn')).toBeVisible()
    await page.locator('#deleteAlbumBtn').click()
    await expect(page.locator('#confirmDeleteAlbumBtn')).toBeVisible()

    await page.route('**/albums/-1', (r) =>
        r.request().method() === 'DELETE'
            ? r.fulfill({status: 403, json: {code: 'permission_denied', error: 'Access denied'}})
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
            return r.fulfill({status: 204})
        }
        return r.fallback()
    })
    await page.locator('#confirmDeleteAlbumBtn').click()
    await expect(page.locator('#album')).toHaveCount(0)
    expect(deleteHeader).toBe('1')
})

test('crop editor uses Auto crop label, submits first-image crop, and toggles keep original', async ({page}) => {
    const detectedCorners = [
        {x: 0.1, y: 0.1},
        {x: 0.9, y: 0.1},
        {x: 0.9, y: 0.9},
        {x: 0.1, y: 0.9},
    ]
    await page.unroute('**/corners')
    await page.route('**/corners', (r) =>
        r.fulfill({
            json: {
                corners: detectedCorners,
                bestPreset: 'lines',
                presets: [
                    {
                        id: 'lines',
                        label: 'Lines',
                        cropPercent: 36,
                        recommended: true,
                        corners: detectedCorners,
                    },
                ],
            },
        }),
    )

    await page.locator('#files').setInputFiles(image)
    await expect(page.locator('#camColorMode')).toHaveAttribute('aria-pressed', 'true')

    await page.locator('#camEdit').click()
    await expect(page.locator('#presets .preset-chip').first()).toContainText('Auto crop')
    await expect(page.locator('#presets .preset-chip').first()).not.toContainText('Lines')
    await page.locator('#editor .close').click()

    await page.locator('#camColorMode').click()
    await expect(page.locator('#camColorMode')).toHaveAttribute('aria-pressed', 'false')

    await page.route('**/albums', (r) =>
        r.request().method() === 'POST' ? r.fulfill({status: 202, json: {id: -2}}) : r.fallback(),
    )
    const requestPromise = page.waitForRequest((r) => r.method() === 'POST' && r.url().endsWith('/albums'))
    await page.locator('#generate').click()
    const bodyText = (await requestPromise).postData() || ''
    expect(bodyText).toContain('name="metadata"')
    expect(bodyText).toContain('"keepOriginal":true')
    expect(bodyText).toContain('"corners":[')
})

test('studio supports swiping and arrow keys between photos with no mobile overflow', async ({page}) => {
    await page.setViewportSize({width: 390, height: 844})
    await page.locator('#files').setInputFiles([image, image, image])
    await expect(page.locator('#cameraModal')).toBeVisible()
    await expect(page.locator('#studioPageLabel')).toHaveText('3 / 3')

    const overflow = await page.evaluate(() => {
        const surface = document.querySelector('#cameraModal .camera-surface') as HTMLElement
        return surface.scrollWidth - surface.clientWidth
    })
    expect(overflow).toBeLessThanOrEqual(0)

    const stage = page.locator('#cameraStage')
    const box = (await stage.boundingBox())!
    const y = box.y + box.height * 0.45

    // Swipe right (previous page: 3 -> 2)
    await page.mouse.move(box.x + box.width * 0.25, y)
    await page.mouse.down()
    await page.mouse.move(box.x + box.width * 0.78, y, {steps: 6})
    await page.mouse.up()
    await expect(page.locator('#studioPageLabel')).toHaveText('2 / 3')

    // Swipe right again (2 -> 1)
    await page.mouse.move(box.x + box.width * 0.25, y)
    await page.mouse.down()
    await page.mouse.move(box.x + box.width * 0.78, y, {steps: 6})
    await page.mouse.up()
    await expect(page.locator('#studioPageLabel')).toHaveText('1 / 3')

    // Swipe left (next page: 1 -> 2)
    await page.mouse.move(box.x + box.width * 0.78, y)
    await page.mouse.down()
    await page.mouse.move(box.x + box.width * 0.22, y, {steps: 6})
    await page.mouse.up()
    await expect(page.locator('#studioPageLabel')).toHaveText('2 / 3')

    // Keyboard arrow navigation (2 -> 3 -> 2)
    await page.keyboard.press('ArrowRight')
    await expect(page.locator('#studioPageLabel')).toHaveText('3 / 3')
    await page.keyboard.press('ArrowLeft')
    await expect(page.locator('#studioPageLabel')).toHaveText('2 / 3')

    await page.locator('#camClose').click()
    await page.locator('#confirmDiscard').click()
})

test('redo restores saved full-page and manual corner selections', async ({page}) => {
    const savedCorners = [
        {x: 0.15, y: 0.1},
        {x: 0.85, y: 0.1},
        {x: 0.85, y: 0.9},
        {x: 0.15, y: 0.9},
    ]
    await page.unroute('**/albums')
    await page.route('**/albums', (r) =>
        r.fulfill({
            json: [
                {
                    ...album,
                    pages: 2,
                    photoCount: 2,
                    pageOptions: [{full: true, corners: null}, {full: false, corners: savedCorners}],
                },
            ],
        }),
    )
    await page.route('**/albums/-1', (r) =>
        r.request().method() === 'PUT' ? r.fulfill({status: 202, json: {id: -1}}) : r.fallback(),
    )

    await page.reload()
    await page.locator('.retry:visible').click()
    await expect(page.locator('#camStrip .cam-thumb')).toHaveCount(2)
    await expect(page.locator('#generate')).toBeEnabled()

    const requestPromise = page.waitForRequest((r) => r.method() === 'PUT' && r.url().endsWith('/albums/-1'))
    await page.locator('#generate').click()
    const bodyText = (await requestPromise).postData() || ''
    expect(bodyText).toContain('name="metadata"')
    expect(bodyText).toContain('"full":true')
    expect(bodyText).toContain(JSON.stringify(savedCorners))
})

test('desktop card click preserves card position on pane open, switch, and close', async ({page}) => {
    await page.setViewportSize({width: 1400, height: 900})
    const many: Album[] = Array.from({length: 24}, (_, i) => ({
        ...album,
        id: i + 1,
        name: `Document ${i + 1}`,
        date: `2026-04-${String(24 - i).padStart(2, '0')}T12:00:00Z`,
    }))
    await page.unroute('**/albums')
    await page.route('**/albums', (r) => r.fulfill({json: many}))
    await page.reload()
    await expect(page.locator('.album-card')).toHaveCount(24)
    await page.evaluate(() => Promise.all(document.getAnimations().map((a) => a.finished)))

    // Pick a card visible in the upper half while scrolled to latest (following = true)
    const picked = await page.evaluate(() => {
        const thread = document.getElementById('thread')!
        const threadRect = thread.getBoundingClientRect()
        const sections = Array.from(thread.querySelectorAll<HTMLElement>('section[data-id]'))
        const candidate = sections.find((s) => {
            const r = s.getBoundingClientRect()
            return r.top >= threadRect.top + 10 && r.bottom <= threadRect.bottom - 140
        })!
        return {id: candidate.dataset.id!, offset: candidate.getBoundingClientRect().top - threadRect.top}
    })

    // 1. Opening detail pane shrinks the grid; clicked card must stay anchored (not yanked to bottom by ResizeObserver)
    await page.locator(`section[data-id="${picked.id}"] .title-btn`).click()
    await expect(page.locator('#album[open]')).toBeVisible()
    // Wait two animation frames so ResizeObserver has definitely fired
    await page.evaluate(() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r))))

    const afterOpen = await page.evaluate((id) => {
        const thread = document.getElementById('thread')!
        const dock = document.querySelector<HTMLElement>('.composer-dock')!
        const threadRect = thread.getBoundingClientRect()
        const cardRect = thread.querySelector<HTMLElement>(`section[data-id="${id}"]`)!.getBoundingClientRect()
        return {
            offset: cardRect.top - threadRect.top,
            topVisible: cardRect.top >= threadRect.top + 16,
            clearsDock: cardRect.bottom <= dock.getBoundingClientRect().top,
            scrollTop: thread.scrollTop,
        }
    }, picked.id)

    expect(afterOpen.topVisible).toBe(true)
    expect(afterOpen.clearsDock).toBe(true)
    expect(
        Math.abs(afterOpen.offset - picked.offset),
        JSON.stringify({picked, afterOpen}),
    ).toBeLessThan(24)

    // 2. Clicking another fully visible card while pane is already open must not jump scrollTop
    const siblingId = await page.evaluate((currentId) => {
        const thread = document.getElementById('thread')!
        const dock = document.querySelector<HTMLElement>('.composer-dock')!
        const threadRect = thread.getBoundingClientRect()
        const safeBottom = dock.getBoundingClientRect().top - 16
        const other = Array.from(thread.querySelectorAll<HTMLElement>('section[data-id]')).find((s) => {
            if (s.dataset.id === currentId) return false
            const r = s.getBoundingClientRect()
            return r.top >= threadRect.top + 18 && r.bottom <= safeBottom
        })
        return other?.dataset.id ?? null
    }, picked.id)
    expect(siblingId).not.toBeNull()

    await page.locator(`section[data-id="${siblingId}"] .title-btn`).click()
    await expect(page.locator('#title')).toContainText(`Document ${siblingId}`)
    await page.evaluate(() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r))))
    const scrollAfterSwitch = await page.evaluate(() => document.getElementById('thread')!.scrollTop)
    expect(Math.abs(scrollAfterSwitch - afterOpen.scrollTop)).toBeLessThan(2)

    // 3. Closing detail pane widens the grid back and keeps the inspected card in view
    await page.locator('#album .close').click()
    await expect(page.locator('#album')).toHaveCount(0)
    await page.evaluate(() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r))))
    const afterClose = await page.evaluate((id) => {
        const thread = document.getElementById('thread')!
        const threadRect = thread.getBoundingClientRect()
        const cardRect = thread.querySelector<HTMLElement>(`section[data-id="${id}"]`)!.getBoundingClientRect()
        return {
            inView: cardRect.bottom > threadRect.top && cardRect.top < threadRect.bottom,
        }
    }, siblingId!)
    expect(afterClose.inView).toBe(true)
})
