import {type Album, client, type Config, type CorrectionMode} from '../../shared/api'
import {formatBytes} from '../../shared/format'
import {detectLocal, getActiveCorners, presetLabel, renderCroppedPreview, rotatePageCorners, showPage,} from './corners'
import {setupCamera} from './camera'
import {onLanguageChange, t} from '../../i18n'

import {element as $, type ScanPage} from './scanPage'

const MAX_PHOTO_BYTES = 30_000_000
const studio = $<HTMLDialogElement>('#cameraModal')
const discardDialog = $<HTMLDialogElement>('#discardConfirm')
const editor = $<HTMLDialogElement>('#editor')
const settingsDialog = $<HTMLDialogElement>('#settings')

const progressBar = $<HTMLProgressElement>('#uploadProgress')
const stageEl = $('#cameraStage')
const video = $<HTMLVideoElement>('#camVideo')
const previewImg = $<HTMLImageElement>('#camPreviewImg')
const emptyPrompt = $('#camEmpty')
const flashEl = $('#camFlash')
const stripEl = $('#camStrip')
const captionRow = $('#captionRow')
const captionInput = $<HTMLInputElement>('#caption')

const pages: ScanPage[] = []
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
const cropPreviewTimers = new WeakMap<ScanPage, number>()

const camera = setupCamera()

function isSupportedImageFile(file: File) {
    if (['image/jpeg', 'image/jpg', 'image/png', 'image/webp'].includes(file.type.toLowerCase())) {
        return true
    }
    return !file.type && /\.(jpe?g|png|webp)$/i.test(file.name)
}

function fileExtensionFor(mime: string) {
    if (mime === 'image/png') return 'png'
    if (mime === 'image/webp') return 'webp'
    return 'jpg'
}

function totalBytes() {
    return pages.reduce((sum, page) => sum + page.file.size, 0)
}

function showError(text = '') {
    const target = studio.open ? $('#camError') : $('#fileError')
    const other = studio.open ? $('#fileError') : $('#camError')
    other.textContent = ''
    other.hidden = true
    target.textContent = text
    target.hidden = !text
}

function revokePageUrls(page: ScanPage) {
    if (page.previewUrl) URL.revokeObjectURL(page.previewUrl)
    if (page.croppedUrl) URL.revokeObjectURL(page.croppedUrl)
    if (page.originalUrl) URL.revokeObjectURL(page.originalUrl)
}

function getDisplayUrl(page: ScanPage) {
    if (!page) return ''
    return page.croppedUrl || page.url
}

function activeCorrectionMode(): CorrectionMode {
    if (keepOriginal) return 'None'
    const configured = client.getQueryData<Config>(['config'])?.correctionMode
    return configured === 'ShadowNormalized' || configured === 'AutoLevels' || configured === 'None'
        ? configured
        : 'AutoLevels'
}

async function refreshCropPreview(page: ScanPage) {
    if (!page) return
    const rev = (page.cropRev = (page.cropRev || 0) + 1)
    const corners = getActiveCorners(page)
    const mode = activeCorrectionMode()
    if (!corners && mode === 'None') {
        if (page.croppedUrl) {
            URL.revokeObjectURL(page.croppedUrl)
            page.croppedUrl = null
            renderStudio()
        }
        return
    }
    const previewUrl = await renderCroppedPreview(page.url, corners, mode)
    if (rev !== page.cropRev || !pages.includes(page)) {
        if (previewUrl) URL.revokeObjectURL(previewUrl)
        return
    }
    if (page.croppedUrl) URL.revokeObjectURL(page.croppedUrl)
    page.croppedUrl = previewUrl
    if (!dragState && !busy) renderStudio()
}

function prefetchPage(page: ScanPage) {
    void refreshCropPreview(page)
    void detectLocal(page).then(() => {
        if (pages.includes(page) && getActiveCorners(page)) {
            void refreshCropPreview(page)
        }
    })
}

function refreshAllPreviews() {
    pages.forEach((page) => void refreshCropPreview(page))
}

function scheduleCropPreview(page: ScanPage) {
    clearTimeout(cropPreviewTimers.get(page))
    cropPreviewTimers.set(
        page,
        window.setTimeout(() => {
            cropPreviewTimers.delete(page)
            if (pages.includes(page)) void refreshCropPreview(page)
        }, 110),
    )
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
        '#camTorch',
        '#camFlip',
        '#camClose',
        '#camEdit',
        '#camRotate',
        '#camColorMode',
        '#camRemove',
        '#camUndo',
        '#camShutter',
        '#camShootMore',
    ]) {
        $<HTMLButtonElement>(selector).disabled = busy
    }
    $<HTMLButtonElement>('#generate').disabled = busy || !pages.length
    captionInput.readOnly = busy
    stripEl.inert = $('#image').inert = busy
    if (!busy) renderStudio()
}

function syncEditorPage() {
    if (!pages.length || !editor.open) return
    index = Math.max(0, Math.min(index, pages.length - 1))
    const page = pages[index]
    const multi = pages.length > 1
    $('#summary').textContent = multi
        ? t('viewer.pageOf', {page: index + 1, total: pages.length})
        : t('editor.cropRotate')
    $<HTMLButtonElement>('#prevPage').hidden = !multi
    $<HTMLButtonElement>('#nextPage').hidden = !multi
    $<HTMLButtonElement>('#prevPage').disabled = index === 0
    $<HTMLButtonElement>('#nextPage').disabled = index >= pages.length - 1
    showPage(page, () => {
        renderStudio()
        scheduleCropPreview(page)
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
        } catch {
        }
    }
    dragState = null
}

function beginThumbDrag() {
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
    if (stripEl.setPointerCapture) {
        try {
            stripEl.setPointerCapture(dragState.pointerId)
            dragState.captured = true
        } catch {
        }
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
            beginThumbDrag()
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
    {passive: false},
)

function endThumbDrag(event: PointerEvent) {
    if (!dragState || event.pointerId !== dragState.pointerId) return
    const wasActive = dragState.active
    cleanupDrag()
    if (wasActive) {
        suppressNextClick = true
        setTimeout(() => {
            suppressNextClick = false
        }, 120)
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
    const aiMaxPages = client.getQueryData<Config>(['config'])?.aiMaxPages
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
            ? t('studio.counterWithSize', {count, size: formatBytes(bytes)})
            : t('studio.counter', {count: 0})

    /* Top bar buttons */
    const torchBtn = $<HTMLButtonElement>('#camTorch')
    torchBtn.hidden = !isLive
    torchBtn.disabled = busy || capturing || !camera.isActive()
    const torchOn = camera.isTorchOn()
    const torchLabel = torchOn ? t('studio.flashOn') : t('studio.flashOff')
    torchBtn.setAttribute('aria-pressed', String(torchOn))
    torchBtn.setAttribute('aria-label', torchLabel)
    torchBtn.title = torchLabel

    $<HTMLButtonElement>('#camFlip').hidden = !isLive
    $<HTMLButtonElement>('#camFlip').disabled = busy || capturing || !camera.isActive()

    /* Stage */
    video.hidden = !isLive
    previewImg.hidden = isLive || !current
    emptyPrompt.hidden = isLive || Boolean(current)
    const currentSrc = getDisplayUrl(current)
    if (!isLive && current && previewImg.src !== currentSrc) {
        previewImg.src = currentSrc
    }

    /* Selected-page toolbar & page badge (review mode only) */
    const pageBar = $('#studioPageBar')
    const pageLabel = $('#studioPageLabel')
    const showReviewControls = !isLive && count > 0
    pageBar.hidden = !showReviewControls
    pageLabel.hidden = !showReviewControls
    if (showReviewControls) {
        pageLabel.textContent = index + 1 + ' / ' + count
        $<HTMLButtonElement>('#camEdit').disabled = busy
        $<HTMLButtonElement>('#camRotate').disabled = busy
        const colorBtn = $<HTMLButtonElement>('#camColorMode')
        const colorLabel = `${t('studio.colorMode')}: ${keepOriginal ? t('studio.keepOriginal') : t('studio.autoLevel')}`
        colorBtn.setAttribute('aria-pressed', String(!keepOriginal))
        colorBtn.setAttribute('aria-label', colorLabel)
        colorBtn.title = colorLabel
        colorBtn.disabled = busy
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
                ? t('studio.thumbAriaDrag', {current: i + 1, total: count})
                : t('studio.thumbAria', {current: i + 1, total: count}),
        )
        const img = new Image(50, 64)
        img.src = getDisplayUrl(page)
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
                dragState.timer = setTimeout(beginThumbDrag, 180)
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

    if (!isLive) {
        const addMore = document.createElement('button')
        addMore.type = 'button'
        addMore.id = 'camAddFiles'
        addMore.className = 'cam-thumb-add'
        addMore.disabled = busy
        addMore.setAttribute('aria-label', t('studio.addFiles'))
        addMore.title = t('studio.addFiles')
        addMore.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 5v14M5 12h14"/></svg>'
        addMore.onclick = () => $('#files').click()
        stripEl.append(addMore)
    }
    syncStripScrollMode()
    requestAnimationFrame(syncStripScrollMode)

    /* Caption field (review mode with >= 1 photo) */
    captionRow.hidden = isLive || count === 0

    /* Hint / Status line (only shown when informative, keeping review mode spacious) */
    if (!busy) {
        if (aiMaxPages && count > aiMaxPages) setHint(t('studio.aiPages', {max: aiMaxPages}))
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
    shutterBtn.disabled = busy || capturing || !camera.isActive()

    shootMoreBtn.disabled = busy
    const shootLabel = count === 0 ? t('studio.takePhoto') : t('studio.shootNum', {num: count + 1})
    shootMoreBtn.setAttribute('aria-label', shootLabel)
    shootMoreBtn.title = shootLabel

    generateBtn.disabled = busy || capturing || count === 0
    $('#generateLabel').textContent = count > 1 ? t('studio.sendCount', {count}) : t('studio.send')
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
        history.pushState({paperoniStudio: true}, '')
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
    $('#discardMessage').textContent = count === 1 ? t('studio.discardOne') : t('studio.discardMany', {count})
    if (!discardDialog.open) discardDialog.showModal()
    $('#keepEditing').focus()
}

function openStudio(mode: StudioMode) {
    studioMode = mode
    const wasOpen = studio.open
    if (!wasOpen) {
        studio.showModal()
        pushHistoryGuard()
    }
    renderStudio()
    if (!wasOpen) $('#camTitle').focus()
}

function closeStudioAndClear(popHistory: boolean) {
    if (busy) return
    camera.stop(video)
    showError()
    pages.splice(0).forEach(revokePageUrls)
    index = 0
    redoAlbumId = null
    keepOriginal = false
    captionInput.value = ''
    studioMode = 'review'
    if (discardDialog.open) discardDialog.close()
    if (editor.open) editor.close()
    if (studio.open) studio.close()
    if (popHistory) popHistoryGuard()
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
    renderStudio()
    syncEditorPage()
}

const MAX_ROTATED_PREVIEW_SIDE = 1600
const MAX_ROTATED_UPLOAD_SIDE = 3200

async function renderRotatedBlob(
    originalUrl: string,
    degrees: number,
    maxSide: number,
    mimeType = 'image/jpeg',
    quality = 0.9,
) {
    const img = new Image()
    img.src = originalUrl
    await img.decode()
    const scale = Math.min(1, maxSide / Math.max(img.naturalWidth, img.naturalHeight))
    const w = Math.max(1, Math.round(img.naturalWidth * scale))
    const h = Math.max(1, Math.round(img.naturalHeight * scale))
    const swap = degrees === 90 || degrees === 270
    const canvas = document.createElement('canvas')
    canvas.width = swap ? h : w
    canvas.height = swap ? w : h
    const ctx = canvas.getContext('2d')!
    ctx.translate(canvas.width / 2, canvas.height / 2)
    ctx.rotate((degrees * Math.PI) / 180)
    ctx.drawImage(img, -w / 2, -h / 2, w, h)
    return new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, mimeType, quality))
}

async function renderRotatedPreview(originalUrl: string, degrees: number) {
    const blob = await renderRotatedBlob(originalUrl, degrees, MAX_ROTATED_PREVIEW_SIDE)
    return blob ? URL.createObjectURL(blob) : null
}

async function rotateCurrentPage() {
    const page = pages[index]
    if (!page || busy) return
    $<HTMLButtonElement>('#rotate').disabled = $<HTMLButtonElement>('#camRotate').disabled = true
    try {
        const nextRotation = ((page.rotation || 0) + 90) % 360
        const rotatedUrl = nextRotation === 0 ? null : await renderRotatedPreview(page.originalUrl, nextRotation)
        if (!pages.includes(page)) {
            if (rotatedUrl) URL.revokeObjectURL(rotatedUrl)
            return
        }
        page.rotation = nextRotation
        rotatePageCorners(page)
        if (page.previewUrl) {
            URL.revokeObjectURL(page.previewUrl)
            page.previewUrl = null
        }
        if (page.rotation === 0) {
            page.url = page.originalUrl
        } else if (rotatedUrl) {
            page.previewUrl = rotatedUrl
            page.url = rotatedUrl
        }
        renderStudio()
        refreshCropPreview(page)
        syncEditorPage()
    } finally {
        $<HTMLButtonElement>('#rotate').disabled = $<HTMLButtonElement>('#camRotate').disabled = false
    }
}

async function add(files: File[]) {
    if (!files.length || busy) return
    if (files.some((file) => file.size > MAX_PHOTO_BYTES)) {
        showError(t('studio.errorSize'))
        return
    }
    showError()
    lock(true)
    setHint(t('studio.hintReading'))
    const added: ScanPage[] = []
    try {
        for (const file of files) {
            if (!isSupportedImageFile(file)) throw new Error()
            const url = URL.createObjectURL(file)
            added.push({file, url, originalUrl: url, previewUrl: null, rotation: 0})
            const image = new Image()
            image.src = url
            await image.decode()
        }
        pages.push(...added)
        index = pages.length - 1
        camera.stop(video)
        openStudio('review')
        added.forEach(prefetchPage)
        stripEl.scrollLeft = stripEl.scrollWidth
    } catch {
        added.forEach(revokePageUrls)
        showError(t('studio.errorOpen'))
    } finally {
        lock(false)
    }
}

async function launchCamera(trigger: HTMLElement | null = null) {
    if (busy) return
    if (trigger) lastTrigger = trigger
    showError()
    if (camera.hasLiveCamera()) {
        openStudio('live')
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
    capturing = true
    showError()
    renderStudio()
    try {
        const file = await camera.capture(video)
        if (!file) throw new Error()
        if (file.size > MAX_PHOTO_BYTES) {
            showError(t('studio.errorSize'))
            return
        }
        const url = URL.createObjectURL(file)
        const capturedPage: ScanPage = {file, url, originalUrl: url, previewUrl: null, rotation: 0}
        pages.push(capturedPage)
        index = pages.length - 1
        triggerFlash()
        prefetchPage(capturedPage)
    } catch {
        showError(t('studio.errorCapture'))
    } finally {
        capturing = false
        renderStudio()
        stripEl.scrollLeft = stripEl.scrollWidth
    }
}

function removePageAt(pos: number) {
    if (busy || !pages[pos]) return
    showError()
    const [removed] = pages.splice(pos, 1)
    revokePageUrls(removed)
    index = Math.max(0, Math.min(pos, pages.length - 1))
    if (!pages.length && editor.open) {
        editor.close()
    }
    renderStudio()
    syncEditorPage()
}

function upload(method: 'POST' | 'PUT', url: string, body: FormData) {
    return new Promise<void>((resolve, reject) => {
        const request = new XMLHttpRequest()
        request.open(method, url)
        request.setRequestHeader('X-Paperoni', '1')
        request.upload.onprogress = (event) => {
            if (event.lengthComputable) {
                const pct = Math.round((100 * event.loaded) / event.total)
                progressBar.value = pct
                setHint(t('studio.hintUploadingPct', {pct}))
            }
        }
        request.onerror = () => reject(new Error('network'))
        request.onload = () => (request.status === 202 ? resolve() : reject(request.status))
        request.send(body)
    })
}

export function setupUpload(onUploaded: () => Promise<void>) {
    async function openRedo(album: Album, trigger: HTMLElement | null) {
        if (busy || !album || !album.hasImages) return
        if (studio.open) closeStudioAndClear(false)
        lastTrigger = trigger || (document.activeElement instanceof HTMLElement ? document.activeElement : null)
        redoAlbumId = album.id
        keepOriginal = Boolean(album.keepOriginal)
        captionInput.value = album.userInstruction || ''
        showError()
        openStudio('review')
        lock(true)
        setHint(t('studio.hintLoadingPhotos'))
        const loaded: ScanPage[] = []
        try {
            const total = Math.max(1, album.photoCount || album.pages || 1)
            for (let n = 1; n <= total; n++) {
                const res = await fetch('/albums/' + album.id + '/photos/' + n)
                if (!res.ok) throw new Error()
                const blob = await res.blob()
                const type =
                    blob.type === 'image/png' || blob.type === 'image/webp' ? blob.type : 'image/jpeg'
                const ext = fileExtensionFor(type)
                const file = new File([blob], 'photo-' + n + '.' + ext, {type})
                const url = URL.createObjectURL(file)
                const saved = album.pageOptions?.[n - 1]
                const savedCorners = saved?.corners?.length === 4 ? saved.corners.map((p) => ({...p})) : null
                const page: ScanPage = {
                    file,
                    url,
                    originalUrl: url,
                    previewUrl: null,
                    croppedUrl: null,
                    rotation: 0,
                    ...(saved?.full ? {full: true} : {}),
                    ...(savedCorners ? {corners: savedCorners, activePreset: 'manual'} : {}),
                }
                loaded.push(page)
                const img = new Image()
                img.src = url
                await img.decode()
            }
            pages.push(...loaded)
            index = 0
            renderStudio()
            loaded.forEach(prefetchPage)
        } catch {
            loaded.forEach(revokePageUrls)
            showError(t('studio.errorLoadPhotos'))
        } finally {
            lock(false)
        }
    }

    async function submitAlbum() {
        if (!pages.length || busy || capturing) return
        camera.stop(video)
        const method = redoAlbumId !== null ? 'PUT' : 'POST'
        const targetUrl = redoAlbumId !== null ? '/albums/' + redoAlbumId : '/albums'
        showError()
        lock(true)
        progressBar.value = 0
        progressBar.hidden = false
        setHint(t('studio.hintUploading'))

        try {
            await Promise.all(pages.map((page) => (page.full ? null : detectLocal(page))))
            const uploadFiles = await Promise.all(
                pages.map(async (page) => {
                    if (!page.rotation) return {blob: page.file as Blob, ext: fileExtensionFor(page.file.type)}
                    const mimeType = page.file.type === 'image/png' ? 'image/png' : 'image/jpeg'
                    const rotated = await renderRotatedBlob(page.originalUrl, page.rotation, MAX_ROTATED_UPLOAD_SIDE, mimeType, 0.92)
                    if (!rotated) throw new Error('Failed to rotate image')
                    return {blob: rotated, ext: fileExtensionFor(mimeType)}
                }),
            )

            const body = new FormData()
            const userInstruction = captionInput.value.trim()
            const metadata = {
                ...(userInstruction ? {userInstruction} : {}),
                ...(keepOriginal ? {keepOriginal: true} : {}),
                pages: pages.map((page) => {
                    if (page.full) return {full: true}
                    const corners = getActiveCorners(page)
                    return corners ? {corners} : {}
                }),
            }
            body.append('metadata', JSON.stringify(metadata))
            uploadFiles.forEach(({blob, ext}) => {
                body.append('files', blob, 'page.' + ext)
            })

            await upload(method, targetUrl, body)
        } catch (err) {
            showError(err === 409 ? t('viewer.deleteBusyError') : t('studio.errorUpload'))
            return
        } finally {
            progressBar.hidden = true
            lock(false)
        }

        closeStudioAndClear(true)
        await onUploaded()
    }

    editor.onclose = () => {
        const activePage = pages[index]
        showPage(null)
        if (activePage) refreshCropPreview(activePage)
        if (studio.open) renderStudio()
    }

    /* Studio modal controls */
    $<HTMLButtonElement>('#camTorch').onclick = async () => {
        if (busy || capturing) return
        const ok = await camera.toggleTorch(video)
        renderStudio()
        if (!ok) setHint(t('studio.flashUnavailable'))
    }
    $<HTMLButtonElement>('#camFlip').onclick = async () => {
        if (busy || capturing) return
        await camera.flip(video)
        renderStudio()
    }
    $('#camClose').onclick = requestCloseStudio
    $('#keepEditing').onclick = () => discardDialog.close()
    $('#confirmDiscard').onclick = () => closeStudioAndClear(true)
    discardDialog.addEventListener('click', (event) => {
        if (event.target === discardDialog) discardDialog.close()
    })
    $<HTMLButtonElement>('#camEdit').onclick = () => openEditorAt(index)
    $<HTMLButtonElement>('#camRotate').onclick = rotateCurrentPage
    $<HTMLButtonElement>('#camColorMode').onclick = () => {
        if (busy) return
        keepOriginal = !keepOriginal
        renderStudio()
        refreshAllPreviews()
    }
    $<HTMLButtonElement>('#camRemove').onclick = () => removePageAt(index)
    $<HTMLButtonElement>('#camUndo').onclick = () => removePageAt(pages.length - 1)
    $<HTMLButtonElement>('#camShutter').onclick = snapLivePhoto
    $<HTMLButtonElement>('#camShootMore').onclick = () => launchCamera()
    $<HTMLButtonElement>('#generate').onclick = submitAlbum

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
        if (!studio.open || editor.open || settingsDialog.open) return
        if (studioMode === 'live') {
            if (event.code === 'Space' && !['BUTTON', 'INPUT'].includes(document.activeElement?.tagName ?? '')) {
                event.preventDefault()
                snapLivePhoto()
            }
            return
        }
        if (
            studioMode === 'review' &&
            pages.length > 1 &&
            !busy &&
            !['INPUT', 'TEXTAREA', 'SELECT'].includes(document.activeElement?.tagName ?? '') &&
            !document.activeElement?.classList.contains('cam-thumb')
        ) {
            if (event.key === 'ArrowLeft' && index > 0) {
                event.preventDefault()
                stepPage(-1)
            } else if (event.key === 'ArrowRight' && index < pages.length - 1) {
                event.preventDefault()
                stepPage(1)
            }
        }
    })

    function animateStageSlide(fromOffsetPx: number) {
        previewImg.style.transition = 'none'
        previewImg.style.transform = `translate3d(${fromOffsetPx}px, 0, 0)`
        previewImg.style.opacity = '0.65'
        void previewImg.offsetWidth
        previewImg.style.transition = 'transform 190ms cubic-bezier(0.22, 1, 0.36, 1), opacity 190ms ease'
        previewImg.style.transform = ''
        previewImg.style.opacity = ''
    }

    function stepPage(delta: -1 | 1) {
        const next = index + delta
        if (next < 0 || next >= pages.length) return
        index = next
        renderStudio()
        animateStageSlide(delta > 0 ? 32 : -32)
        const activeThumb = stripEl.querySelectorAll<HTMLButtonElement>('.cam-thumb')[index]
        activeThumb?.scrollIntoView({behavior: 'smooth', inline: 'nearest', block: 'nearest'})
    }

    /* Horizontal swipe on the photo stage to move between photos */
    interface SwipeState {
        pointerId: number
        startX: number
        startY: number
        startTime: number
        dx: number
        axis: 'x' | 'y' | null
        captured: boolean
    }

    let swipe: SwipeState | null = null

    function resetSwipeVisual() {
        previewImg.style.transition = 'transform 180ms cubic-bezier(0.22, 1, 0.36, 1), opacity 180ms ease'
        previewImg.style.transform = ''
        previewImg.style.opacity = ''
    }

    stageEl.addEventListener('pointerdown', (event) => {
        if (studioMode !== 'review' || busy || pages.length < 2) return
        if (event.pointerType === 'mouse' && event.button !== 0) return
        const target = event.target as HTMLElement | null
        if (target?.closest('#studioPageBar, button')) return
        swipe = {
            pointerId: event.pointerId,
            startX: event.clientX,
            startY: event.clientY,
            startTime: performance.now(),
            dx: 0,
            axis: null,
            captured: false,
        }
    })

    stageEl.addEventListener('pointermove', (event) => {
        if (!swipe || event.pointerId !== swipe.pointerId) return
        const dx = event.clientX - swipe.startX
        const dy = event.clientY - swipe.startY
        if (!swipe.axis) {
            if (Math.hypot(dx, dy) < 8) return
            if (Math.abs(dx) > Math.abs(dy) * 1.15) {
                swipe.axis = 'x'
                try {
                    stageEl.setPointerCapture(event.pointerId)
                    swipe.captured = true
                } catch {
                }
                previewImg.style.transition = 'none'
            } else {
                swipe.axis = 'y'
                return
            }
        }
        if (swipe.axis !== 'x') return
        event.preventDefault()
        swipe.dx = dx
        const atEdge = (index === 0 && dx > 0) || (index === pages.length - 1 && dx < 0)
        const visualDx = atEdge ? dx * 0.28 : dx
        const width = Math.max(200, stageEl.clientWidth)
        previewImg.style.transform = `translate3d(${visualDx}px, 0, 0)`
        previewImg.style.opacity = String(Math.max(0.55, 1 - Math.abs(visualDx) / (width * 1.4)))
    })

    function finishSwipe(event: PointerEvent, cancelled: boolean) {
        if (!swipe || event.pointerId !== swipe.pointerId) return
        const current = swipe
        swipe = null
        if (current.captured && stageEl.hasPointerCapture?.(current.pointerId)) {
            try {
                stageEl.releasePointerCapture(current.pointerId)
            } catch {
            }
        }
        if (current.axis !== 'x') return
        if (cancelled) {
            resetSwipeVisual()
            return
        }
        const elapsed = Math.max(1, performance.now() - current.startTime)
        const velocity = current.dx / elapsed
        const width = Math.max(200, stageEl.clientWidth)
        const threshold = Math.min(84, width * 0.2)
        const shouldMove =
            Math.abs(current.dx) >= threshold || (Math.abs(velocity) >= 0.42 && Math.abs(current.dx) >= 20)

        if (shouldMove && current.dx < 0 && index < pages.length - 1) {
            stepPage(1)
        } else if (shouldMove && current.dx > 0 && index > 0) {
            stepPage(-1)
        } else {
            resetSwipeVisual()
        }
    }

    stageEl.addEventListener('pointerup', (event) => finishSwipe(event, false))
    stageEl.addEventListener('pointercancel', (event) => finishSwipe(event, true))

    captionInput.onkeydown = (event) => {
        if (event.key === 'Enter' && !event.isComposing) {
            event.preventDefault()
            captionInput.blur()
        }
    }

    /* Crop & Rotate Editor controls */
    $<HTMLButtonElement>('#prevPage').onclick = () => {
        if (index > 0) {
            index--
            renderStudio()
            syncEditorPage()
        }
    }
    $<HTMLButtonElement>('#nextPage').onclick = () => {
        if (index < pages.length - 1) {
            index++
            renderStudio()
            syncEditorPage()
        }
    }
    $<HTMLButtonElement>('#rotate').onclick = rotateCurrentPage

    onLanguageChange(() => {
        requestAnimationFrame(() => {
            if (studio.open) renderStudio()
            if (editor.open) syncEditorPage()
        })
    })

    return {
        openRedo,
        launchCamera,
        stage(files: File[], trigger: HTMLElement | null) {
            if (trigger) lastTrigger = trigger
            return add(files)
        },
    }
}
