import { t } from './i18n'

import { element as $, type ScanPage, type Detection, type Point, type Preset } from './scanPage'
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
  { x: 0, y: 0 },
  { x: 1, y: 0 },
  { x: 1, y: 1 },
  { x: 0, y: 1 },
]

let currentPoints: Point[] | null = null

function valid(points: Point[] | null, image = photo) {
  if (!points || points.length !== 4) return false
  const edge = (a: Point, b: Point) =>
    Math.hypot((a.x - b.x) * image.naturalWidth, (a.y - b.y) * image.naturalHeight)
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
  const rotated = points.map((p) => ({ x: clamp(1 - p.y), y: clamp(p.x) }))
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

function solveLinear8(A: number[][], b: number[]) {
  const n = 8
  const M = A.map((row, i) => [...row, b[i]])
  for (let col = 0; col < n; col++) {
    let pivot = col
    for (let row = col + 1; row < n; row++) {
      if (Math.abs(M[row][col]) > Math.abs(M[pivot][col])) pivot = row
    }
    if (Math.abs(M[pivot][col]) < 1e-10) return null
    if (pivot !== col) [M[col], M[pivot]] = [M[pivot], M[col]]
    const div = M[col][col]
    for (let j = col; j <= n; j++) M[col][j] /= div
    for (let row = 0; row < n; row++) {
      if (row === col) continue
      const factor = M[row][col]
      for (let j = col; j <= n; j++) M[row][j] -= factor * M[col][j]
    }
  }
  return M.map((row) => row[n])
}

export async function renderCroppedPreview(sourceUrl: string, corners: Point[]) {
  if (!sourceUrl || !corners || corners.length !== 4) return null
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
  const srcCanvas = document.createElement('canvas')
  srcCanvas.width = sw
  srcCanvas.height = sh
  const srcCtx = srcCanvas.getContext('2d', { willReadFrequently: true })!
  srcCtx.drawImage(img, 0, 0, sw, sh)
  const srcPixels = srcCtx.getImageData(0, 0, sw, sh).data

  const s = corners.map((p) => ({ x: p.x * sw, y: p.y * sh }))
  const estW =
    (Math.hypot(s[1].x - s[0].x, s[1].y - s[0].y) + Math.hypot(s[2].x - s[3].x, s[2].y - s[3].y)) * 0.5
  const estH =
    (Math.hypot(s[3].x - s[0].x, s[3].y - s[0].y) + Math.hypot(s[2].x - s[1].x, s[2].y - s[1].y)) * 0.5
  if (estW < 10 || estH < 10) return null

  const outScale = Math.min(1, 560 / Math.max(estW, estH))
  const outW = Math.max(16, Math.round(estW * outScale))
  const outH = Math.max(16, Math.round(estH * outScale))

  const dstPts = [
    { u: 0, v: 0 },
    { u: outW - 1, v: 0 },
    { u: outW - 1, v: outH - 1 },
    { u: 0, v: outH - 1 },
  ]
  const A = []
  const b = []
  for (let i = 0; i < 4; i++) {
    const { u, v } = dstPts[i]
    const { x, y } = s[i]
    A.push([u, v, 1, 0, 0, 0, -u * x, -v * x])
    b.push(x)
    A.push([0, 0, 0, u, v, 1, -u * y, -v * y])
    b.push(y)
  }
  const h = solveLinear8(A, b)
  if (!h) return null

  const dstCanvas = document.createElement('canvas')
  dstCanvas.width = outW
  dstCanvas.height = outH
  const dstCtx = dstCanvas.getContext('2d')!
  const dstImg = dstCtx.createImageData(outW, outH)
  const out = dstImg.data
  const [h0, h1, h2, h3, h4, h5, h6, h7] = h

  for (let v = 0; v < outH; v++) {
    const rowOff = v * outW * 4
    for (let u = 0; u < outW; u++) {
      const denom = h6 * u + h7 * v + 1
      let sx = ((h0 * u + h1 * v + h2) / denom + 0.5) | 0
      let sy = ((h3 * u + h4 * v + h5) / denom + 0.5) | 0
      if (sx < 0) sx = 0
      else if (sx >= sw) sx = sw - 1
      if (sy < 0) sy = 0
      else if (sy >= sh) sy = sh - 1
      const si = (sy * sw + sx) * 4
      const di = rowOff + u * 4
      out[di] = srcPixels[si]
      out[di + 1] = srcPixels[si + 1]
      out[di + 2] = srcPixels[si + 2]
      out[di + 3] = 255
    }
  }
  dstCtx.putImageData(dstImg, 0, 0)
  const blob = await new Promise<Blob | null>((resolve) => dstCanvas.toBlob(resolve, 'image/jpeg', 0.88))
  return blob ? URL.createObjectURL(blob) : null
}

export function rotatePageCorners(page: ScanPage) {
  if (page.corners) page.corners = rotatePoints90CW(page.corners)
  if (page.aiCorners) page.aiCorners = rotatePoints90CW(page.aiCorners)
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

const aiEdges = $<HTMLButtonElement>('#aiEdges')
let decision: AbortController | null = null

function cancelDecision() {
  decision?.abort()
  decision = null
  aiEdges.disabled = false
  aiEdges.textContent = t('editor.aiEdges')
}

function decisionPreview(image: HTMLImageElement) {
  const scale = Math.min(1, 768 / Math.max(image.naturalWidth, image.naturalHeight))
  const canvas = document.createElement('canvas')
  canvas.width = Math.round(image.naturalWidth * scale)
  canvas.height = Math.round(image.naturalHeight * scale)
  canvas.getContext('2d')!.drawImage(image, 0, 0, canvas.width, canvas.height)
  return canvas
}

// Look for a sustained dark-to-light transition toward the paper along each AI edge.
// Search in normalized coordinates so the same offsets work on a rotated preview.
function refineCorners(canvas: HTMLCanvasElement, corners: Point[], image: HTMLImageElement) {
  const { width, height } = canvas
  const { data } = canvas.getContext('2d')!.getImageData(0, 0, width, height)
  function light(x: number, y: number) {
    const k = 4 * (Math.round(clamp(y) * (height - 1)) * width + Math.round(clamp(x) * (width - 1)))
    return (data[k] + data[k + 1] + data[k + 2]) / 3
  }

  const lines = corners.map((a, i) => {
    const b = corners[(i + 1) % 4]
    const dx = b.x - a.x,
      dy = b.y - a.y
    const length = Math.hypot(dx, dy)
    const nx = -dy / length,
      ny = dx / length
    const radius = Math.min(0.12, length / 4)
    let best = 30,
      start = 0,
      end = 0
    function score(u: number, v: number) {
      let sum = 0
      for (let j = 0; j < 48; j++) {
        const t = 0.1 + (0.8 * j) / 47
        const offset = u + t * (v - u)
        const x = a.x + dx * t + nx * offset
        const y = a.y + dy * t + ny * offset
        // A narrow bright stripe next to the page should not count as paper.
        const inside = Math.min(light(x + nx * 0.005, y + ny * 0.005), light(x + nx * 0.015, y + ny * 0.015))
        const contrast = inside - light(x - nx * 0.005, y - ny * 0.005)
        sum += Math.max(-100, Math.min(100, contrast))
      }
      const value = sum / 48 - 60 * (Math.abs(u) + Math.abs(v))
      if (value > best) {
        best = value
        start = u
        end = v
      }
    }
    for (let u = -radius; u <= radius; u += 0.01) {
      for (let v = -radius; v <= radius; v += 0.01) score(u, v)
    }
    const s = start,
      e = end
    for (let u = s - 0.01; u <= s + 0.01; u += 0.002) {
      for (let v = e - 0.01; v <= e + 0.01; v += 0.002) score(u, v)
    }
    return {
      x: a.x + nx * start,
      y: a.y + ny * start,
      dx: dx + nx * (end - start),
      dy: dy + ny * (end - start),
    }
  })

  const refined = corners.map((point, i) => {
    const a = lines[(i + 3) % 4],
      b = lines[i]
    const cross = a.dx * b.dy - a.dy * b.dx
    if (Math.abs(cross) < 1e-6) return point
    const t = ((b.x - a.x) * b.dy - (b.y - a.y) * b.dx) / cross
    const x = clamp(a.x + t * a.dx),
      y = clamp(a.y + t * a.dy)
    return Math.hypot(x - point.x, y - point.y) <= 0.16 ? { x, y } : point
  })
  return valid(refined, image) ? refined : corners
}

let revision = 0
const observer = new ResizeObserver(fitBox)

function describePreset(page: ScanPage, presets: Preset[]) {
  if (page.activePreset === 'ai') return t('editor.guideAi')
  if (page.activePreset === 'manual') return t('editor.guideManual')
  const found = presets?.find((p) => p.id === page.activePreset)
  if (found) {
    return found.cropPercent > 0
      ? t('editor.guidePresetTrim', { label: found.label, pct: found.cropPercent })
      : t('editor.guidePreset', { label: found.label })
  }
  return t('editor.guideFull')
}

export async function detectLocal(page: ScanPage) {
  if (page.presets !== undefined) return
  page.detection ??= detect(page.file)
  const data = await page.detection
  if (page.presets !== undefined) return
  page.decisionEnabled = data?.decisionEnabled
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

async function requestAi(image: HTMLImageElement, signal: AbortSignal) {
  const canvas = decisionPreview(image)
  const response = await fetch('/corners/decision', {
    method: 'POST',
    headers: { 'X-Paperoni': '1', 'Content-Type': 'application/json' },
    body: JSON.stringify({ image: canvas.toDataURL('image/jpeg', 0.85) }),
    signal,
  })
  if (response.status === 422) return null
  if (!response.ok) throw new Error('NeuralWatt unavailable')
  const { corners }: { corners: Point[] | null } = await response.json()
  return corners && valid(corners, image) ? refineCorners(canvas, corners, image) : null
}

export async function detectBackground(page: ScanPage, signal: AbortSignal) {
  const image = new Image()
  image.src = page.originalUrl
  await image.decode()
  if (signal.aborted || !valid(fullPage, image)) return null
  let corners = await requestAi(image, signal)
  // Rotation can change while the original is being analyzed.
  for (let angle = 0; angle < page.rotation; angle += 90) corners = rotatePoints90CW(corners)
  return corners
}

export function updateAiButton(page: ScanPage) {
  aiEdges.disabled = Boolean(page.aiJob)
  aiEdges.textContent = page.aiJob ? t('editor.aiFinding') : t('editor.aiEdges')
  aiEdges.setAttribute('aria-pressed', String(!page.full && page.activePreset === 'ai'))
  aiEdges.title = page.aiCorners ? t('editor.aiEdgesSavedTitle') : t('editor.aiEdgesTitle')
}

export async function showPage(input: ScanPage | null, skip = false, onChange?: () => void) {
  const request = ++revision
  cancelDecision()
  aiEdges.hidden = true
  aiEdges.onclick = null
  observer.disconnect()
  currentPoints = null
  lens.hidden = true
  box.hidden = true
  presetsBar.hidden = true
  presetsBar.replaceChildren()
  $('#guide').textContent = ''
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
    if (!skip && !page.full) $('#guide').textContent = t('editor.guideAnalyzing')
    await detectLocal(page)
    if (request !== revision) return
  }

  const presets = page.presets || []
  const bestItem = presets.find((p) => p.recommended && valid(p.corners))
  const initial = bestItem?.corners || (page.detected && valid(page.detected) ? page.detected : fullPage)

  let points = page.corners && valid(page.corners) ? page.corners : initial

  function selectPreset(preset: Pick<Preset, 'id' | 'corners'> & { recommended?: boolean }) {
    if (!preset.corners) return
    page.cropChosen = true
    page.full = false
    page.activePreset = preset.id
    points = preset.corners.map((p) => ({ ...p }))
    page.corners = preset.recommended ? null : points
    box.classList.remove('original')
    draw(points)
    $<HTMLButtonElement>('#resetCrop').disabled = Boolean(preset.recommended)
    $('#guide').textContent = describePreset(page, presets)
    renderPresetBar()
    onChange?.()
  }

  function selectFull() {
    page.cropChosen = true
    page.full = true
    box.classList.add('original')
    $<HTMLButtonElement>('#resetCrop').disabled = true
    $('#guide').textContent = t('editor.guideKeepingFull')
    renderPresetBar()
    onChange?.()
  }

  aiEdges.hidden = skip || !page.decisionEnabled || !valid(fullPage)
  aiEdges.onclick = async () => {
    if (page.aiCorners) {
      selectPreset({ id: 'ai', corners: page.aiCorners })
      return
    }
    if (!confirm(t('editor.confirmAi'))) return
    decision = new AbortController()
    const { signal } = decision
    aiEdges.disabled = true
    aiEdges.textContent = t('editor.aiFinding')
    try {
      const corners = await requestAi(photo, signal)
      if (signal.aborted) return
      if (!corners) {
        $('#guide').textContent = t('editor.noCorners')
        return
      }
      page.aiCorners = corners
      selectPreset({ id: 'ai', corners })
    } catch {
      if (!signal.aborted) $('#guide').textContent = t('editor.aiUnavailable')
    } finally {
      if (!signal.aborted) cancelDecision()
    }
  }

  function renderPresetBar() {
    cancelDecision()
    updateAiButton(page)
    presetsBar.replaceChildren()
    if (skip) {
      presetsBar.hidden = true
      return
    }
    presetsBar.hidden = false

    for (const preset of presets) {
      const hasValid = Boolean(preset.corners && valid(preset.corners))
      const btn = document.createElement('button')
      btn.type = 'button'
      btn.className = 'preset-chip'
      btn.disabled = !hasValid
      const isActive = !page.full && page.activePreset === preset.id
      btn.setAttribute('aria-pressed', String(isActive))
      btn.title = hasValid
        ? t('editor.presetValidTitle', { label: preset.label, pct: preset.cropPercent })
        : t('editor.presetInvalidTitle', { label: preset.label })

      const name = document.createElement('span')
      name.textContent = preset.label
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
    page.cropChosen = true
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

  if (skip) {
    $('#guide').textContent = t('editor.skipEnabled')
    return
  }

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
    page.cropChosen = true
    points = initial.map((p) => ({ ...p }))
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
      next[i] = { x: clamp(x), y: clamp(y) }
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
      const delta = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] }[event.key]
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
    next[i] = { x: clamp(startA.x + dx), y: clamp(startA.y + dy) }
    next[j] = { x: clamp(startB.x + dx), y: clamp(startB.y + dy) }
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
      const startA = { ...points[i] }
      const startB = { ...points[j] }
      target.setPointerCapture(event.pointerId)
      edgeHandles[i].classList.add('dragging')
      magnify({ x: (startA.x + startB.x) * 0.5, y: (startA.y + startB.y) * 0.5 })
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
      const delta = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] }[event.key]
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

async function detect(file: File): Promise<Detection | null> {
  try {
    const response = await fetch('/corners', {
      method: 'POST',
      body: file,
      headers: { 'X-Paperoni': '1' },
    })
    if (response.ok) return await response.json()
  } catch {
    // Keep manual adjustment available when detection is offline.
  }
  return null
}
