import type { Album } from './api'
import { showPage, presetLabel } from './corners'
import { setupCamera } from './camera'
import { t, onLanguageChange } from './i18n'
import { element as $, type DraftResponse, type ScanPage } from './scanPage'

const MAX_PAGES = 20
const MAX_BYTES = 29_980_000

const studio = $<HTMLDialogElement>('#cameraModal')
const discardDialog = $<HTMLDialogElement>('#discardConfirm')
const editor = $<HTMLDialogElement>('#editor')
const settingsDialog = $<HTMLDialogElement>('#settings')

const progressBar = $<HTMLProgressElement>('#uploadProgress')
const video = $<HTMLVideoElement>('#camVideo')
const previewImg = $<HTMLImageElement>('#camPreviewImg')
const emptyPrompt = $('#camEmpty')
const flashEl = $('#camFlash')
const stripEl = $('#camStrip')
const colorRow = $('#studioColorRow')
const captionRow = $('#captionRow')
const captionInput = $<HTMLInputElement>('#caption')

let draftId: string | null = null
let pages: ScanPage[] = []
let index = 0
type StudioMode = 'live' | 'review'
let studioMode: StudioMode = 'review'
let busy = false
let capturing = false
let keepOriginal = false

let lastTrigger: HTMLElement | null = null
let hasHistoryGuard = false
let ignoreNextPop = false
let redoAlbumId: Album['id'] | null = null
let dirtyPageId: string | null = null

const camera = setupCamera()

function formatBytes(bytes: number) {
  if (bytes < 1024 * 1024) return Math.max(1, Math.round(bytes / 1024)) + ' KB'
  return (bytes / (1024 * 1024)).toFixed(1) + ' MB'
}

function totalBytes() {
  return pages.reduce((sum, page) => sum + page.bytes, 0)
}

function showError(text = '') {
  const target = studio.open ? $('#camError') : $('#fileError')
  const other = studio.open ? $('#fileError') : $('#camError')
  other.textContent = ''
  other.hidden = true
  target.textContent = text
  target.hidden = !text
}

function triggerFlash() {
  flashEl.classList.remove('active')
  void flashEl.offsetWidth
  flashEl.classList.add('active')
}

function pageBadgeText(page: ScanPage) {
  const parts = []
  if (page.full) parts.push(t('studio.badgeFull'))
  else if (page.activePreset === 'manual') parts.push(t('studio.badgeEdited'))
  else if (page.corners && page.activePreset) {
    const preset = page.presets?.find((p) => p.id === page.activePreset)
    if (preset) parts.push(presetLabel(preset))
  }
  if (page.rotation) parts.push(page.rotation + '°')
  return parts.join(' ')
}

function lock(value: boolean) {
  busy = value
  for (const selector of [
    '#add',
    '#take',
    '#options',
    '#camFlip',
    '#camSettings',
    '#camClose',
    '#camEdit',
    '#camRotate',
    '#camRemove',
    '#camUndo',
    '#camShutter',
    '#camShootMore',
    '#colorAutoLevel',
    '#colorKeepOriginal',
  ]) {
    const el = $<HTMLButtonElement>(selector)
    if (el) el.disabled = busy
  }
  $<HTMLButtonElement>('#generate').disabled = busy || !pages.length
  captionInput.readOnly = busy
  stripEl.inert = $('#image').inert = busy
  if (!busy) renderStudio()
}

async function apiJson<T>(url: string, method: string, body?: unknown): Promise<T> {
  const response = await fetch(url, {
    method,
    headers: {
      'X-Paperoni': '1',
      ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}),
    },
    body: body !== undefined ? JSON.stringify(body) : undefined,
  })
  if (!response.ok) throw new Error(String(response.status))
  return (await response.json()) as T
}

function uploadPagesWithProgress(id: string, files: File[]) {
  return new Promise<DraftResponse>((resolve, reject) => {
    const body = new FormData()
    files.forEach((file) => {
      body.append('files', file, file.type === 'image/png' ? 'page.png' : 'page.jpg')
    })
    const request = new XMLHttpRequest()
    request.open('POST', '/drafts/' + id + '/pages')
    request.setRequestHeader('X-Paperoni', '1')
    request.responseType = 'json'
    request.upload.onprogress = (event) => {
      if (event.lengthComputable) {
        const pct = Math.round((100 * event.loaded) / event.total)
        progressBar.value = pct
        setHint(t('studio.hintUploadingPct', { pct }))
      }
    }
    request.onerror = reject
    request.onload = () =>
      request.status >= 200 && request.status < 300 ? resolve(request.response as DraftResponse) : reject()
    request.send(body)
  })
}

async function ensureDraft() {
  if (draftId) return draftId
  const created = await apiJson<DraftResponse>('/drafts', 'POST')
  draftId = created.draftId
  keepOriginal = created.keepOriginal
  return draftId
}

async function flushDirtyPage() {
  if (!draftId || !dirtyPageId) return
  const page = pages.find((p) => p.id === dirtyPageId)
  dirtyPageId = null
  if (!page) return
  try {
    const updated = await apiJson<ScanPage>('/drafts/' + draftId + '/pages/' + page.id, 'PATCH', {
      full: page.full,
      corners: page.corners,
      activePreset: page.activePreset,
    })
    const pos = pages.findIndex((p) => p.id === updated.id)
    if (pos >= 0) pages[pos] = updated
    renderStudio()
  } catch {
    showError(t('studio.errorUpload'))
  }
}

function syncEditorPage() {
  if (!pages.length || !editor.open) return
  index = Math.max(0, Math.min(index, pages.length - 1))
  const page = pages[index]
  const multi = pages.length > 1
  $('#summary').textContent = multi
    ? t('viewer.pageOf', { page: index + 1, total: pages.length })
    : t('editor.cropRotate')
  $<HTMLButtonElement>('#prevPage').hidden = !multi
  $<HTMLButtonElement>('#nextPage').hidden = !multi
  $<HTMLButtonElement>('#prevPage').disabled = index === 0
  $<HTMLButtonElement>('#nextPage').disabled = index >= pages.length - 1
  void showPage(page, (immediate) => {
    dirtyPageId = page.id
    renderStudio()
    if (immediate) void flushDirtyPage()
  })
}

/* Pointer-based Drag-and-Drop Reordering (works on both touchscreens and mouse) */
interface DragState {
  pointerId: number
  pointerType: string
  startX: number
  startY: number
  lastX: number
  lastY: number
  currentIdx: number
  slotEl: HTMLElement
  active: boolean
  captured: boolean
  waitForHold: boolean
  timer?: number
  ghost: HTMLElement | null
  offsetX: number
  offsetY: number
}
let dragState: DragState | null = null
let suppressNextClick = false

function cleanupDrag() {
  if (!dragState) return
  clearTimeout(dragState.timer)
  dragState.ghost?.remove()
  dragState.slotEl?.classList.remove('is-drag-slot')
  stripEl.classList.remove('reordering')
  if (dragState.captured && stripEl.hasPointerCapture?.(dragState.pointerId)) {
    try {
      stripEl.releasePointerCapture(dragState.pointerId)
    } catch {}
  }
  dragState = null
}

function beginThumbDrag(event: PointerEvent) {
  if (!dragState || dragState.active) return
  dragState.active = true

  clearTimeout(dragState.timer)
  const slotEl = dragState.slotEl
  const rect = slotEl.getBoundingClientRect()

  const ghost = slotEl.cloneNode(true) as HTMLElement
  ghost.classList.remove('is-drag-slot')
  ghost.classList.add('cam-drag-ghost')
  ghost.style.width = rect.width + 'px'
  ghost.style.height = rect.height + 'px'
  ghost.style.left = '0px'
  ghost.style.top = '0px'
  studio.append(ghost)

  dragState.ghost = ghost
  dragState.offsetX = dragState.lastX - rect.left
  dragState.offsetY = dragState.lastY - rect.top
  ghost.style.transform =
    'translate3d(' +
    (dragState.lastX - dragState.offsetX) +
    'px,' +
    (dragState.lastY - dragState.offsetY) +
    'px,0) scale(1.08)'

  slotEl.classList.add('is-drag-slot')
  stripEl.classList.add('reordering')
  if (event && stripEl.setPointerCapture) {
    try {
      stripEl.setPointerCapture(dragState.pointerId)
      dragState.captured = true
    } catch {}
  }
  if (dragState.pointerType === 'touch' && navigator.vibrate) {
    navigator.vibrate(12)
  }
}

function updateThumbDrag(clientX: number, clientY: number) {
  if (!dragState || !dragState.active || !dragState.ghost) return
  dragState.lastX = clientX
  dragState.lastY = clientY
  dragState.ghost.style.transform =
    'translate3d(' +
    (clientX - dragState.offsetX) +
    'px,' +
    (clientY - dragState.offsetY) +
    'px,0) scale(1.08)'

  const stripRect = stripEl.getBoundingClientRect()
  if (clientX < stripRect.left + 32) stripEl.scrollLeft -= 8
  else if (clientX > stripRect.right - 32) stripEl.scrollLeft += 8

  const thumbs = Array.from(stripEl.querySelectorAll<HTMLButtonElement>('.cam-thumb'))
  if (thumbs.length < 2) return
  let targetIdx = dragState.currentIdx
  for (let i = 0; i < thumbs.length; i++) {
    const r = thumbs[i].getBoundingClientRect()
    const mid = r.left + r.width * 0.5
    if (i < dragState.currentIdx && clientX < mid) {
      targetIdx = i
      break
    }
    if (i > dragState.currentIdx && clientX > mid) {
      targetIdx = i
    }
  }

  if (targetIdx !== dragState.currentIdx) {
    const [movedPage] = pages.splice(dragState.currentIdx, 1)
    pages.splice(targetIdx, 0, movedPage)
    const slotEl = dragState.slotEl
    const reference = targetIdx > dragState.currentIdx ? thumbs[targetIdx].nextSibling : thumbs[targetIdx]
    stripEl.insertBefore(slotEl, reference)
    dragState.currentIdx = targetIdx
    index = targetIdx

    Array.from(stripEl.querySelectorAll<HTMLButtonElement>('.cam-thumb')).forEach((el, pos) => {
      const num = el.querySelector('.cam-thumb-num')
      if (num) num.textContent = String(pos + 1)
      el.setAttribute('aria-pressed', String(studioMode !== 'live' && pos === index))
    })
    const ghostNum = dragState.ghost.querySelector('.cam-thumb-num')
    if (ghostNum) ghostNum.textContent = String(targetIdx + 1)
    if (!$('#studioPageBar').hidden) {
      $('#studioPageLabel').textContent = index + 1 + ' / ' + pages.length
    }
  }
}

window.addEventListener('pointermove', (event) => {
  if (!dragState || event.pointerId !== dragState.pointerId) return
  dragState.lastX = event.clientX
  dragState.lastY = event.clientY
  if (!dragState.active) {
    const dx = event.clientX - dragState.startX
    const dy = event.clientY - dragState.startY
    const dist = Math.hypot(dx, dy)
    if (dragState.waitForHold) {
      if (dist > 10) {
        cleanupDrag()
      }
      return
    }
    if (dist > 6) {
      beginThumbDrag(event)
    } else {
      return
    }
  }
  event.preventDefault()
  updateThumbDrag(event.clientX, event.clientY)
})

stripEl.addEventListener(
  'touchmove',
  (event) => {
    if (dragState?.active) event.preventDefault()
  },
  { passive: false },
)

function persistOrder() {
  if (!draftId || pages.length < 2) return
  void apiJson<DraftResponse>('/drafts/' + draftId, 'PATCH', { order: pages.map((p) => p.id) }).catch(() => {})
}

function endThumbDrag(event: PointerEvent) {
  if (!dragState || event.pointerId !== dragState.pointerId) return
  const wasActive = dragState.active
  cleanupDrag()
  if (wasActive) {
    suppressNextClick = true
    setTimeout(() => {
      suppressNextClick = false
    }, 120)
    persistOrder()
    renderStudio()
  }
}

window.addEventListener('pointerup', endThumbDrag)
window.addEventListener('pointercancel', endThumbDrag)

function syncStripScrollMode() {
  if (stripEl.hidden) return
  stripEl.classList.toggle('no-scroll', stripEl.scrollWidth <= stripEl.clientWidth + 4)
}
new ResizeObserver(syncStripScrollMode).observe(stripEl)

function setHint(text = '') {
  const hint = $('#camHint')
  hint.textContent = text
  hint.hidden = !text
}

function renderStudio() {
  cleanupDrag()
  const count = pages.length
  const bytes = totalBytes()
  const isLive = studioMode === 'live'
  const full = count >= MAX_PAGES || bytes >= MAX_BYTES - 100_000
  if (count > 0) index = Math.max(0, Math.min(index, count - 1))
  const current = pages[index]

  studio.dataset.mode = studioMode
  $('#camTitle').textContent = isLive
    ? t('studio.camera')
    : redoAlbumId !== null
      ? t('studio.redoAlbum')
      : t('studio.newAlbum')
  $('#camCounter').textContent =
    count > 0
      ? t('studio.counterWithSize', { count, max: MAX_PAGES, size: formatBytes(bytes) })
      : t('studio.counter', { count: 0, max: MAX_PAGES })

  /* Top bar buttons */
  $<HTMLButtonElement>('#camFlip').hidden = !isLive
  $<HTMLButtonElement>('#camFlip').disabled = busy || capturing || !camera.isActive()

  /* Stage */
  video.hidden = !isLive
  previewImg.hidden = isLive || !current
  emptyPrompt.hidden = isLive || Boolean(current)
  if (!isLive && current && previewImg.getAttribute('src') !== current.previewUrl) {
    previewImg.src = current.previewUrl
  }

  /* Selected-page toolbar (review mode only) */
  const pageBar = $('#studioPageBar')
  pageBar.hidden = isLive || count === 0
  if (!pageBar.hidden) {
    $('#studioPageLabel').textContent = index + 1 + ' / ' + count
    $('#studioDragHint').hidden = count < 2
    $<HTMLButtonElement>('#camEdit').disabled = busy
    $<HTMLButtonElement>('#camRotate').disabled = busy
    $<HTMLButtonElement>('#camRemove').disabled = busy
  }

  /* Draggable Filmstrip */
  stripEl.hidden = count === 0 && isLive
  stripEl.replaceChildren()
  pages.forEach((page, i) => {
    const thumb = document.createElement('button')
    thumb.type = 'button'
    thumb.className = 'cam-thumb'
    thumb.setAttribute('aria-pressed', String(!isLive && i === index))
    thumb.setAttribute(
      'aria-label',
      count > 1
        ? t('studio.thumbAriaDrag', { current: i + 1, total: count })
        : t('studio.thumbAria', { current: i + 1, total: count }),
    )
    const img = new Image(50, 64)
    img.src = page.previewUrl
    img.alt = ''
    img.draggable = false
    const num = document.createElement('span')
    num.className = 'cam-thumb-num'
    num.textContent = String(i + 1)
    thumb.append(img, num)

    const state = pageBadgeText(page)
    if (state) {
      const badge = document.createElement('span')
      badge.className = 'cam-thumb-state'
      badge.textContent = state
      thumb.append(badge)
    }

    thumb.onpointerdown = (event) => {
      if (busy || pages.length < 2) return
      if (event.pointerType === 'mouse' && event.button !== 0) return
      const canScroll = stripEl.scrollWidth > stripEl.clientWidth + 4
      const waitForHold = event.pointerType === 'touch' && canScroll
      dragState = {
        pointerId: event.pointerId,
        pointerType: event.pointerType,
        startX: event.clientX,
        startY: event.clientY,
        lastX: event.clientX,
        lastY: event.clientY,
        currentIdx: i,
        slotEl: thumb,
        active: false,
        captured: false,
        waitForHold,
        offsetX: 0,
        offsetY: 0,
        ghost: null,
      }
      if (waitForHold) {
        dragState.timer = setTimeout(() => beginThumbDrag(event), 180)
      }
    }

    thumb.onclick = () => {
      if (busy || suppressNextClick) return
      if (studioMode === 'live') {
        camera.stop(video)
        studioMode = 'review'
        index = i
        renderStudio()
        return
      }
      if (i === index) {
        openEditorAt(i)
      } else {
        index = i
        renderStudio()
      }
    }
    thumb.onkeydown = (event) => {
      if (!['ArrowLeft', 'ArrowRight'].includes(event.key)) return
      const to = i + (event.key === 'ArrowLeft' ? -1 : 1)
      if (!pages[to]) return
      event.preventDefault()
      if (event.altKey) move(to)
      else {
        index = to
        renderStudio()
      }
      stripEl.querySelectorAll<HTMLButtonElement>('.cam-thumb')[to]?.focus()
    }
    stripEl.append(thumb)
  })

  if (!isLive && count < MAX_PAGES) {
    const addMore = document.createElement('button')
    addMore.type = 'button'
    addMore.id = 'camAddFiles'
    addMore.className = 'cam-thumb-add'
    addMore.disabled = busy || full
    addMore.setAttribute('aria-label', t('studio.addFiles'))
    addMore.title = t('studio.addFiles')
    addMore.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 5v14M5 12h14"/></svg>'
    addMore.onclick = () => $('#files').click()
    stripEl.append(addMore)
  }
  syncStripScrollMode()
  requestAnimationFrame(syncStripScrollMode)

  /* Color mode toggle & caption field (review mode with >= 1 photo) */
  colorRow.hidden = isLive || count === 0
  if (!colorRow.hidden) {
    const autoBtn = $<HTMLButtonElement>('#colorAutoLevel')
    const origBtn = $<HTMLButtonElement>('#colorKeepOriginal')
    autoBtn.setAttribute('aria-pressed', String(!keepOriginal))
    origBtn.setAttribute('aria-pressed', String(keepOriginal))
    autoBtn.disabled = busy
    origBtn.disabled = busy
  }
  captionRow.hidden = isLive || count === 0

  /* Hint / Status line */
  if (!busy) {
    if (full) setHint(t('studio.hintMaxPages'))
    else if (isLive) setHint(count > 0 ? t('studio.hintLiveMore') : t('studio.hintLiveFirst'))
    else setHint('')
  }

  /* Bottom action bar */
  const undoBtn = $<HTMLButtonElement>('#camUndo')
  const shutterBtn = $<HTMLButtonElement>('#camShutter')
  const shootMoreBtn = $<HTMLButtonElement>('#camShootMore')
  const generateBtn = $<HTMLButtonElement>('#generate')

  undoBtn.hidden = !isLive
  shutterBtn.hidden = !isLive
  shootMoreBtn.hidden = isLive

  undoBtn.disabled = busy || capturing || count === 0
  shutterBtn.disabled = busy || capturing || full || !camera.isActive()

  shootMoreBtn.disabled = busy || full
  const shootLabel = full
    ? t('studio.albumFull')
    : count === 0
      ? t('studio.takePhoto')
      : t('studio.shootNum', { num: count + 1 })
  shootMoreBtn.setAttribute('aria-label', shootLabel)
  shootMoreBtn.title = shootLabel

  generateBtn.disabled = busy || capturing || count === 0
  $('#generateLabel').textContent = count > 1 ? t('studio.sendCount', { count }) : t('studio.send')
}

function openEditorAt(pos: number) {
  if (!pages.length) return
  index = Math.max(0, Math.min(pos, pages.length - 1))
  if (!editor.open) editor.showModal()
  syncEditorPage()
  $('#summary').focus()
}

function pushHistoryGuard() {
  if (hasHistoryGuard) return
  try {
    history.pushState({ paperoniStudio: true }, '')
    hasHistoryGuard = true
  } catch {
    // Ignore history restrictions in sandboxed environments.
  }
}

function popHistoryGuard() {
  if (!hasHistoryGuard) return
  hasHistoryGuard = false
  ignoreNextPop = true
  history.back()
}

function openDiscardConfirm() {
  const count = pages.length
  $('#discardMessage').textContent = count === 1 ? t('studio.discardOne') : t('studio.discardMany', { count })
  if (!discardDialog.open) discardDialog.showModal()
  $('#keepEditing').focus()
}

function openStudio(mode: StudioMode = 'review', trigger: HTMLElement | null = null) {
  if (trigger) lastTrigger = trigger
  studioMode = mode
  const wasOpen = studio.open
  if (!wasOpen) {
    studio.showModal()
    pushHistoryGuard()
  }
  renderStudio()
  if (!wasOpen) $('#camTitle').focus()
}

function closeStudioAndClear(popHistory = true) {
  if (busy) return
  camera.stop(video)
  showError()
  const toDelete = draftId
  draftId = null
  dirtyPageId = null
  pages = []
  index = 0
  redoAlbumId = null
  keepOriginal = false
  captionInput.value = ''
  studioMode = 'review'
  if (discardDialog.open) discardDialog.close()
  if (editor.open) editor.close()
  if (studio.open) studio.close()
  if (popHistory) popHistoryGuard()
  if (toDelete) {
    void fetch('/drafts/' + toDelete, { method: 'DELETE', headers: { 'X-Paperoni': '1' } }).catch(() => {})
  }
  if (lastTrigger && document.contains(lastTrigger)) {
    lastTrigger.focus()
  }
  lastTrigger = null
}

function requestCloseStudio() {
  if (busy) return
  if (pages.length > 0) {
    openDiscardConfirm()
    return
  }
  closeStudioAndClear(true)
}

function move(to: number) {
  if (!pages[to]) return
  pages.splice(to, 0, pages.splice(index, 1)[0])
  index = to
  persistOrder()
  renderStudio()
  syncEditorPage()
}

async function rotateCurrentPage() {
  const page = pages[index]
  if (!page || !draftId || busy) return
  $<HTMLButtonElement>('#rotate').disabled = $<HTMLButtonElement>('#camRotate').disabled = true
  try {
    await flushDirtyPage()
    const updated = await apiJson<ScanPage>('/drafts/' + draftId + '/pages/' + page.id, 'PATCH', {
      rotateBy: 90,
    })
    const pos = pages.findIndex((p) => p.id === updated.id)
    if (pos >= 0) pages[pos] = updated
    renderStudio()
    syncEditorPage()
  } catch {
    showError(t('studio.errorUpload'))
  } finally {
    $<HTMLButtonElement>('#rotate').disabled = $<HTMLButtonElement>('#camRotate').disabled = false
  }
}

async function add(files: File[], openReview = true) {
  if (!files.length || busy) return []
  showError()
  const incomingBytes = files.reduce((sum, f) => sum + f.size, 0)
  if (pages.length + files.length > MAX_PAGES || totalBytes() + incomingBytes > MAX_BYTES) {
    showError(t('studio.errorLimit'))
    return []
  }
  for (const file of files) {
    if (!['image/jpeg', 'image/png'].includes(file.type)) {
      showError(t('studio.errorOpen'))
      return []
    }
  }
  if (openReview) {
    camera.stop(video)
    openStudio('review')
  }
  lock(true)
  progressBar.value = 0
  progressBar.hidden = false
  setHint(t('studio.hintReading'))
  try {
    const id = await ensureDraft()
    const updated = await uploadPagesWithProgress(id, files)
    pages = updated.pages
    keepOriginal = updated.keepOriginal
    index = pages.length - 1
    renderStudio()
    stripEl.scrollLeft = stripEl.scrollWidth
    return pages
  } catch {
    showError(t('studio.errorOpen'))
    return []
  } finally {
    progressBar.hidden = true
    lock(false)
  }
}

async function launchCamera(trigger: HTMLElement | null = null) {
  if (busy) return
  if (trigger) lastTrigger = trigger
  showError()
  if (pages.length >= MAX_PAGES) {
    showError(t('studio.errorMaxReached'))
    return
  }
  if (camera.hasLiveCamera()) {
    openStudio('live', trigger)
    setHint(t('studio.hintCamera'))
    const started = await camera.start(video)
    if (started) {
      renderStudio()
      return
    }
    if (!pages.length && studio.open) {
      closeStudioAndClear(true)
    } else {
      studioMode = 'review'
      if (pages.length) renderStudio()
    }
  }
  $('#camera').click()
}

async function snapLivePhoto() {
  if (busy || capturing || !camera.isActive()) return
  if (pages.length >= MAX_PAGES) {
    showError(t('studio.errorMaxReached'))
    renderStudio()
    return
  }
  capturing = true
  showError()
  renderStudio()
  try {
    const file = await camera.capture(video)
    if (!file) throw new Error()
    if (totalBytes() + file.size > MAX_BYTES) {
      showError(t('studio.errorSize'))
      return
    }
    triggerFlash()
    const id = await ensureDraft()
    const updated = await uploadPagesWithProgress(id, [file])
    pages = updated.pages
    keepOriginal = updated.keepOriginal
    index = pages.length - 1
  } catch {
    showError(t('studio.errorCapture'))
  } finally {
    capturing = false
    renderStudio()
    stripEl.scrollLeft = stripEl.scrollWidth
  }
}

async function removePageAt(pos: number) {
  const page = pages[pos]
  if (busy || !page || !draftId) return
  showError()
  lock(true)
  try {
    if (dirtyPageId === page.id) dirtyPageId = null
    const updated = await apiJson<DraftResponse>('/drafts/' + draftId + '/pages/' + page.id, 'DELETE')
    pages = updated.pages
    index = Math.max(0, Math.min(pos, pages.length - 1))
    if (!pages.length && editor.open) {
      editor.close()
    }
  } catch {
    showError(t('studio.errorUpload'))
  } finally {
    lock(false)
    renderStudio()
    syncEditorPage()
  }
}

async function setKeepOriginal(next: boolean) {
  if (busy || keepOriginal === next || !draftId) return
  keepOriginal = next
  renderStudio()
  lock(true)
  try {
    await flushDirtyPage()
    const updated = await apiJson<DraftResponse>('/drafts/' + draftId, 'PATCH', { keepOriginal: next })
    pages = updated.pages
    keepOriginal = updated.keepOriginal
  } catch {
    keepOriginal = !next
    showError(t('studio.errorUpload'))
  } finally {
    lock(false)
    renderStudio()
  }
}

export function setupUpload(onUploaded: () => Promise<void>) {
  async function openRedo(album: Album, trigger: HTMLElement | null = null) {
    if (busy || !album || !album.hasImages) return
    if (studio.open) closeStudioAndClear(true)
    lastTrigger = trigger || (document.activeElement instanceof HTMLElement ? document.activeElement : null)
    redoAlbumId = album.id
    captionInput.value = album.caption || ''
    showError()
    openStudio('review', trigger)
    lock(true)
    setHint(t('studio.hintLoadingPhotos'))
    try {
      const created = await apiJson<DraftResponse>('/drafts?redo=' + album.id, 'POST')
      draftId = created.draftId
      pages = created.pages
      keepOriginal = created.keepOriginal
      if (created.caption !== null) captionInput.value = created.caption
      index = 0
      renderStudio()
    } catch {
      showError(t('studio.errorLoadPhotos'))
    } finally {
      lock(false)
    }
  }

  async function submitAlbum() {
    if (!pages.length || !draftId || busy || capturing) return
    camera.stop(video)
    showError()
    lock(true)
    setHint(t('studio.hintUploading'))
    try {
      await flushDirtyPage()
      const response = await fetch('/drafts/' + draftId + '/submit', {
        method: 'POST',
        headers: {
          'X-Paperoni': '1',
          'Content-Type': 'application/json',
        },
        body: JSON.stringify({ caption: captionInput.value.trim() }),
      })
      if (!response.ok) throw new Error(String(response.status))
    } catch {
      showError(t('studio.errorUpload'))
      return
    } finally {
      lock(false)
    }

    draftId = null
    dirtyPageId = null
    pages = []
    index = 0
    redoAlbumId = null
    keepOriginal = false
    captionInput.value = ''
    studioMode = 'review'
    if (discardDialog.open) discardDialog.close()
    if (editor.open) editor.close()
    if (studio.open) studio.close()
    popHistoryGuard()
    if (lastTrigger && document.contains(lastTrigger)) lastTrigger.focus()
    lastTrigger = null
    await onUploaded()
  }

  editor.onclose = () => {
    void showPage(null)
    void flushDirtyPage()
    if (studio.open) renderStudio()
  }

  /* Studio modal controls */
  $<HTMLButtonElement>('#camFlip').onclick = async () => {
    if (busy || capturing) return
    await camera.flip(video)
    renderStudio()
  }
  $('#camSettings').onclick = () => settingsDialog.showModal()
  $('#camClose').onclick = requestCloseStudio
  $('#keepEditing').onclick = () => discardDialog.close()
  $('#confirmDiscard').onclick = () => closeStudioAndClear(true)
  discardDialog.addEventListener('click', (event) => {
    if (event.target === discardDialog) discardDialog.close()
  })
  $<HTMLButtonElement>('#camEdit').onclick = () => openEditorAt(index)
  $<HTMLButtonElement>('#camRotate').onclick = () => void rotateCurrentPage()
  $<HTMLButtonElement>('#camRemove').onclick = () => void removePageAt(index)
  $<HTMLButtonElement>('#camUndo').onclick = () => void removePageAt(pages.length - 1)
  $<HTMLButtonElement>('#camShutter').onclick = () => void snapLivePhoto()
  $<HTMLButtonElement>('#camShootMore').onclick = () => void launchCamera()
  $<HTMLButtonElement>('#colorAutoLevel').onclick = () => void setKeepOriginal(false)
  $<HTMLButtonElement>('#colorKeepOriginal').onclick = () => void setKeepOriginal(true)
  $<HTMLButtonElement>('#generate').onclick = () => void submitAlbum()

  studio.addEventListener('cancel', (event) => {
    event.preventDefault()
    requestCloseStudio()
  })

  /* Guard mobile/browser Back navigation and accidental page unload when draft has photos */
  window.addEventListener('popstate', () => {
    if (ignoreNextPop) {
      ignoreNextPop = false
      return
    }
    if (!studio.open) {
      hasHistoryGuard = false
      return
    }
    hasHistoryGuard = false
    if (discardDialog.open) {
      discardDialog.close()
      pushHistoryGuard()
      return
    }
    if (editor.open) {
      editor.close()
      pushHistoryGuard()
      return
    }
    if (settingsDialog.open) {
      settingsDialog.close()
      pushHistoryGuard()
      return
    }
    if (busy) {
      pushHistoryGuard()
      return
    }
    if (pages.length > 0) {
      pushHistoryGuard()
      openDiscardConfirm()
      return
    }
    closeStudioAndClear(false)
  })

  window.addEventListener('beforeunload', (event) => {
    if (studio.open && pages.length > 0 && !busy) {
      event.preventDefault()
      event.returnValue = ''
    }
  })
  studio.addEventListener('keydown', (event) => {
    if (studioMode !== 'live' || !studio.open || editor.open || settingsDialog.open) return
    if (event.code === 'Space' && !['BUTTON', 'INPUT'].includes(document.activeElement?.tagName ?? '')) {
      event.preventDefault()
      void snapLivePhoto()
    }
  })

  captionInput.onkeydown = (event) => {
    if (event.key === 'Enter' && !event.isComposing) {
      event.preventDefault()
      captionInput.blur()
    }
  }

  /* Crop & Rotate Editor controls */
  $<HTMLButtonElement>('#prevPage').onclick = () => {
    if (index > 0) {
      void flushDirtyPage()
      index--
      renderStudio()
      syncEditorPage()
    }
  }
  $<HTMLButtonElement>('#nextPage').onclick = () => {
    if (index < pages.length - 1) {
      void flushDirtyPage()
      index++
      renderStudio()
      syncEditorPage()
    }
  }
  $<HTMLButtonElement>('#rotate').onclick = () => void rotateCurrentPage()

  onLanguageChange(() => {
    if (studio.open) renderStudio()
    if (editor.open) syncEditorPage()
  })

  return {
    openRedo,
    launchCamera,
    stage(files: File[], trigger: HTMLElement | null) {
      if (trigger) lastTrigger = trigger
      return add(files, true)
    },
  }
}
