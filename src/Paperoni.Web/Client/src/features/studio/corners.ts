import {t} from '../../i18n'
import type {CorrectionMode} from '../../shared/api'

import {type Detection, element as $, type Point, type Preset, type ScanPage} from './scanPage'

const stage = $('#stage')
const box = $('#image')
const photo = $<HTMLImageElement>('#image img')
const lens = $<HTMLCanvasElement>('#stage canvas')
const presetsBar = $('#presets')
const handles = Array.from(box.querySelectorAll<HTMLButtonElement>('.handle'))
const edgeHandles = Array.from(box.querySelectorAll<HTMLButtonElement>('.edge-handle'))
const edgeHits = Array.from(box.querySelectorAll<SVGLineElement>('.edge-hit'))
const clamp = (value: number) => Math.max(0, Math.min(1, value))
const fullPage = [
    {x: 0, y: 0},
    {x: 1, y: 0},
    {x: 1, y: 1},
    {x: 0, y: 1},
]

let currentPoints: Point[] | null = null

function valid(points: Point[] | null) {
    if (!points || points.length !== 4) return false
    const edge = (a: Point, b: Point) =>
        Math.hypot((a.x - b.x) * photo.naturalWidth, (a.y - b.y) * photo.naturalHeight)
    const [a, b, c, d] = points
    if (Math.max(edge(a, b), edge(d, c)) < 201 || Math.max(edge(a, d), edge(b, c)) < 201) return false
    return points.every((p, index) => {
        const q = points[(index + 1) % 4]
        const r = points[(index + 2) % 4]
        return (q.x - p.x) * (r.y - p.y) > (q.y - p.y) * (r.x - p.x)
    })
}

function rotatePoints90CW(points: Point[] | null) {
    if (!points || points.length !== 4) return points
    const rotated = points.map((p) => ({x: clamp(1 - p.y), y: clamp(p.x)}))
    // Shift cyclic order [BL, TL, TR, BR] so index 0 stays Top-Left
    return [rotated[3], rotated[0], rotated[1], rotated[2]]
}

export function getActiveCorners(page: ScanPage) {
    if (!page || page.full) return null
    if (page.corners && page.corners.length === 4) return page.corners
    const preset = page.presets?.find((p) => p.id === page.activePreset)
    if (preset?.corners?.length === 4) return preset.corners
    return page.detected?.length === 4 ? page.detected : null
}

function applyAutoLevels(data: Uint8ClampedArray, skipFraction = 0.005) {
    const count = data.length / 4
    const gray = new Uint8Array(count)
    const hist = new Uint32Array(256)
    for (let i = 0; i < count; i++) {
        const off = i * 4
        // BT.601 luma matching OpenCV BGR2GRAY.
        const g = Math.round(0.299 * data[off] + 0.587 * data[off + 1] + 0.114 * data[off + 2])
        gray[i] = g
        hist[g]++
    }
    const skip = Math.floor(count * skipFraction)
    let minVal = 0
    let maxVal = 255
    let sum = 0
    for (let i = 0; i < 256; i++) {
        sum += hist[i]
        if (sum > skip) {
            minVal = i
            break
        }
    }
    sum = 0
    for (let i = 255; i >= 0; i--) {
        sum += hist[i]
        if (sum > skip) {
            maxVal = i
            break
        }
    }
    const scale = maxVal > minVal ? 255 / (maxVal - minVal) : 1
    for (let i = 0; i < count; i++) {
        const v =
            maxVal > minVal ? Math.max(0, Math.min(255, Math.round((gray[i] - minVal) * scale))) : gray[i]
        const off = i * 4
        data[off] = v
        data[off + 1] = v
        data[off + 2] = v
    }
}

function boxBlurHorizontal(src: Float32Array, dst: Float32Array, w: number, h: number, r: number) {
    const diam = r * 2 + 1
    for (let y = 0; y < h; y++) {
        const row = y * w
        let acc = src[row] * (r + 1)
        for (let x = 1; x <= r; x++) acc += src[row + Math.min(x, w - 1)]
        for (let x = 0; x < w; x++) {
            dst[row + x] = acc / diam
            const addX = Math.min(x + r + 1, w - 1)
            const subX = Math.max(x - r, 0)
            acc += src[row + addX] - src[row + subX]
        }
    }
}

function boxBlurVertical(src: Float32Array, dst: Float32Array, w: number, h: number, r: number) {
    const diam = r * 2 + 1
    for (let x = 0; x < w; x++) {
        let acc = src[x] * (r + 1)
        for (let y = 1; y <= r; y++) acc += src[Math.min(y, h - 1) * w + x]
        for (let y = 0; y < h; y++) {
            dst[y * w + x] = acc / diam
            const addY = Math.min(y + r + 1, h - 1)
            const subY = Math.max(y - r, 0)
            acc += src[addY * w + x] - src[subY * w + x]
        }
    }
}

function applyShadowNormalize(data: Uint8ClampedArray, w: number, h: number) {
    const count = w * h
    const gray = new Float32Array(count)
    for (let i = 0; i < count; i++) {
        const off = i * 4
        gray[i] = 0.299 * data[off] + 0.587 * data[off + 1] + 0.114 * data[off + 2]
    }
    // Match ImageProcessor.ShadowNormalize: Gaussian background division + AutoLevels(0.003).
    const kernel = Math.max(51, Math.min(301, Math.round(Math.max(w, h) / 18)))
    const sigma = 0.3 * ((kernel - 1) * 0.5 - 1) + 0.8
    const radius = Math.max(3, Math.round(sigma / Math.sqrt(3)))
    const bg = new Float32Array(gray)
    const tmp = new Float32Array(count)
    for (let pass = 0; pass < 3; pass++) {
        boxBlurHorizontal(bg, tmp, w, h, radius)
        boxBlurVertical(tmp, bg, w, h, radius)
    }
    for (let i = 0; i < count; i++) {
        const v = Math.max(0, Math.min(255, Math.round((gray[i] / (bg[i] + 1)) * 245)))
        const off = i * 4
        data[off] = v
        data[off + 1] = v
        data[off + 2] = v
    }
    applyAutoLevels(data, 0.003)
}

function applyCorrection(data: Uint8ClampedArray, w: number, h: number, mode: CorrectionMode) {
    if (mode === 'ShadowNormalized') applyShadowNormalize(data, w, h)
    else if (mode === 'AutoLevels') applyAutoLevels(data, 0.005)
}

export async function renderCroppedPreview(
    sourceUrl: string,
    corners: Point[] | null,
    mode: CorrectionMode,
) {
    if (!sourceUrl) return null
    const hasCorners = Boolean(corners && corners.length === 4)
    if (!hasCorners && mode === 'None') return null
    const img = new Image()
    img.src = sourceUrl
    try {
        await img.decode()
    } catch {
        return null
    }
    const srcScale = Math.min(1, 900 / Math.max(img.naturalWidth, img.naturalHeight))
    const sw = Math.max(1, Math.round(img.naturalWidth * srcScale))
    const sh = Math.max(1, Math.round(img.naturalHeight * srcScale))
    const canvas = document.createElement('canvas')
    canvas.width = sw
    canvas.height = sh
    const ctx = canvas.getContext('2d', {willReadFrequently: true})!
    ctx.drawImage(img, 0, 0, sw, sh)

    if (mode !== 'None') {
        const imageData = ctx.getImageData(0, 0, sw, sh)
        applyCorrection(imageData.data, sw, sh, mode)
        ctx.putImageData(imageData, 0, 0)
    }

    if (hasCorners && corners) {
        const pts = corners.map((p) => ({x: p.x * sw, y: p.y * sh}))
        ctx.save()
        ctx.beginPath()
        ctx.rect(0, 0, sw, sh)
        ctx.moveTo(pts[0].x, pts[0].y)
        for (let i = 1; i < 4; i++) ctx.lineTo(pts[i].x, pts[i].y)
        ctx.closePath()
        ctx.fillStyle = 'rgba(20, 16, 19, 0.45)'
        ctx.fill('evenodd')

        const lineWidth = Math.max(3, Math.round(Math.max(sw, sh) / 220))
        ctx.beginPath()
        ctx.moveTo(pts[0].x, pts[0].y)
        for (let i = 1; i < 4; i++) ctx.lineTo(pts[i].x, pts[i].y)
        ctx.closePath()
        ctx.strokeStyle = '#ff6b4a'
        ctx.lineWidth = lineWidth
        ctx.lineJoin = 'round'
        ctx.stroke()

        const dotRadius = Math.max(5, lineWidth * 2)
        ctx.fillStyle = '#ff6b4a'
        for (const pt of pts) {
            ctx.beginPath()
            ctx.arc(pt.x, pt.y, dotRadius, 0, Math.PI * 2)
            ctx.fill()
        }
        ctx.restore()
    }

    const blob = await new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, 'image/jpeg', 0.88))
    return blob ? URL.createObjectURL(blob) : null
}

export function rotatePageCorners(page: ScanPage) {
    if (page.corners) page.corners = rotatePoints90CW(page.corners)
    if (page.detected) page.detected = rotatePoints90CW(page.detected)
    if (page.presets) {
        page.presets = page.presets.map((preset) => ({
            ...preset,
            corners: preset.corners ? rotatePoints90CW(preset.corners) : null,
        }))
    }
}

function positionEdgeHandles(points: Point[]) {
    const bw = box.clientWidth || 1
    const bh = box.clientHeight || 1
    edgeHandles.forEach((edgeBtn, i) => {
        const a = points[i]
        const b = points[(i + 1) % 4]
        const mx = (a.x + b.x) * 0.5
        const my = (a.y + b.y) * 0.5
        const dxPx = (b.x - a.x) * bw
        const dyPx = (b.y - a.y) * bh
        const lenPx = Math.hypot(dxPx, dyPx)
        const angleDeg = (Math.atan2(dyPx, dxPx) * 180) / Math.PI
        edgeBtn.hidden = lenPx < 64
        edgeBtn.style.left = mx * 100 + '%'
        edgeBtn.style.top = my * 100 + '%'
        edgeBtn.style.setProperty('--edge-angle', angleDeg.toFixed(2) + 'deg')
    })
}

function draw(points: Point[]) {
    currentPoints = points
    const path = points.map((p) => p.x + ',' + p.y).join(' ')
    $('#image polygon').setAttribute('points', path)
    $('#image path').setAttribute('d', 'M0 0H1V1H0Z M' + path + 'Z')
    handles.forEach((handle, i) => {
        handle.style.left = points[i].x * 100 + '%'
        handle.style.top = points[i].y * 100 + '%'
    })
    edgeHits.forEach((line, i) => {
        const a = points[i]
        const b = points[(i + 1) % 4]
        line.setAttribute('x1', String(a.x))
        line.setAttribute('y1', String(a.y))
        line.setAttribute('x2', String(b.x))
        line.setAttribute('y2', String(b.y))
    })
    positionEdgeHandles(points)
}

function magnify(point: Point) {
    const ctx = lens.getContext('2d')!
    const radius = (photo.naturalWidth / box.clientWidth) * 25
    ctx.fillStyle = '#141013'
    ctx.fillRect(0, 0, 220, 220)
    ctx.drawImage(
        photo,
        point.x * photo.naturalWidth - radius,
        point.y * photo.naturalHeight - radius,
        radius * 2,
        radius * 2,
        0,
        0,
        220,
        220,
    )
    ctx.fillStyle = '#141013cc'
    ctx.fillRect(108, 0, 4, 220)
    ctx.fillRect(0, 108, 220, 4)
    ctx.fillStyle = '#ff6b4a'
    ctx.fillRect(109, 0, 2, 220)
    ctx.fillRect(0, 109, 220, 2)
    lens.classList.toggle('right', point.x < 0.5)
    lens.hidden = false
}

function fitBox() {
    if (!photo.naturalWidth || !stage.clientWidth || !stage.clientHeight) return
    const pad = 54
    const availW = Math.max(80, stage.clientWidth - pad)
    const availH = Math.max(80, stage.clientHeight - pad)
    const scale = Math.min(availW / photo.naturalWidth, availH / photo.naturalHeight)
    box.style.width = scale * photo.naturalWidth + 'px'
    box.style.height = scale * photo.naturalHeight + 'px'
    if (currentPoints && !box.classList.contains('original')) {
        positionEdgeHandles(currentPoints)
    }
}

let revision = 0
const observer = new ResizeObserver(fitBox)

export function presetLabel(preset: Pick<Preset, 'id' | 'label'>) {
    return preset.id === 'lines' ? t('editor.autoCrop') : preset.label
}

function describePreset(page: ScanPage, presets: Preset[]) {
    if (page.activePreset === 'manual') return t('editor.guideManual')
    const found = presets?.find((p) => p.id === page.activePreset)
    if (found) {
        const label = presetLabel(found)
        return found.cropPercent > 0
            ? t('editor.guidePresetTrim', {label, pct: found.cropPercent})
            : t('editor.guidePreset', {label})
    }
    return t('editor.guideFull')
}

export async function detectLocal(page: ScanPage) {
    if (page.presets !== undefined) return
    page.detection ??= detect(page.file)
    const data = await page.detection
    if (page.presets !== undefined) return
    page.detected = data?.corners || null
    page.bestPreset = data?.bestPreset || null
    page.presets = data?.presets || []
    const steps = ((page.rotation || 0) / 90) % 4
    for (let s = 0; s < steps; s++) {
        if (page.detected) page.detected = rotatePoints90CW(page.detected)
        page.presets = page.presets.map((p) => ({
            ...p,
            corners: p.corners ? rotatePoints90CW(p.corners) : null,
        }))
    }
    if (!page.activePreset && page.bestPreset) {
        page.activePreset = page.bestPreset
    }
}

export async function showPage(input: ScanPage | null, onChange?: () => void) {
    const request = ++revision
    observer.disconnect()
    currentPoints = null
    lens.hidden = true
    box.hidden = true
    presetsBar.hidden = true
    presetsBar.replaceChildren()
    $('#guide').textContent = ''
    $<HTMLButtonElement>('#resetCrop').onclick = null
    handles.forEach((h) => {
        h.onpointerdown = null
        h.onpointermove = null
        h.onlostpointercapture = null
        h.onkeydown = null
    })
    edgeHandles.forEach((h) => {
        h.onpointerdown = null
        h.onpointermove = null
        h.onlostpointercapture = null
        h.onkeydown = null
    })
    edgeHits.forEach((l) => {
        l.onpointerdown = null
        l.onpointermove = null
        l.onlostpointercapture = null
    })
    if (!input) {
        photo.removeAttribute('src')
        return
    }
    $<HTMLButtonElement>('#resetCrop').disabled = true
    const page = input
    box.classList.add('original')
    photo.src = page.url
    try {
        await photo.decode()
    } catch {
        return
    }
    if (request !== revision) return
    box.hidden = false
    fitBox()
    observer.observe(stage)

    if (page.presets === undefined) {
        if (!page.full) $('#guide').textContent = t('editor.guideAnalyzing')
        await detectLocal(page)
        if (request !== revision) return
    }

    const presets = page.presets || []
    const bestItem = presets.find((p) => p.recommended && valid(p.corners))
    const initial = bestItem?.corners || (page.detected && valid(page.detected) ? page.detected : fullPage)

    let points = page.corners && valid(page.corners) ? page.corners : initial

    function selectPreset(preset: Pick<Preset, 'id' | 'corners'> & { recommended?: boolean }) {
        if (!preset.corners) return
        page.full = false
        page.activePreset = preset.id
        points = preset.corners.map((p) => ({...p}))
        page.corners = preset.recommended ? null : points
        box.classList.remove('original')
        draw(points)
        $<HTMLButtonElement>('#resetCrop').disabled = Boolean(preset.recommended)
        $('#guide').textContent = describePreset(page, presets)
        renderPresetBar()
        onChange?.()
    }

    function selectFull() {
        page.full = true
        box.classList.add('original')
        $<HTMLButtonElement>('#resetCrop').disabled = true
        $('#guide').textContent = t('editor.guideKeepingFull')
        renderPresetBar()
        onChange?.()
    }

    function renderPresetBar() {
        presetsBar.replaceChildren()
        presetsBar.hidden = false

        for (const preset of presets) {
            const hasValid = Boolean(preset.corners && valid(preset.corners))
            const btn = document.createElement('button')
            btn.type = 'button'
            btn.className = 'preset-chip'
            btn.disabled = !hasValid
            const isActive = !page.full && page.activePreset === preset.id
            const label = presetLabel(preset)
            btn.setAttribute('aria-pressed', String(isActive))
            btn.title = hasValid
                ? t('editor.presetValidTitle', {label, pct: preset.cropPercent})
                : t('editor.presetInvalidTitle', {label})

            const name = document.createElement('span')
            name.textContent = label
            btn.append(name)

            if (hasValid && preset.cropPercent > 0) {
                const meta = document.createElement('span')
                meta.className = 'preset-meta'
                meta.textContent = '-' + preset.cropPercent + '%'
                btn.append(meta)
            }
            btn.onclick = () => selectPreset(preset)
            presetsBar.append(btn)
        }

        const fullBtn = document.createElement('button')
        fullBtn.type = 'button'
        fullBtn.className = 'preset-chip'
        fullBtn.setAttribute(
            'aria-pressed',
            String(Boolean(page.full || (!page.activePreset && !page.corners && !bestItem))),
        )
        fullBtn.textContent = t('editor.full')
        fullBtn.onclick = () => selectFull()
        presetsBar.append(fullBtn)
    }

    function applyManualPoints(next: Point[]) {
        if (!valid(next)) return false
        points = next
        page.corners = next
        page.activePreset = 'manual'
        $<HTMLButtonElement>('#resetCrop').disabled = false
        $('#guide').textContent = t('editor.guideManual')
        draw(points)
        renderPresetBar()
        onChange?.()
        return true
    }

    renderPresetBar()

    if (!valid(points)) {
        $('#guide').textContent = t('editor.tooSmall')
        return
    }

    if (page.full) {
        $('#guide').textContent = t('editor.guideKeepingFull')
    } else {
        box.classList.remove('original')
        draw(points)
        $('#guide').textContent = describePreset(page, presets)
        $<HTMLButtonElement>('#resetCrop').disabled = !page.corners && page.activePreset === page.bestPreset
    }
    onChange?.()

    $<HTMLButtonElement>('#resetCrop').onclick = () => {
        points = initial.map((p) => ({...p}))
        page.corners = null
        page.activePreset = page.bestPreset || null
        $<HTMLButtonElement>('#resetCrop').disabled = true
        $('#guide').textContent = describePreset(page, presets)
        draw(points)
        renderPresetBar()
        onChange?.()
    }

    /* 4 Corner Handles */
    handles.forEach((handle, i) => {
        function moveCorner(x: number, y: number) {
            const next = points.slice()
            next[i] = {x: clamp(x), y: clamp(y)}
            applyManualPoints(next)
        }

        handle.onpointerdown = (event) => {
            const rect = box.getBoundingClientRect()
            const start = points[i]
            handle.setPointerCapture(event.pointerId)
            magnify(start)
            handle.onpointermove = (drag) => {
                moveCorner(
                    start.x + (drag.clientX - event.clientX) / rect.width,
                    start.y + (drag.clientY - event.clientY) / rect.height,
                )
                magnify(points[i])
            }
        }
        handle.onlostpointercapture = () => {
            handle.onpointermove = null
            lens.hidden = true
        }
        handle.onkeydown = (event) => {
            const delta = {ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1]}[event.key]
            if (!delta) return
            event.preventDefault()
            const step = event.shiftKey ? 10 : 1
            moveCorner(
                points[i].x + (delta[0] * step) / box.clientWidth,
                points[i].y + (delta[1] * step) / box.clientHeight,
            )
        }
    })

    /* 4 Edge Handles + full-edge SVG hit lines (perpendicular normal drag + keyboard nudge) */
    function moveEdgeFree(i: number, startA: Point, startB: Point, dx: number, dy: number) {
        const j = (i + 1) % 4
        // Keep moving the free endpoint when the other reaches the image boundary.
        const next = points.slice()
        next[i] = {x: clamp(startA.x + dx), y: clamp(startA.y + dy)}
        next[j] = {x: clamp(startB.x + dx), y: clamp(startB.y + dy)}
        return applyManualPoints(next)
    }

    function moveEdgeNormal(
        i: number,
        startA: Point,
        startB: Point,
        rect: DOMRect,
        pxDx: number,
        pxDy: number,
    ) {
        const ex = (startB.x - startA.x) * rect.width
        const ey = (startB.y - startA.y) * rect.height
        const len = Math.hypot(ex, ey)
        if (len < 1e-3) return false
        const nx = -ey / len
        const ny = ex / len
        const distance = pxDx * nx + pxDy * ny
        return moveEdgeFree(i, startA, startB, (distance * nx) / rect.width, (distance * ny) / rect.height)
    }

    function attachEdgeDrag(target: SVGLineElement | HTMLButtonElement, i: number) {
        const j = (i + 1) % 4
        target.onpointerdown = (event) => {
            const rect = box.getBoundingClientRect()
            const startA = {...points[i]}
            const startB = {...points[j]}
            target.setPointerCapture(event.pointerId)
            edgeHandles[i].classList.add('dragging')
            magnify({x: (startA.x + startB.x) * 0.5, y: (startA.y + startB.y) * 0.5})
            target.onpointermove = (drag) => {
                moveEdgeNormal(i, startA, startB, rect, drag.clientX - event.clientX, drag.clientY - event.clientY)
                magnify({
                    x: (points[i].x + points[j].x) * 0.5,
                    y: (points[i].y + points[j].y) * 0.5,
                })
            }
        }
        target.onlostpointercapture = () => {
            target.onpointermove = null
            edgeHandles[i].classList.remove('dragging')
            lens.hidden = true
        }
    }

    edgeHandles.forEach((edgeBtn, i) => {
        attachEdgeDrag(edgeBtn, i)
        edgeBtn.onkeydown = (event) => {
            const delta = {ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1]}[event.key]
            if (!delta) return
            event.preventDefault()
            const step = event.shiftKey ? 10 : 1
            moveEdgeFree(
                i,
                points[i],
                points[(i + 1) % 4],
                (delta[0] * step) / box.clientWidth,
                (delta[1] * step) / box.clientHeight,
            )
        }
    })

    edgeHits.forEach((line, i) => {
        attachEdgeDrag(line, i)
    })
}

async function downscaleForDetection(file: File): Promise<Blob> {
    const url = URL.createObjectURL(file)
    try {
        const img = new Image()
        img.src = url
        await img.decode()
        const maxSide = Math.max(img.naturalWidth, img.naturalHeight)
        if (maxSide <= 800) return file
        const scale = 800 / maxSide
        const canvas = document.createElement('canvas')
        canvas.width = Math.max(1, Math.round(img.naturalWidth * scale))
        canvas.height = Math.max(1, Math.round(img.naturalHeight * scale))
        const ctx = canvas.getContext('2d')
        if (!ctx) return file
        ctx.drawImage(img, 0, 0, canvas.width, canvas.height)
        const blob = await new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, 'image/jpeg', 0.8))
        return blob || file
    } catch {
        return file
    } finally {
        URL.revokeObjectURL(url)
    }
}

async function detect(file: File): Promise<Detection | null> {
    try {
        const payload = await downscaleForDetection(file)
        const response = await fetch('/corners', {
            method: 'POST',
            body: payload,
            headers: {'X-Paperoni': '1'},
        })
        if (response.ok) return await response.json()
    } catch {
        // Keep manual adjustment available when detection is offline.
    }
    return null
}
