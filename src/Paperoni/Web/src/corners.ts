import { t } from './i18n'
import { element as $, type ScanPage, type Point, type Preset } from './scanPage'

const stage = $('#stage')
const box = $('#image')
const photo = $<HTMLImageElement>('#image img')
const lens = $<HTMLCanvasElement>('#stage canvas')
const presetsBar = $('#presets')
const handles = Array.from(box.querySelectorAll<HTMLButtonElement>('.handle'))
const edgeHandles = Array.from(box.querySelectorAll<HTMLButtonElement>('.edge-handle'))
const edgeHits = Array.from(box.querySelectorAll<SVGLineElement>('.edge-hit'))
const clamp = (value: number) => Math.max(0, Math.min(1, value))
const fullPage: Point[] = [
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
  const minEdge = Math.min(201, Math.min(image.naturalWidth, image.naturalHeight) * 0.2)
  if (Math.max(edge(a, b), edge(d, c)) < minEdge || Math.max(edge(a, d), edge(b, c)) < minEdge) return false
  return points.every((p, index) => {
    const q = points[(index + 1) % 4]
    const r = points[(index + 2) % 4]
    return (q.x - p.x) * (r.y - p.y) > (q.y - p.y) * (r.x - p.x)
  })
}

export function presetLabel(preset: Pick<Preset, 'id' | 'label'>) {
  return preset.id === 'lines' || preset.id === 'auto' ? t('editor.autoCrop') : preset.label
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

function describePreset(page: ScanPage, presets: Preset[]) {
  if (page.activePreset === 'manual') return t('editor.guideManual')
  const found = presets?.find((p) => p.id === page.activePreset)
  if (found) {
    const label = presetLabel(found)
    return found.cropPercent > 0
      ? t('editor.guidePresetTrim', { label, pct: found.cropPercent })
      : t('editor.guidePreset', { label })
  }
  return t('editor.guideFull')
}

export async function showPage(
  input: ScanPage | null,
  onChange?: (immediate: boolean) => void,
) {
  const request = ++revision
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
  photo.src = page.sourceUrl
  try {
    await photo.decode()
  } catch {
    return
  }
  if (request !== revision) return
  box.hidden = false
  fitBox()
  observer.observe(stage)

  const presets = page.presets || []
  const bestItem = presets.find((p) => p.recommended && valid(p.corners))
  const initial = bestItem?.corners || (page.detected && valid(page.detected) ? page.detected : fullPage)

  let points = page.corners && valid(page.corners) ? page.corners : initial

  function selectPreset(preset: Pick<Preset, 'id' | 'corners'> & { recommended?: boolean }) {
    if (!preset.corners) return
    page.full = false
    page.activePreset = preset.id
    points = preset.corners.map((p) => ({ ...p }))
    page.corners = preset.recommended ? null : points
    box.classList.remove('original')
    draw(points)
    $<HTMLButtonElement>('#resetCrop').disabled = Boolean(preset.recommended)
    $('#guide').textContent = describePreset(page, presets)
    renderPresetBar()
    onChange?.(true)
  }

  function selectFull() {
    page.full = true
    box.classList.add('original')
    $<HTMLButtonElement>('#resetCrop').disabled = true
    $('#guide').textContent = t('editor.guideKeepingFull')
    renderPresetBar()
    onChange?.(true)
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
        ? t('editor.presetValidTitle', { label, pct: preset.cropPercent })
        : t('editor.presetInvalidTitle', { label })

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
    page.full = false
    points = next
    page.corners = next
    page.activePreset = 'manual'
    $<HTMLButtonElement>('#resetCrop').disabled = false
    $('#guide').textContent = t('editor.guideManual')
    draw(points)
    renderPresetBar()
    onChange?.(false)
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

  $<HTMLButtonElement>('#resetCrop').onclick = () => {
    page.full = false
    points = initial.map((p) => ({ ...p }))
    page.corners = null
    page.activePreset = page.bestPreset || null
    $<HTMLButtonElement>('#resetCrop').disabled = true
    $('#guide').textContent = describePreset(page, presets)
    draw(points)
    renderPresetBar()
    onChange?.(true)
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

  /* 4 Edge Handles + full-edge SVG hit lines */
  function moveEdgeFree(i: number, startA: Point, startB: Point, dx: number, dy: number) {
    const j = (i + 1) % 4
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
