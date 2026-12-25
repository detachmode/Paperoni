import { detectBackground, detectLocal, updateAiButton, showPage, rotatePageCorners, getActiveCorners, renderCroppedPreview } from './corners.js';
import { setupCamera } from './camera.js';

const $ = selector => document.querySelector(selector);
const MAX_PAGES = 20;
const MAX_BYTES = 29_980_000;

const studio = $('#cameraModal');
const discardDialog = $('#discardConfirm');
const editor = $('#editor');
const settingsDialog = $('#settings');
const skipCropInput = $('#skipCrop');
const dropHint = $('#dropHint');
const progressBar = $('#uploadProgress');
const video = $('#camVideo');
const previewImg = $('#camPreviewImg');
const emptyPrompt = $('#camEmpty');
const flashEl = $('#camFlash');
const stripEl = $('#camStrip');
const captionRow = $('#captionRow');
const captionInput = $('#caption');

const pages = [];
let index = 0;
let studioMode = 'review'; // 'live' | 'review'
let busy = false;
let capturing = false;
let dragDepth = 0;
let lastTrigger = null;
let hasHistoryGuard = false;
let ignoreNextPop = false;
let redoAlbumId = null;
let cropPreviewTimer = null;

const camera = setupCamera();

const autoAi = $('#autoAi');
const autoAiKey = 'paperoni-auto-ai-edges';
const aiQueue = [];
let localQueue = Promise.resolve();
let aiRunning = 0;

function stopAi(page) {
  page.aiJob?.abort();
  page.aiJob = null;
}

function applyAutomaticCrop(page) {
  if (page.cropChosen || page.full) return;
  page.corners = page.aiCorners || null;
  page.activePreset = page.aiCorners ? 'ai' : page.bestPreset;
  refreshCropPreview(page);
}

async function analyzePage(page, signal) {
  try {
    if (!page.decisionEnabled) return;
    const corners = await detectBackground(page, signal);
    if (signal.aborted || !corners) return;
    page.aiCorners = corners;
    applyAutomaticCrop(page);
  } catch {
    // Keep the local crop available when the model or image decoder fails.
  } finally {
    if (!signal.aborted) {
      page.aiJob = null;
      page.aiFailed = !page.aiCorners;
      if (editor.open && pages[index] === page) {
        if (page.cropChosen) updateAiButton(page);
        else syncEditorPage();
      }
      if (!dragState && !busy) renderStudio();
    }
  }
}

function runAiQueue() {
  while (aiRunning < 2 && aiQueue.length) {
    const { page, signal } = aiQueue.shift();
    if (signal.aborted) continue;
    aiRunning++;
    analyzePage(page, signal).finally(() => {
      aiRunning--;
      runAiQueue();
    });
  }
}

function queueAi(added) {
  if (!autoAi.checked || skipCropInput.checked || $('#autoAiRow').hidden) return;
  for (const page of added) {
    if (page.aiJob || page.cropChosen || page.full) continue;
    if (page.aiCorners) {
      applyAutomaticCrop(page);
      continue;
    }
    page.aiJob = new AbortController();
    const { signal } = page.aiJob;
    // Local previews for later pages should not wait for earlier cloud requests.
    localQueue = localQueue.then(async () => {
      if (signal.aborted) return;
      await detectLocal(page);
      if (signal.aborted) return;
      if (!page.cropChosen) refreshCropPreview(page);
      aiQueue.push({ page, signal });
      runAiQueue();
    });
  }
}

function syncAutomaticCrops() {
  autoAi.disabled = skipCropInput.checked;
  if (autoAi.checked && !skipCropInput.checked) {
    queueAi(pages);
    for (const page of pages) {
      if (page.cropChosen) refreshCropPreview(page);
    }
  } else {
    for (const page of pages) {
      stopAi(page);
      page.aiFailed = false;
      if (!page.cropChosen && page.activePreset === 'ai') {
        page.corners = null;
        page.activePreset = page.bestPreset;
      }
      refreshCropPreview(page);
    }
  }
  if (studio.open) renderStudio();
  if (editor.open) syncEditorPage();
}

async function setupAutomaticCrops() {
  try {
    const response = await fetch('/corners/decision');
    if (!response.ok || !(await response.json()).enabled) return;
  } catch {
    return;
  }
  $('#autoAiRow').hidden = false;
  try { autoAi.checked = localStorage.getItem(autoAiKey) === 'on'; } catch {}
  autoAi.onchange = () => {
    try { localStorage.setItem(autoAiKey, autoAi.checked ? 'on' : 'off'); } catch {}
    syncAutomaticCrops();
  };
  autoAi.disabled = skipCropInput.checked;
  if (autoAi.checked && pages.length) syncAutomaticCrops();
}

function formatBytes(bytes) {
  if (bytes < 1024 * 1024) return Math.max(1, Math.round(bytes / 1024)) + ' KB';
  return (bytes / (1024 * 1024)).toFixed(1) + ' MB';
}

function totalBytes() {
  return pages.reduce((sum, page) => sum + page.file.size, 0);
}

function showError(text = '') {
  const target = studio.open ? $('#camError') : $('#fileError');
  const other = studio.open ? $('#fileError') : $('#camError');
  other.textContent = '';
  other.hidden = true;
  target.textContent = text;
  target.hidden = !text;
}

function revokePageUrls(page) {
  stopAi(page);
  if (page.previewUrl) URL.revokeObjectURL(page.previewUrl);
  if (page.croppedUrl) URL.revokeObjectURL(page.croppedUrl);
  if (page.originalUrl) URL.revokeObjectURL(page.originalUrl);
}

function getDisplayUrl(page) {
  if (!page) return '';
  if (skipCropInput.checked || page.full) return page.url;
  return page.croppedUrl || page.url;
}

async function refreshCropPreview(page) {
  if (!page) return;
  const rev = (page.cropRev = (page.cropRev || 0) + 1);
  const corners = skipCropInput.checked ? null : getActiveCorners(page);
  if (!corners) {
    if (page.croppedUrl) {
      URL.revokeObjectURL(page.croppedUrl);
      page.croppedUrl = null;
      renderStudio();
    }
    return;
  }
  const warpedUrl = await renderCroppedPreview(page.url, corners);
  if (rev !== page.cropRev || !pages.includes(page)) {
    if (warpedUrl) URL.revokeObjectURL(warpedUrl);
    return;
  }
  if (page.croppedUrl) URL.revokeObjectURL(page.croppedUrl);
  page.croppedUrl = warpedUrl;
  if (!dragState && !busy) renderStudio();
}

function scheduleCropPreview(page) {
  clearTimeout(cropPreviewTimer);
  cropPreviewTimer = setTimeout(() => refreshCropPreview(page), 110);
}

function triggerFlash() {
  flashEl.classList.remove('active');
  void flashEl.offsetWidth;
  flashEl.classList.add('active');
}

function syncSkipIndicators() {
  const skip = skipCropInput.checked;
  $('#settingsDot').hidden = !skip;
  $('#camSettingsDot').hidden = !skip;
  $('#studioSkipBadge').hidden = !skip;
}

function pageBadgeText(page) {
  const parts = [];
  if (skipCropInput.checked || page.full) parts.push('Full');
  else if (page.aiJob && !page.cropChosen) parts.push('AI…');
  else if (page.aiFailed && !page.cropChosen) parts.push('Local');
  else if (page.activePreset === 'ai') parts.push('AI edges');
  else if (page.activePreset === 'manual') parts.push('Edited');
  else if (page.corners && page.activePreset) {
    const label = page.presets?.find(p => p.id === page.activePreset)?.label;
    if (label) parts.push(label);
  }
  if (page.rotation) parts.push(page.rotation + '°');
  return parts.join(' ');
}

function lock(value) {
  busy = value;
  for (const selector of ['#add', '#take', '#options', '#camFlip', '#camSettings', '#camClose', '#camEdit', '#camRotate', '#camRemove', '#camUndo', '#camShutter', '#camShootMore']) {
    const el = $(selector);
    if (el) el.disabled = busy;
  }
  $('#generate').disabled = busy || !pages.length;
  captionInput.readOnly = busy;
  stripEl.inert = $('#image').inert = busy;
  if (!busy) renderStudio();
}

function syncEditorPage() {
  if (!pages.length || !editor.open) return;
  index = Math.max(0, Math.min(index, pages.length - 1));
  const page = pages[index];
  const multi = pages.length > 1;
  $('#summary').textContent = multi ? 'Page ' + (index + 1) + ' of ' + pages.length : 'Crop & rotate';
  $('#prevPage').hidden = !multi;
  $('#nextPage').hidden = !multi;
  $('#prevPage').disabled = index === 0;
  $('#nextPage').disabled = index >= pages.length - 1;
  showPage(page, skipCropInput.checked, () => {
    renderStudio();
    scheduleCropPreview(page);
  });
}

/* Pointer-based Drag-and-Drop Reordering (works on both touchscreens and mouse) */
let dragState = null;
let suppressNextClick = false;

function cleanupDrag() {
  if (!dragState) return;
  clearTimeout(dragState.timer);
  dragState.ghost?.remove();
  dragState.slotEl?.classList.remove('is-drag-slot');
  stripEl.classList.remove('reordering');
  if (dragState.captured && stripEl.hasPointerCapture?.(dragState.pointerId)) {
    try { stripEl.releasePointerCapture(dragState.pointerId); } catch {}
  }
  dragState = null;
}

function beginThumbDrag(event) {
  if (!dragState || dragState.active) return;
  dragState.active = true;
  dragState.moved = true;
  clearTimeout(dragState.timer);
  const slotEl = dragState.slotEl;
  const rect = slotEl.getBoundingClientRect();

  const ghost = slotEl.cloneNode(true);
  ghost.classList.remove('is-drag-slot');
  ghost.classList.add('cam-drag-ghost');
  ghost.style.width = rect.width + 'px';
  ghost.style.height = rect.height + 'px';
  ghost.style.left = '0px';
  ghost.style.top = '0px';
  studio.append(ghost);

  dragState.ghost = ghost;
  dragState.offsetX = dragState.lastX - rect.left;
  dragState.offsetY = dragState.lastY - rect.top;
  ghost.style.transform = 'translate3d(' + (dragState.lastX - dragState.offsetX) + 'px,' + (dragState.lastY - dragState.offsetY) + 'px,0) scale(1.08)';

  slotEl.classList.add('is-drag-slot');
  stripEl.classList.add('reordering');
  if (event && stripEl.setPointerCapture) {
    try {
      stripEl.setPointerCapture(dragState.pointerId);
      dragState.captured = true;
    } catch {}
  }
  if (dragState.pointerType === 'touch' && navigator.vibrate) {
    navigator.vibrate(12);
  }
}

function updateThumbDrag(clientX, clientY) {
  if (!dragState || !dragState.active) return;
  dragState.lastX = clientX;
  dragState.lastY = clientY;
  dragState.ghost.style.transform = 'translate3d(' + (clientX - dragState.offsetX) + 'px,' + (clientY - dragState.offsetY) + 'px,0) scale(1.08)';

  const stripRect = stripEl.getBoundingClientRect();
  if (clientX < stripRect.left + 32) stripEl.scrollLeft -= 8;
  else if (clientX > stripRect.right - 32) stripEl.scrollLeft += 8;

  const thumbs = Array.from(stripEl.querySelectorAll('.cam-thumb'));
  if (thumbs.length < 2) return;
  let targetIdx = dragState.currentIdx;
  for (let i = 0; i < thumbs.length; i++) {
    const r = thumbs[i].getBoundingClientRect();
    const mid = r.left + r.width * 0.5;
    if (i < dragState.currentIdx && clientX < mid) {
      targetIdx = i;
      break;
    }
    if (i > dragState.currentIdx && clientX > mid) {
      targetIdx = i;
    }
  }

  if (targetIdx !== dragState.currentIdx) {
    const [movedPage] = pages.splice(dragState.currentIdx, 1);
    pages.splice(targetIdx, 0, movedPage);
    const slotEl = dragState.slotEl;
    const reference = targetIdx > dragState.currentIdx ? thumbs[targetIdx].nextSibling : thumbs[targetIdx];
    stripEl.insertBefore(slotEl, reference);
    dragState.currentIdx = targetIdx;
    index = targetIdx;

    Array.from(stripEl.querySelectorAll('.cam-thumb')).forEach((el, pos) => {
      const num = el.querySelector('.cam-thumb-num');
      if (num) num.textContent = String(pos + 1);
      el.setAttribute('aria-pressed', String(studioMode !== 'live' && pos === index));
    });
    const ghostNum = dragState.ghost.querySelector('.cam-thumb-num');
    if (ghostNum) ghostNum.textContent = String(targetIdx + 1);
    if (!$('#studioPageBar').hidden) {
      $('#studioPageLabel').textContent = (index + 1) + ' / ' + pages.length;
    }
  }
}

window.addEventListener('pointermove', event => {
  if (!dragState || event.pointerId !== dragState.pointerId) return;
  dragState.lastX = event.clientX;
  dragState.lastY = event.clientY;
  if (!dragState.active) {
    const dx = event.clientX - dragState.startX;
    const dy = event.clientY - dragState.startY;
    const dist = Math.hypot(dx, dy);
    if (dragState.waitForHold) {
      if (dist > 10) {
        cleanupDrag();
      }
      return;
    }
    if (dist > 6) {
      beginThumbDrag(event);
    } else {
      return;
    }
  }
  event.preventDefault();
  updateThumbDrag(event.clientX, event.clientY);
});

stripEl.addEventListener('touchmove', event => {
  if (dragState?.active) event.preventDefault();
}, { passive: false });

function endThumbDrag(event) {
  if (!dragState || event.pointerId !== dragState.pointerId) return;
  const wasActive = dragState.active;
  cleanupDrag();
  if (wasActive) {
    suppressNextClick = true;
    setTimeout(() => { suppressNextClick = false; }, 120);
    renderStudio();
  }
}

window.addEventListener('pointerup', endThumbDrag);
window.addEventListener('pointercancel', endThumbDrag);

function syncStripScrollMode() {
  if (stripEl.hidden) return;
  stripEl.classList.toggle('no-scroll', stripEl.scrollWidth <= stripEl.clientWidth + 4);
}
new ResizeObserver(syncStripScrollMode).observe(stripEl);

function setHint(text = '') {
  const hint = $('#camHint');
  hint.textContent = text;
  hint.hidden = !text;
}

function renderStudio() {
  cleanupDrag();
  const count = pages.length;
  const bytes = totalBytes();
  const isLive = studioMode === 'live';
  const full = count >= MAX_PAGES || bytes >= MAX_BYTES - 100_000;
  if (count > 0) index = Math.max(0, Math.min(index, count - 1));
  const current = pages[index];

  studio.dataset.mode = studioMode;
  $('#camTitle').textContent = isLive ? 'Camera' : (redoAlbumId !== null ? 'Redo album' : 'New album');
  $('#camCounter').textContent = count > 0
    ? count + ' of ' + MAX_PAGES + ' · ' + formatBytes(bytes)
    : '0 of ' + MAX_PAGES;

  syncSkipIndicators();

  /* Top bar buttons */
  $('#camFlip').hidden = !isLive;
  $('#camFlip').disabled = busy || capturing || !camera.isActive();

  /* Stage */
  video.hidden = !isLive;
  previewImg.hidden = isLive || !current;
  emptyPrompt.hidden = isLive || Boolean(current);
  const currentSrc = getDisplayUrl(current);
  if (!isLive && current && previewImg.src !== currentSrc) {
    previewImg.src = currentSrc;
  }

  /* Selected-page toolbar (review mode only) */
  const pageBar = $('#studioPageBar');
  pageBar.hidden = isLive || count === 0;
  if (!pageBar.hidden) {
    $('#studioPageLabel').textContent = (index + 1) + ' / ' + count;
    $('#studioDragHint').hidden = count < 2;
    $('#camEdit').disabled = busy;
    $('#camRotate').disabled = busy;
    $('#camRemove').disabled = busy;
  }

  /* Draggable Filmstrip */
  stripEl.hidden = count === 0 && isLive;
  stripEl.replaceChildren();
  pages.forEach((page, i) => {
    const thumb = document.createElement('button');
    thumb.type = 'button';
    thumb.className = 'cam-thumb';
    thumb.setAttribute('aria-pressed', String(!isLive && i === index));
    thumb.setAttribute('aria-label', 'Page ' + (i + 1) + ' of ' + count + (count > 1 ? ', drag to reorder' : ''));
    const img = new Image(50, 64);
    img.src = getDisplayUrl(page);
    img.alt = '';
    img.draggable = false;
    const num = document.createElement('span');
    num.className = 'cam-thumb-num';
    num.textContent = String(i + 1);
    thumb.append(img, num);

    const state = pageBadgeText(page);
    if (state) {
      const badge = document.createElement('span');
      badge.className = 'cam-thumb-state';
      badge.textContent = state;
      thumb.append(badge);
    }

    thumb.onpointerdown = event => {
      if (busy || pages.length < 2) return;
      if (event.pointerType === 'mouse' && event.button !== 0) return;
      const canScroll = stripEl.scrollWidth > stripEl.clientWidth + 4;
      const waitForHold = event.pointerType === 'touch' && canScroll;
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
        timer: null,
        ghost: null
      };
      if (waitForHold) {
        dragState.timer = setTimeout(() => beginThumbDrag(event), 180);
      }
    };

    thumb.onclick = () => {
      if (busy || suppressNextClick) return;
      if (studioMode === 'live') {
        camera.stop(video);
        studioMode = 'review';
        index = i;
        renderStudio();
        return;
      }
      if (i === index) {
        openEditorAt(i);
      } else {
        index = i;
        renderStudio();
      }
    };
    thumb.onkeydown = event => {
      if (!['ArrowLeft', 'ArrowRight'].includes(event.key)) return;
      const to = i + (event.key === 'ArrowLeft' ? -1 : 1);
      if (!pages[to]) return;
      event.preventDefault();
      if (event.altKey) move(to);
      else {
        index = to;
        renderStudio();
      }
      stripEl.querySelectorAll('.cam-thumb')[to]?.focus();
    };
    stripEl.append(thumb);
  });

  if (!isLive && count < MAX_PAGES) {
    const addMore = document.createElement('button');
    addMore.type = 'button';
    addMore.id = 'camAddFiles';
    addMore.className = 'cam-thumb-add';
    addMore.disabled = busy || full;
    addMore.setAttribute('aria-label', 'Add files from device');
    addMore.title = 'Add files from device';
    addMore.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 5v14M5 12h14"/></svg>';
    addMore.onclick = () => $('#files').click();
    stripEl.append(addMore);
  }
  syncStripScrollMode();
  requestAnimationFrame(syncStripScrollMode);

  /* Caption field (review mode with >= 1 photo) */
  captionRow.hidden = isLive || count === 0;

  /* Hint / Status line (only shown when informative, keeping review mode spacious) */
  if (!busy) {
    if (full) setHint('Maximum 20 pages reached. Post your album when ready.');
    else if (isLive) setHint(count > 0 ? 'Tap shutter for next page, tap a thumbnail to edit, or Post.' : 'Tap the shutter for each page in your document.');
    else if (pages.some(page => page.aiJob && !page.cropChosen)) setHint('Finding AI edges… Send now to use the current crops.');
    else if (current?.aiFailed && !current.cropChosen) setHint('AI edges unavailable. Keeping the local result.');
    else setHint('');
  }

  /* Bottom action bar */
  const undoBtn = $('#camUndo');
  const shutterBtn = $('#camShutter');
  const shootMoreBtn = $('#camShootMore');
  const generateBtn = $('#generate');

  undoBtn.hidden = !isLive;
  shutterBtn.hidden = !isLive;
  shootMoreBtn.hidden = isLive;

  undoBtn.disabled = busy || capturing || count === 0;
  shutterBtn.disabled = busy || capturing || full || !camera.isActive();

  shootMoreBtn.disabled = busy || full;
  const shootLabel = full
    ? 'Album full'
    : count === 0 ? 'Take photo' : 'Shoot photo #' + (count + 1);
  shootMoreBtn.setAttribute('aria-label', shootLabel);
  shootMoreBtn.title = shootLabel;

  generateBtn.disabled = busy || capturing || count === 0;
  $('#generateLabel').textContent = count > 1 ? 'Send (' + count + ')' : 'Send';
}

function openEditorAt(pos) {
  if (!pages.length) return;
  index = Math.max(0, Math.min(pos, pages.length - 1));
  if (!editor.open) editor.showModal();
  syncEditorPage();
  $('#summary').focus();
}

function pushHistoryGuard() {
  if (hasHistoryGuard) return;
  try {
    history.pushState({ paperoniStudio: true }, '');
    hasHistoryGuard = true;
  } catch {
    // Ignore history restrictions in sandboxed environments.
  }
}

function popHistoryGuard() {
  if (!hasHistoryGuard) return;
  hasHistoryGuard = false;
  ignoreNextPop = true;
  history.back();
}

function openDiscardConfirm() {
  const count = pages.length;
  $('#discardMessage').textContent = 'You have ' + count + (count === 1 ? ' photo' : ' photos') +
    ' in this draft. Leaving now will discard ' + (count === 1 ? 'it.' : 'them.');
  if (!discardDialog.open) discardDialog.showModal();
  $('#keepEditing').focus();
}

function openStudio(mode = 'review', trigger = null) {
  if (trigger) lastTrigger = trigger;
  studioMode = mode;
  const wasOpen = studio.open;
  if (!wasOpen) {
    studio.showModal();
    pushHistoryGuard();
  }
  renderStudio();
  if (!wasOpen) $('#camTitle').focus();
}

function closeStudioAndClear(popHistory = true) {
  if (busy) return;
  camera.stop(video);
  showError();
  pages.splice(0).forEach(revokePageUrls);
  index = 0;
  redoAlbumId = null;
  captionInput.value = '';
  studioMode = 'review';
  if (discardDialog.open) discardDialog.close();
  if (editor.open) editor.close();
  if (studio.open) studio.close();
  if (popHistory) popHistoryGuard();
  if (lastTrigger && document.contains(lastTrigger)) {
    lastTrigger.focus();
  }
  lastTrigger = null;
}

function requestCloseStudio() {
  if (busy) return;
  if (pages.length > 0) {
    openDiscardConfirm();
    return;
  }
  closeStudioAndClear(true);
}

function move(to) {
  if (!pages[to]) return;
  pages.splice(to, 0, pages.splice(index, 1)[0]);
  index = to;
  renderStudio();
  syncEditorPage();
}

async function renderRotatedPreview(originalUrl, degrees) {
  if (!degrees) return null;
  const img = new Image();
  img.src = originalUrl;
  await img.decode();
  const maxSide = 1600;
  const scale = Math.min(1, maxSide / Math.max(img.naturalWidth, img.naturalHeight));
  const w = Math.max(1, Math.round(img.naturalWidth * scale));
  const h = Math.max(1, Math.round(img.naturalHeight * scale));
  const swap = degrees === 90 || degrees === 270;
  const canvas = document.createElement('canvas');
  canvas.width = swap ? h : w;
  canvas.height = swap ? w : h;
  const ctx = canvas.getContext('2d');
  ctx.translate(canvas.width / 2, canvas.height / 2);
  ctx.rotate((degrees * Math.PI) / 180);
  ctx.drawImage(img, -w / 2, -h / 2, w, h);
  const blob = await new Promise(resolve => canvas.toBlob(resolve, 'image/jpeg', 0.9));
  return blob ? URL.createObjectURL(blob) : null;
}

async function rotateCurrentPage() {
  const page = pages[index];
  if (!page || busy) return;
  $('#rotate').disabled = $('#camRotate').disabled = true;
  try {
    page.rotation = ((page.rotation || 0) + 90) % 360;
    rotatePageCorners(page);
    if (page.previewUrl) {
      URL.revokeObjectURL(page.previewUrl);
      page.previewUrl = null;
    }
    if (page.rotation === 0) {
      page.url = page.originalUrl;
    } else {
      const rotatedUrl = await renderRotatedPreview(page.originalUrl, page.rotation);
      if (rotatedUrl) {
        page.previewUrl = rotatedUrl;
        page.url = rotatedUrl;
      }
    }
    renderStudio();
    refreshCropPreview(page);
    syncEditorPage();
  } finally {
    $('#rotate').disabled = $('#camRotate').disabled = false;
  }
}

async function add(files, openReview = true) {
  if (!files.length || busy) return [];
  showError();
  const incomingBytes = files.reduce((sum, f) => sum + f.size, 0);
  if (pages.length + files.length > MAX_PAGES || totalBytes() + incomingBytes > MAX_BYTES) {
    showError('Choose fewer photos. The limit is 20 pages and 30 MB per album.');
    return [];
  }
  lock(true);
  setHint('Reading photos...');
  const added = [];
  try {
    for (const file of files) {
      if (!['image/jpeg', 'image/png'].includes(file.type)) throw new Error();
      const url = URL.createObjectURL(file);
      added.push({ file, url, originalUrl: url, previewUrl: null, rotation: 0 });
      const image = new Image();
      image.src = url;
      await image.decode();
    }
    pages.push(...added);
    queueAi(added);
    index = pages.length - 1;
    if (openReview) {
      camera.stop(video);
      openStudio('review');
    } else {
      renderStudio();
    }
    stripEl.scrollLeft = stripEl.scrollWidth;
    return added;
  } catch {
    added.forEach(revokePageUrls);
    showError('Could not open these photos. Choose JPEG or PNG files.');
    return [];
  } finally {
    lock(false);
  }
}

async function launchCamera(trigger = null) {
  if (busy) return;
  if (trigger) lastTrigger = trigger;
  showError();
  if (pages.length >= MAX_PAGES) {
    showError('Album limit reached (20 pages).');
    return;
  }
  if (camera.hasLiveCamera()) {
    openStudio('live', trigger);
    setHint('Starting camera...');
    const started = await camera.start(video);
    if (started) {
      renderStudio();
      return;
    }
    if (!pages.length && studio.open) {
      closeStudioAndClear(true);
    } else {
      studioMode = 'review';
      if (pages.length) renderStudio();
    }
  }
  $('#camera').click();
}

async function snapLivePhoto() {
  if (busy || capturing || !camera.isActive()) return;
  if (pages.length >= MAX_PAGES) {
    showError('Album limit reached (20 pages).');
    renderStudio();
    return;
  }
  capturing = true;
  showError();
  renderStudio();
  try {
    const file = await camera.capture(video);
    if (!file) throw new Error();
    if (totalBytes() + file.size > MAX_BYTES) {
      showError('Adding this photo would exceed the 30 MB album limit.');
      return;
    }
    const url = URL.createObjectURL(file);
    pages.push({ file, url, originalUrl: url, previewUrl: null, rotation: 0 });
    queueAi([pages.at(-1)]);
    index = pages.length - 1;
    triggerFlash();
  } catch {
    showError('Could not capture photo. Try again.');
  } finally {
    capturing = false;
    renderStudio();
    stripEl.scrollLeft = stripEl.scrollWidth;
  }
}

function removePageAt(pos) {
  if (busy || !pages[pos]) return;
  showError();
  const [removed] = pages.splice(pos, 1);
  revokePageUrls(removed);
  index = Math.max(0, Math.min(pos, pages.length - 1));
  if (!pages.length && editor.open) {
    editor.close();
  }
  renderStudio();
  syncEditorPage();
}

function upload(url, body) {
  return new Promise((resolve, reject) => {
    const request = new XMLHttpRequest();
    request.open('POST', url);
    request.setRequestHeader('X-Paperoni', '1');
    request.responseType = 'json';
    request.upload.onprogress = event => {
      if (event.lengthComputable) {
        const pct = Math.round(100 * event.loaded / event.total);
        progressBar.value = pct;
        setHint('Uploading ' + pct + '%...');
      }
    };
    request.onerror = reject;
    request.onload = () => request.status === 202 ? resolve(request.response?.id ?? redoAlbumId) : reject();
    request.send(body);
  });
}

export function setupUpload(onUploaded) {
  async function openRedo(album, trigger = null) {
    if (busy || !album || !album.hasImages) return;
    if (studio.open) closeStudioAndClear(true);
    lastTrigger = trigger || document.activeElement;
    redoAlbumId = album.id;
    captionInput.value = album.caption || '';
    showError();
    openStudio('review', trigger);
    lock(true);
    setHint('Loading album photos...');
    const loaded = [];
    try {
      const total = Math.max(1, album.photoCount || album.pages || 1);
      for (let n = 1; n <= total; n++) {
        const res = await fetch('/albums/' + album.id + '/photos/' + n);
        if (!res.ok) throw new Error();
        const blob = await res.blob();
        const type = blob.type === 'image/png' ? 'image/png' : 'image/jpeg';
        const ext = type === 'image/png' ? 'png' : 'jpg';
        const file = new File([blob], 'photo-' + n + '.' + ext, { type });
        const url = URL.createObjectURL(file);
        const img = new Image();
        img.src = url;
        await img.decode();
        loaded.push({ file, url, originalUrl: url, previewUrl: null, croppedUrl: null, rotation: 0 });
      }
      pages.push(...loaded);
      queueAi(loaded);
      index = 0;
      renderStudio();
    } catch {
      loaded.forEach(revokePageUrls);
      showError('Could not load original photos for this album.');
    } finally {
      lock(false);
    }
  }

  async function submitAlbum() {
    if (!pages.length || busy || capturing) return;
    camera.stop(video);
    pages.forEach(stopAi);
    const body = new FormData();
    const caption = captionInput.value.trim();
    if (caption) body.append('caption', caption);
    if (skipCropInput.checked) body.append('skipCrop', 'on');
    pages.forEach((page, i) => {
      body.append('files', page.file, page.file.type === 'image/png' ? 'page.png' : 'page.jpg');
      if (page.rotation) body.append('rotate' + i, String(page.rotation));
      if (page.full) body.append('full' + i, 'true');
      else if (page.corners) body.append('corners' + i, JSON.stringify(page.corners));
    });

    const targetUrl = redoAlbumId !== null ? '/albums/' + redoAlbumId + '/redo' : '/albums';
    showError();
    lock(true);
    progressBar.value = 0;
    progressBar.hidden = false;
    setHint('Uploading...');
    let id;
    try {
      id = await upload(targetUrl, body);
    } catch {
      showError('Upload failed. Your pages are still here. Check your connection and try again.');
      return;
    } finally {
      progressBar.hidden = true;
      lock(false);
    }

    pages.splice(0).forEach(revokePageUrls);
    index = 0;
    redoAlbumId = null;
    captionInput.value = '';
    skipCropInput.checked = false;
    autoAi.disabled = false;
    syncSkipIndicators();
    studioMode = 'review';
    if (discardDialog.open) discardDialog.close();
    if (editor.open) editor.close();
    if (studio.open) studio.close();
    popHistoryGuard();
    if (lastTrigger && document.contains(lastTrigger)) lastTrigger.focus();
    lastTrigger = null;
    await onUploaded(id);
  }

  editor.onclose = () => {
    const activePage = pages[index];
    showPage(null);
    if (activePage) refreshCropPreview(activePage);
    if (studio.open) renderStudio();
  };

  /* Chat view footer launchers */
  $('#take').onclick = event => launchCamera(event.currentTarget);
  $('#add').onclick = event => {
    lastTrigger = event.currentTarget;
    $('#files').click();
  };

  /* Studio modal controls */
  $('#camFlip').onclick = async () => {
    if (busy || capturing) return;
    await camera.flip(video);
    renderStudio();
  };
  $('#camSettings').onclick = () => settingsDialog.showModal();
  $('#studioSkipBadge').onclick = () => settingsDialog.showModal();
  $('#camClose').onclick = requestCloseStudio;
  $('#keepEditing').onclick = () => discardDialog.close();
  $('#confirmDiscard').onclick = () => closeStudioAndClear(true);
  discardDialog.addEventListener('click', event => {
    if (event.target === discardDialog) discardDialog.close();
  });
  $('#camEdit').onclick = () => openEditorAt(index);
  $('#camRotate').onclick = rotateCurrentPage;
  $('#camRemove').onclick = () => removePageAt(index);
  $('#camUndo').onclick = () => removePageAt(pages.length - 1);
  $('#camShutter').onclick = snapLivePhoto;
  $('#camShootMore').onclick = () => launchCamera();
  $('#generate').onclick = submitAlbum;

  studio.addEventListener('cancel', event => {
    event.preventDefault();
    requestCloseStudio();
  });

  /* Guard mobile/browser Back navigation and accidental page unload when draft has photos */
  window.addEventListener('popstate', () => {
    if (ignoreNextPop) {
      ignoreNextPop = false;
      return;
    }
    if (!studio.open) {
      hasHistoryGuard = false;
      return;
    }
    hasHistoryGuard = false;
    if (discardDialog.open) {
      discardDialog.close();
      pushHistoryGuard();
      return;
    }
    if (editor.open) {
      editor.close();
      pushHistoryGuard();
      return;
    }
    if (settingsDialog.open) {
      settingsDialog.close();
      pushHistoryGuard();
      return;
    }
    if (busy) {
      pushHistoryGuard();
      return;
    }
    if (pages.length > 0) {
      pushHistoryGuard();
      openDiscardConfirm();
      return;
    }
    closeStudioAndClear(false);
  });

  window.addEventListener('beforeunload', event => {
    if (studio.open && pages.length > 0 && !busy) {
      event.preventDefault();
      event.returnValue = '';
    }
  });
  studio.addEventListener('keydown', event => {
    if (studioMode !== 'live' || !studio.open || editor.open || settingsDialog.open) return;
    if (event.code === 'Space' && !['BUTTON', 'INPUT'].includes(document.activeElement?.tagName)) {
      event.preventDefault();
      snapLivePhoto();
    }
  });

  captionInput.onkeydown = event => {
    if (event.key === 'Enter' && !event.isComposing) {
      event.preventDefault();
      event.currentTarget.blur();
    }
  };

  $('#files').onchange = async () => {
    const files = Array.from($('#files').files);
    $('#files').value = '';
    if (files.length) await add(files, true);
  };
  $('#camera').onchange = async () => {
    const files = Array.from($('#camera').files);
    $('#camera').value = '';
    if (files.length) await add(files, true);
  };

  /* Drag and drop anywhere on the page opens the Studio directly */
  document.addEventListener('dragenter', event => {
    if (!event.dataTransfer?.types.includes('Files')) return;
    dragDepth++;
    dropHint.hidden = false;
  });
  document.addEventListener('dragover', event => {
    if (!event.dataTransfer?.types.includes('Files')) return;
    event.preventDefault();
    dropHint.hidden = false;
  });
  document.addEventListener('dragleave', event => {
    if (!event.dataTransfer?.types.includes('Files')) return;
    dragDepth = Math.max(0, dragDepth - 1);
    if (dragDepth === 0) dropHint.hidden = true;
  });
  document.addEventListener('drop', event => {
    dragDepth = 0;
    dropHint.hidden = true;
    if (!event.dataTransfer?.files.length) return;
    event.preventDefault();
    add(Array.from(event.dataTransfer.files), true);
  });

  /* Crop & Rotate Editor controls */
  $('#prevPage').onclick = () => {
    if (index > 0) {
      index--;
      renderStudio();
      syncEditorPage();
    }
  };
  $('#nextPage').onclick = () => {
    if (index < pages.length - 1) {
      index++;
      renderStudio();
      syncEditorPage();
    }
  };
  $('#rotate').onclick = rotateCurrentPage;

  skipCropInput.onchange = () => {
    syncSkipIndicators();
    syncAutomaticCrops();
  };

  setupAutomaticCrops();
  syncSkipIndicators();
  return { openRedo };
}
