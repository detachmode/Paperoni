import { setupUpload } from './upload.js';
import { t, getLanguage, applyTranslations, initLanguageSelector, onLanguageChange, translateStatus, translateStepState } from './i18n.js';

const $ = selector => document.querySelector(selector);
const thread = $('#thread');
const viewer = $('#album');
const latest = $('#latest');
const pdfPages = $('#document');
const pdfZoomControls = $('#pdfZoomControls');
const zoomOutBtn = $('#zoomOut');
const zoomResetBtn = $('#zoomReset');
const zoomInBtn = $('#zoomIn');
const article = $('article');
const logsPane = $('#logsPane');
const searchBar = $('#searchBar');
const searchInput = $('#searchInput');
const searchToggle = $('#searchToggle');
const clearSearch = $('#clearSearch');
const filterSummary = $('#filterSummary');
const themeToggle = $('#themeToggle');
const headerMeta = $('#headerMeta');
const detailEmpty = $('#detailEmpty');
const desktopSplit = window.matchMedia('(min-width: 960px)');

let dateFmt;
let monthFmt;
let timeFmt;

function refreshDateFormatters() {
  const locale = getLanguage();
  dateFmt = new Intl.DateTimeFormat(locale, { month: 'short', day: 'numeric', year: 'numeric' });
  monthFmt = new Intl.DateTimeFormat(locale, { month: 'long', year: 'numeric' });
  timeFmt = new Intl.DateTimeFormat(locale, { hour: '2-digit', minute: '2-digit' });
}
refreshDateFormatters();
initLanguageSelector();

let albums;
let selected = null;
let format = 'pdf';
let selectedPhotoIndex = 1;
let previewKey;
let copyPayload = '';
let revision = 0;
let searchQuery = '';
let markdownMatches = null;
let searchTimer = null;
let searchSeq = 0;
let lastTrigger = null;
let switchingLayout = false;
let pdfjsPromise = null;
let activePdfTask = null;
let pdfZoom = 1;
const MIN_PDF_ZOOM = 0.5;
const MAX_PDF_ZOOM = 3.5;

function setPdfZoom(next, anchorX = null, anchorY = null) {
  const clamped = Math.max(MIN_PDF_ZOOM, Math.min(MAX_PDF_ZOOM, next));
  const snapped = Math.abs(clamped - 1) < 0.02 ? 1 : clamped;
  const prevW = pdfPages.scrollWidth;
  const prevH = pdfPages.scrollHeight;
  const ax = anchorX ?? pdfPages.clientWidth / 2;
  const ay = anchorY ?? pdfPages.clientHeight / 2;
  const ratioX = prevW > 0 ? (pdfPages.scrollLeft + ax) / prevW : 0.5;
  const ratioY = prevH > 0 ? (pdfPages.scrollTop + ay) / prevH : 0;

  pdfZoom = snapped;
  if (pdfZoom === 1) {
    delete pdfPages.dataset.zoomed;
    pdfPages.style.removeProperty('--pdf-sheet-w');
  } else {
    const baseW = Math.max(240, Math.min(pdfPages.clientWidth - 24, 820));
    pdfPages.dataset.zoomed = 'true';
    pdfPages.style.setProperty('--pdf-sheet-w', Math.round(baseW * pdfZoom) + 'px');
  }

  zoomResetBtn.textContent = Math.round(pdfZoom * 100) + '%';
  zoomOutBtn.disabled = pdfZoom <= MIN_PDF_ZOOM + 0.01;
  zoomInBtn.disabled = pdfZoom >= MAX_PDF_ZOOM - 0.01;

  if (prevW > 0 && prevH > 0) {
    pdfPages.scrollLeft = Math.max(0, ratioX * pdfPages.scrollWidth - ax);
    pdfPages.scrollTop = Math.max(0, ratioY * pdfPages.scrollHeight - ay);
  }
}

zoomOutBtn.onclick = () => setPdfZoom(Math.round((pdfZoom - 0.25) * 100) / 100);
zoomInBtn.onclick = () => setPdfZoom(Math.round((pdfZoom + 0.25) * 100) / 100);
zoomResetBtn.onclick = () => setPdfZoom(1);

/* Desktop trackpad pinch & Ctrl/Cmd+wheel zoom inside PDF pane without zooming the whole app */
pdfPages.addEventListener('wheel', event => {
  if (!event.ctrlKey && !event.metaKey) return;
  event.preventDefault();
  const rect = pdfPages.getBoundingClientRect();
  const factor = Math.exp(-event.deltaY * 0.008);
  setPdfZoom(pdfZoom * factor, event.clientX - rect.left, event.clientY - rect.top);
}, { passive: false });

/* Mobile 2-finger pinch zoom inside PDF pane (keeps 1-finger 2-axis panning free) */
let pinchState = null;
pdfPages.addEventListener('touchstart', event => {
  if (event.touches.length === 2) {
    const [a, b] = event.touches;
    pinchState = {
      dist: Math.hypot(b.clientX - a.clientX, b.clientY - a.clientY) || 1,
      zoom: pdfZoom
    };
  }
}, { passive: true });

pdfPages.addEventListener('touchmove', event => {
  if (event.touches.length !== 2 || !pinchState) return;
  event.preventDefault();
  const [a, b] = event.touches;
  const dist = Math.hypot(b.clientX - a.clientX, b.clientY - a.clientY);
  const rect = pdfPages.getBoundingClientRect();
  const midX = (a.clientX + b.clientX) / 2 - rect.left;
  const midY = (a.clientY + b.clientY) / 2 - rect.top;
  setPdfZoom(pinchState.zoom * (dist / pinchState.dist), midX, midY);
}, { passive: false });

const endPinch = event => {
  if (event.touches.length < 2) pinchState = null;
};
pdfPages.addEventListener('touchend', endPinch, { passive: true });
pdfPages.addEventListener('touchcancel', endPinch, { passive: true });

/* Double-click a sheet to toggle 100% <-> 200% anchored at pointer */
pdfPages.addEventListener('dblclick', event => {
  if (!event.target.closest('.pdf-sheet')) return;
  const rect = pdfPages.getBoundingClientRect();
  setPdfZoom(pdfZoom > 1.1 ? 1 : 2, event.clientX - rect.left, event.clientY - rect.top);
});

function loadPdfJs() {
  if (!pdfjsPromise) {
    pdfjsPromise = import('/pdf.min.mjs').then(lib => {
      lib.GlobalWorkerOptions.workerSrc = '/pdf.worker.min.mjs';
      return lib;
    });
  }
  return pdfjsPromise;
}

function cancelActivePdf() {
  if (activePdfTask) {
    const task = activePdfTask;
    activePdfTask = null;
    task.destroy().catch(() => {});
  }
}

function formatBytes(bytes) {
  if (!bytes || bytes < 0) return '';
  if (bytes < 1024) return bytes + ' B';
  if (bytes < 1024 * 1024) return Math.round(bytes / 1024) + ' KB';
  return (bytes / (1024 * 1024)).toFixed(1) + ' MB';
}

function formatDuration(seconds) {
  if (seconds === null || seconds === undefined || Number.isNaN(seconds)) return '';
  if (seconds >= 60) {
    const mins = Math.floor(seconds / 60);
    const rem = Math.round(seconds % 60);
    return mins + 'm ' + rem + 's';
  }
  return seconds < 0.1 && seconds > 0 ? '<0.1s' : seconds.toFixed(1) + 's';
}

function monthLabel(isoDate) {
  return monthFmt.format(new Date(isoDate));
}

function dayLabel(isoDate) {
  const target = new Date(isoDate);
  const now = new Date();
  const startOfDay = d => new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();
  const diffDays = Math.round((startOfDay(now) - startOfDay(target)) / 86400000);
  if (diffDays === 0) return t('date.today');
  if (diffDays === 1) return t('date.yesterday');
  return dateFmt.format(target);
}

function title(album) {
  return album.name || (album.id > 0 ? t('card.telegramAlbum', { id: album.id }) : t('card.photoAlbum'));
}

function statusMessage(status) {
  const key = 'msg.' + status;
  const translated = t(key);
  return translated === key ? '' : translated;
}

/* Theme handling (Paper light / Darkroom dark) */
function activeTheme() {
  const explicit = document.documentElement.dataset.theme;
  if (explicit === 'light' || explicit === 'dark') return explicit;
  return matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
}

function syncThemeButton() {
  const dark = activeTheme() === 'dark';
  themeToggle.setAttribute('aria-pressed', String(dark));
  themeToggle.setAttribute('aria-label', dark ? t('topbar.switchToPaperAria') : t('topbar.switchToDarkroomAria'));
  themeToggle.title = dark ? t('topbar.switchToPaperTitle') : t('topbar.switchToDarkroomTitle');
}

themeToggle.onclick = () => {
  const next = activeTheme() === 'dark' ? 'light' : 'dark';
  document.documentElement.dataset.theme = next;
  try {
    localStorage.setItem('paperoni-theme', next);
  } catch {
    // Storage may be unavailable in private windows.
  }
  syncThemeButton();
};
matchMedia('(prefers-color-scheme: dark)').addEventListener('change', syncThemeButton);
syncThemeButton();

/* Backdrop click dismissal for Settings, Viewer (modal mode), and AI Chat dialogs */
for (const dialog of [$('#settings'), viewer, $('#aiChatModal')]) {
  dialog.addEventListener('click', event => {
    if (dialog === viewer && desktopSplit.matches) return;
    if (event.target === dialog) dialog.close();
  });
}

function showError(message = '') {
  $('#error').hidden = !message;
  $('#error').textContent = message;
}

function updateHeaderMeta(list) {
  if (!list) {
    headerMeta.textContent = '';
    return;
  }
  const active = list.filter(a => ['Queued', 'Processing'].includes(a.status)).length;
  const total = list.length;
  const countText = total === 1 ? t('header.docOne') : t('header.docMany', { count: total });
  headerMeta.textContent = active > 0
    ? countText + ' · ' + t('header.processing', { count: active })
    : total > 0 ? countText : t('header.scanner');
}

function matchesFilter(album) {
  if (!searchQuery) return true;
  if (markdownMatches && markdownMatches.has(String(album.id))) return true;
  const source = album.archived ? 'library' : album.id > 0 ? 'telegram' : 'web';
  const haystack = [
    title(album),
    album.caption || '',
    album.status || '',
    album.report?.message || '',
    dateFmt.format(new Date(album.date)),
    monthLabel(album.date),
    dayLabel(album.date),
    source
  ].join(' ').toLowerCase();
  const terms = searchQuery.split(/\s+/).filter(Boolean);
  return terms.every(term => haystack.includes(term));
}

function renderMiniSteps(listEl, steps) {
  listEl.replaceChildren();
  if (!steps || !steps.length) return;
  const doneCount = steps.filter(s => s.state === 'done').length;
  listEl.setAttribute('aria-label', t('card.stepsDone', { done: doneCount, total: steps.length }));
  for (const step of steps) {
    const dot = document.createElement('span');
    dot.className = 'mini-step';
    dot.dataset.state = step.state;
    dot.title = step.label + ': ' + translateStepState(step.state);
    listEl.append(dot);
  }
}

function post(album) {
  const section = $('#post').content.firstElementChild.cloneNode(true);
  applyTranslations(section);
  const find = selector => section.querySelector(selector);
  section.dataset.id = album.id;

  const isDone = album.status === 'Ready' && Boolean(album.version);
  const isBusy = ['Queued', 'Processing'].includes(album.status);
  const hasResult = Boolean(album.version);
  const card = find('.album-card');
  card.dataset.mode = isDone ? 'output' : 'input';
  card.dataset.status = album.status;

  const photoTotal = album.photoCount || album.pages || 0;
  const formattedTime = timeFmt.format(new Date(album.date));

  const heroBox = find('.card-hero');
  const usePdf = isDone && album.hasPdf;
  const heroSrc = usePdf
    ? '/albums/' + album.id + '/thumbnail?v=' + album.version
    : album.photoCount > 0 ? '/albums/' + album.id + '/photos/1?thumb=true' : '';

  if (heroSrc) {
    heroBox.hidden = false;
    const heroImg = find('.hero-img');
    heroImg.loading = 'lazy';
    if (usePdf) {
      heroImg.classList.add('pdf-thumbnail');
      heroImg.alt = t('card.firstPdfPage');
    }
    heroImg.src = heroSrc;
    heroImg.onerror = () => { heroBox.hidden = true; find('.fallback-time').hidden = false; };

    const heroTrigger = find('.hero-trigger');
    heroTrigger.setAttribute('aria-label', isDone
      ? t('card.openAlbum', { title: title(album) })
      : t('card.viewPhotos'));
    heroTrigger.onclick = event => openAlbum(
      album.id,
      isDone ? 'pdf' : (album.photoCount > 0 ? 'photos' : 'logs'),
      event.currentTarget,
      1
    );

    const timeEl = find('.hero-top time');
    timeEl.hidden = album.archived;
    timeEl.dateTime = album.date;
    timeEl.textContent = formattedTime;

    const stagePill = find('.stage-pill');
    if (!isDone) {
      stagePill.hidden = false;
      stagePill.textContent = translateStatus(album.report?.stage || album.status);
    } else {
      stagePill.hidden = true;
    }

    const moreBadge = find('.more-badge');
    const morePill = find('.more-pill');
    if (album.photoCount > 1) {
      const extra = album.photoCount - 1;
      moreBadge.hidden = false;
      morePill.textContent = '+' + extra;
      moreBadge.setAttribute('aria-label', t('card.viewAllPhotos', { count: album.photoCount }));
      moreBadge.title = t('card.photosUploaded', { count: album.photoCount });
      moreBadge.onclick = event => openAlbum(album.id, 'photos', event.currentTarget, 1);
    } else {
      moreBadge.hidden = true;
    }
  } else {
    heroBox.hidden = true;
    const fbTime = find('.fallback-time');
    fbTime.hidden = album.archived;
    fbTime.dateTime = album.date;
    fbTime.textContent = formattedTime;
  }

  /* Prominent Title + compact micro-status */
  const titleEl = find('.card-title');
  const photoCountText = photoTotal === 1 ? t('card.photoOne') : t('card.photoMany', { count: photoTotal });
  titleEl.textContent = isDone
    ? title(album)
    : (album.name || (photoCountText + (album.id > 0 ? ' · Telegram' : '')));

  const titleBtn = find('.title-btn');
  titleBtn.onclick = event => openAlbum(album.id, isDone ? 'pdf' : 'logs', event.currentTarget);

  const captionEl = find('.caption');
  captionEl.textContent = album.caption || '';
  captionEl.hidden = !album.caption;

  const microText = find('.micro-text');
  const miniSteps = find('.mini-steps');
  if (isDone) {
    const dur = album.report?.durationSeconds != null ? formatDuration(album.report.durationSeconds) : '';
    const size = formatBytes(album.pdfSize);
    microText.textContent = [
      dur,
      album.archived ? t('card.library') : '',
      size,
      album.id > 0 ? 'Telegram' : ''
    ].filter(Boolean).join(' · ');
    miniSteps.hidden = true;
  } else {
    microText.textContent = album.report?.message || statusMessage(album.status) || translateStatus(album.status);
    if (album.report?.steps?.length) {
      miniSteps.hidden = false;
      renderMiniSteps(miniSteps, album.report.steps);
    } else {
      miniSteps.hidden = true;
    }
  }

  /* Unified action bar */
  const pdfBtn = find('.pdf');
  const mdBtn = find('.md');
  const logsBtn = find('.logs');
  const retryBtn = find('.retry');

  pdfBtn.hidden = !hasResult || !album.hasPdf;
  mdBtn.hidden = !hasResult || !album.hasMarkdown;
  logsBtn.hidden = album.archived || hasResult;
  pdfBtn.onclick = event => openAlbum(album.id, 'pdf', event.currentTarget);
  mdBtn.onclick = event => openAlbum(album.id, 'md', event.currentTarget);
  logsBtn.onclick = event => openAlbum(album.id, 'logs', event.currentTarget);

  retryBtn.hidden = isBusy || album.archived;
  retryBtn.disabled = !album.hasImages || isBusy;
  const redoTip = t('card.redoTooltip');
  retryBtn.title = redoTip;
  retryBtn.setAttribute('aria-label', redoTip);
  retryBtn.onclick = event => uploader.openRedo(album, event.currentTarget);

  return section;
}

function createEmptyState(filtered) {
  const box = document.createElement('div');
  box.id = 'empty';
  box.className = 'state-card';
  if (filtered) {
    const heading = document.createElement('h2');
    heading.textContent = t('empty.filteredTitle');
    const note = document.createElement('p');
    note.textContent = t('empty.filteredNote');
    const resetBtn = document.createElement('button');
    resetBtn.type = 'button';
    resetBtn.className = 'secondary-btn';
    resetBtn.textContent = t('empty.clearFilter');
    resetBtn.onclick = resetFilters;
    box.append(heading, note, resetBtn);
  } else {
    const img = new Image(56, 56);
    img.src = '/icon.svg';
    img.alt = '';
    const heading = document.createElement('h2');
    heading.textContent = t('empty.title');
    const note = document.createElement('p');
    note.textContent = t('empty.note');
    box.append(img, heading, note);
  }
  return box;
}

function nearBottom() {
  return thread.scrollHeight - thread.clientHeight - thread.scrollTop < 40;
}

function scrollToLatest() {
  thread.scrollTop = thread.scrollHeight;
  latest.hidden = true;
}

latest.onclick = scrollToLatest;
let threadHeight = thread.clientHeight;
thread.onscroll = () => {
  if (thread.clientHeight === threadHeight) latest.hidden = nearBottom();
};
new ResizeObserver(() => {
  threadHeight = thread.clientHeight;
  if (latest.hidden) scrollToLatest();
  else latest.hidden = nearBottom();
}).observe(thread);

function drawThread(next, forceRebuild = false) {
  const follow = !albums || nearBottom();
  const top = thread.getBoundingClientRect().top;
  const anchor = !follow && Array.from(thread.querySelectorAll('section'))
    .find(node => node.getBoundingClientRect().bottom > top);
  const offset = anchor && anchor.getBoundingClientRect().top;
  const existing = new Map(Array.from(thread.children, node => [node.dataset.id, node]));
  const previous = new Map(albums?.map(album => [album.id, album]));

  const isFiltered = Boolean(searchQuery);
  const visible = isFiltered ? next.filter(matchesFilter) : next;
  filterSummary.hidden = !isFiltered;
  filterSummary.textContent = isFiltered
    ? t('filter.summary', { visible: visible.length, total: next.length })
    : '';

  const nodes = [];
  let currentMonth;
  for (const album of [...visible].reverse()) {
    const label = monthLabel(album.date);
    if (currentMonth !== label) {
      currentMonth = label;
      const key = 'month:' + label;
      const divider = existing.get(key) || document.createElement('div');
      divider.className = 'day';
      divider.dataset.id = key;
      divider.textContent = label;
      nodes.push(divider);
    }
    const same = !forceRebuild && JSON.stringify(previous.get(album.id)) === JSON.stringify(album);
    const reused = same && existing.get(String(album.id));
    nodes.push(reused || post(album));
  }

  if (!visible.length) {
    nodes.push(createEmptyState(isFiltered && next.length > 0));
  }

  const keep = new Set(nodes);
  for (const node of existing.values()) {
    if (!keep.has(node)) node.remove();
  }
  nodes.forEach((node, i) => {
    if (thread.children[i] !== node) thread.insertBefore(node, thread.children[i] || null);
  });

  albums = next;
  updateHeaderMeta(next);
  syncSelectedCard();

  if (follow) scrollToLatest();
  else if (anchor) {
    const replacement = thread.querySelector('section[data-id="' + anchor.dataset.id + '"]');
    if (replacement) thread.scrollTop += replacement.getBoundingClientRect().top - offset;
  }
}

/* Search (titles, metadata, and Markdown note text) */
function applyFilters() {
  searchQuery = searchInput.value.trim().toLowerCase();
  clearSearch.hidden = !searchInput.value;
  clearTimeout(searchTimer);
  const seq = ++searchSeq;

  if (!searchQuery) {
    markdownMatches = null;
    if (albums) drawThread(albums, true);
    return;
  }

  markdownMatches = null;
  if (albums) drawThread(albums, true);

  const query = searchQuery;
  searchTimer = setTimeout(async () => {
    try {
      const response = await fetch('/albums/search?q=' + encodeURIComponent(query));
      if (!response.ok || seq !== searchSeq) return;
      const ids = await response.json();
      if (seq !== searchSeq) return;
      markdownMatches = new Set(ids.map(String));
      if (albums) drawThread(albums, true);
    } catch {
      /* Keep local metadata matches if search endpoint is unreachable */
    }
  }, 150);
}

function resetFilters() {
  searchInput.value = '';
  applyFilters();
  searchInput.focus();
}

searchToggle.onclick = () => {
  const open = searchBar.hidden;
  searchBar.hidden = !open;
  searchToggle.setAttribute('aria-expanded', String(open));
  if (open) {
    searchInput.focus();
  } else if (searchQuery) {
    resetFilters();
  }
};

searchInput.oninput = applyFilters;
searchInput.onkeydown = event => {
  if (event.key === 'Escape') {
    if (searchInput.value) {
      searchInput.value = '';
      applyFilters();
    } else if (!desktopSplit.matches) {
      searchBar.hidden = true;
      searchToggle.setAttribute('aria-expanded', 'false');
      searchToggle.focus();
    } else {
      searchInput.blur();
    }
  }
};
clearSearch.onclick = () => {
  searchInput.value = '';
  applyFilters();
  searchInput.focus();
};

/* Copy helper with HTTP LAN fallback (mounts inside active modal so top-layer inertness never blocks selection) */
function copyText(text) {
  if (navigator.clipboard && window.isSecureContext) {
    return navigator.clipboard.writeText(text);
  }
  const host = document.querySelector('dialog[open]') || document.body;
  const previous = document.activeElement;
  const area = document.createElement('textarea');
  area.value = text;
  area.setAttribute('readonly', '');
  area.style.position = 'fixed';
  area.style.top = '0';
  area.style.left = '0';
  area.style.opacity = '0';
  host.append(area);
  area.focus();
  area.select();
  area.setSelectionRange(0, text.length);
  const ok = document.execCommand('copy');
  area.remove();
  if (previous && document.contains(previous)) previous.focus();
  return ok ? Promise.resolve() : Promise.reject();
}

let copyTimer;
$('#copyBtn').onclick = async () => {
  if (!copyPayload) return;
  const btn = $('#copyBtn');
  try {
    await copyText(copyPayload);
    btn.classList.add('copied');
    btn.setAttribute('aria-label', t('viewer.copied'));
    btn.title = t('viewer.copied');
  } catch {
    btn.classList.remove('copied');
    btn.setAttribute('aria-label', t('viewer.copyFailed'));
    btn.title = t('viewer.copyFailed');
  }
  clearTimeout(copyTimer);
  copyTimer = setTimeout(() => {
    btn.classList.remove('copied');
    const label = format === 'logs' ? t('viewer.copyLogs') : t('viewer.copyMarkdown');
    btn.setAttribute('aria-label', label);
    btn.title = label;
  }, 1800);
};

function syncSelectedCard() {
  const activeKey = selected === null ? null : String(selected);
  for (const entry of thread.querySelectorAll('section[data-id]')) {
    const card = entry.querySelector('.album-card');
    if (card) card.classList.toggle('is-selected', entry.dataset.id === activeKey);
  }
}

/* Album Viewer, Photos, Logs & Retry (side panel on desktop, modal sheet on mobile) */
function scrollCardIntoView(id, block = 'nearest') {
  if (!desktopSplit.matches || id === null) return;
  requestAnimationFrame(() => {
    const entry = thread.querySelector('section[data-id="' + CSS.escape(String(id)) + '"]');
    if (entry) entry.scrollIntoView({ block, behavior: 'instant' });
  });
}

function openAlbum(id, mode, trigger = null, photoIndex = 1) {
  const wasClosed = !viewer.open;
  lastTrigger = trigger || document.activeElement;
  selected = id;
  format = mode;
  selectedPhotoIndex = photoIndex;
  previewKey = null;
  $('#skip').checked = false;
  showError();
  if (desktopSplit.matches && aiDialog?.open) aiDialog.close();
  render();
  if (!viewer.open) {
    if (desktopSplit.matches) viewer.show();
    else viewer.showModal();
  }
  detailEmpty.hidden = viewer.open;
  syncSelectedCard();
  if (desktopSplit.matches) scrollCardIntoView(id, wasClosed ? 'center' : 'nearest');
  $('#title').focus();
}

viewer.onclose = () => {
  if (switchingLayout) return;
  const closedId = selected;
  cancelActivePdf();
  setPdfZoom(1);
  selected = null;
  previewKey = null;
  copyPayload = '';
  pdfPages.replaceChildren();
  article.replaceChildren();
  logsPane.replaceChildren();
  detailEmpty.hidden = false;
  syncSelectedCard();
  if (desktopSplit.matches && closedId !== null) scrollCardIntoView(closedId, 'center');
  if (lastTrigger && document.contains(lastTrigger)) {
    lastTrigger.focus();
  }
  lastTrigger = null;
};

desktopSplit.addEventListener('change', () => {
  if (!viewer.open) return;
  switchingLayout = true;
  viewer.close();
  if (desktopSplit.matches) viewer.show();
  else viewer.showModal();
  switchingLayout = false;
  detailEmpty.hidden = viewer.open;
});

document.addEventListener('keydown', event => {
  if (event.key === 'Escape' && desktopSplit.matches && viewer.open && !document.querySelector('dialog:modal')) {
    if (document.activeElement !== searchInput) {
      viewer.close();
    }
    return;
  }
  if (!viewer.open || pdfPages.hidden) return;
  const tag = document.activeElement?.tagName;
  if (tag === 'INPUT' || tag === 'TEXTAREA') return;
  if (event.key === '+' || event.key === '=') {
    event.preventDefault();
    setPdfZoom(Math.round((pdfZoom + 0.25) * 100) / 100);
  } else if (event.key === '-') {
    event.preventDefault();
    setPdfZoom(Math.round((pdfZoom - 0.25) * 100) / 100);
  } else if (event.key === '0') {
    event.preventDefault();
    setPdfZoom(1);
  }
});

function render() {
  if (selected === null || !albums) return;
  const album = albums.find(item => item.id === selected);
  if (!album) {
    viewer.close();
    return;
  }
  const retrying = format === 'retry';
  const hasResult = Boolean(album.version);
  if (!retrying && (format === 'pdf' || format === 'md') && !hasResult) {
    format = 'logs';
  }

  viewer.classList.toggle('retrying', retrying);
  $('#retryOptions').hidden = !retrying;
  $('#title').textContent = title(album);
  const size = formatBytes(album.pdfSize);
  $('#details').textContent = [
    album.id > 0 ? 'Telegram' : t('card.webUpload'),
    dateFmt.format(new Date(album.date)),
    album.pages === 1 ? t('card.pageOne') : t('card.pageMany', { count: album.pages }),
    size
  ].filter(Boolean).join(' · ');

  const busy = ['Queued', 'Processing'].includes(album.status);
  const canRedo = album.hasImages && !busy;
  $('#redo').disabled = $('#skip').disabled = !canRedo;

  if (retrying) {
    $('#download').hidden = true;
    $('#copyBtn').hidden = true;
  }

  const statusParts = [];
  if (album.report?.message && format !== 'logs') {
    if (album.status !== 'Ready') statusParts.push(album.report.message);
  } else if (statusMessage(album.status) && format !== 'logs') {
    statusParts.push(statusMessage(album.status));
  }
  if (!retrying && hasResult && album.status !== 'Ready' && (format === 'pdf' || format === 'md')) {
    statusParts.push(t('viewer.previousResult'));
  }
  if (!album.hasImages && retrying) {
    statusParts.push(t('viewer.photosUnavailable'));
  }
  $('#status').textContent = statusParts.join(' ');

  if (album.archived && (format === 'pdf' && !album.hasPdf || format === 'md' && !album.hasMarkdown)) {
    format = album.hasPdf ? 'pdf' : 'md';
  }
  $('#pdf').hidden = !hasResult || !album.hasPdf;
  $('#md').hidden = !hasResult || !album.hasMarkdown;
  $('#photosTab').hidden = !(album.photoCount > 0);
  $('#logsTab').hidden = album.archived;

  $('#preview').hidden = retrying;
  if (!retrying) preview(album);
}

function enhanceMarkdownDom() {
  const firstPre = article.firstElementChild;
  if (firstPre && firstPre.tagName === 'PRE') {
    const box = document.createElement('div');
    box.className = 'frontmatter-box';
    const label = document.createElement('div');
    label.className = 'frontmatter-title';
    label.textContent = t('viewer.frontmatter');
    firstPre.replaceWith(box);
    box.append(label, firstPre);
  }
  wrapMarkdownTables(article);
}

function wrapMarkdownTables(container) {
  for (const table of container.querySelectorAll('table')) {
    const wrap = document.createElement('div');
    wrap.className = 'table-wrap';
    table.replaceWith(wrap);
    wrap.append(table);
  }
}

function renderLogsContent(data, album) {
  logsPane.replaceChildren();
  const report = data.report || album.report;

  /* 1. Status Report card */
  const statusCard = document.createElement('section');
  statusCard.className = 'diag-card';
  const statusHead = document.createElement('div');
  statusHead.className = 'diag-head';
  const statusHeading = document.createElement('h3');
  statusHeading.textContent = t('viewer.statusReport');
  const badge = document.createElement('span');
  badge.className = 'diag-badge';
  badge.dataset.status = data.status;
  badge.textContent = translateStatus(report?.stage || data.status);
  statusHead.append(statusHeading, badge);
  statusCard.append(statusHead);

  if (report?.message) {
    const msg = document.createElement('p');
    msg.className = 'diag-message';
    msg.textContent = report.message;
    statusCard.append(msg);
  }

  const metaRow = document.createElement('div');
  metaRow.className = 'diag-meta-row';
  const metaText = document.createElement('span');
  metaText.className = 'viewer-details';
  const size = formatBytes(album.pdfSize);
  metaText.textContent = [
    album.id > 0 ? 'Telegram' : t('card.webUpload'),
    dateFmt.format(new Date(album.date)),
    album.pages === 1 ? t('card.pageOne') : t('card.pageMany', { count: album.pages }),
    size
  ].filter(Boolean).join(' · ');
  metaRow.append(metaText);

  const busy = ['Queued', 'Processing'].includes(album.status);
  if (album.hasImages && !busy) {
    const redoLink = document.createElement('button');
    redoLink.type = 'button';
    redoLink.className = 'secondary-btn diag-redo-btn';
    redoLink.title = t('card.redoTooltip');
    const icon = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    icon.setAttribute('viewBox', '0 0 24 24');
    icon.setAttribute('aria-hidden', 'true');
    const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
    path.setAttribute('d', 'M20 11a8 8 0 1 0-2 5.4M20 5v6h-6');
    icon.append(path);
    const label = document.createElement('span');
    label.textContent = t('viewer.redoAlbum');
    redoLink.append(icon, label);
    redoLink.onclick = event => {
      const trigger = event.currentTarget;
      viewer.close();
      uploader.openRedo(album, trigger);
    };
    metaRow.append(redoLink);
  }
  statusCard.append(metaRow);

  if (report?.error) {
    const err = document.createElement('p');
    err.className = 'inline-alert';
    err.textContent = report.error;
    statusCard.append(err);
  }

  if (report?.steps?.length) {
    const stepsGrid = document.createElement('ol');
    stepsGrid.className = 'diag-steps';
    for (const step of report.steps) {
      const li = document.createElement('li');
      li.className = 'diag-step';
      li.dataset.state = step.state;
      const top = document.createElement('div');
      top.className = 'diag-step-top';
      const dot = document.createElement('span');
      dot.className = 'step-mark';
      dot.setAttribute('aria-hidden', 'true');
      const name = document.createElement('strong');
      name.textContent = step.label;
      top.append(dot, name);
      const sub = document.createElement('span');
      sub.className = 'diag-step-meta';
      const dur = formatDuration(step.durationSeconds);
      const stateText = translateStepState(step.state);
      sub.textContent = dur ? stateText + ' · ' + dur : stateText;
      li.append(top, sub);
      stepsGrid.append(li);
    }
    statusCard.append(stepsGrid);
  }
  logsPane.append(statusCard);

  /* 2. Crop Decisions (when present) */
  if (data.cropDecisions && data.cropDecisions.length > 0) {
    const cropCard = document.createElement('section');
    cropCard.className = 'diag-card';
    const cropHeading = document.createElement('h3');
    cropHeading.textContent = t('viewer.cropDecisions');
    cropCard.append(cropHeading);

    const list = document.createElement('div');
    list.className = 'crop-list';
    for (const item of data.cropDecisions) {
      const row = document.createElement('div');
      row.className = 'crop-row';
      const head = document.createElement('div');
      head.className = 'crop-row-head';
      const file = document.createElement('strong');
      file.textContent = item.sourceFile || t('viewer.page');
      const strat = document.createElement('span');
      strat.className = 'crop-strategy';
      strat.textContent = [item.finalStrategy, item.mode].filter(Boolean).join(' · ');
      head.append(file, strat);
      row.append(head);

      const details = [];
      if (item.openCv) {
        details.push('OpenCV: ' + (item.openCv.confidence || 'n/a') +
          (typeof item.openCv.score === 'number' ? ' (' + item.openCv.score.toFixed(2) + ')' : ''));
      }
      if (item.reason) details.push(item.reason);
      if (details.length) {
        const sub = document.createElement('p');
        sub.className = 'crop-reason';
        sub.textContent = details.join(' · ');
        row.append(sub);
      }
      list.append(row);
    }
    cropCard.append(list);
    logsPane.append(cropCard);
  }

  /* 3. Merged Logs & Trace output */
  const logCard = document.createElement('section');
  logCard.className = 'diag-card';
  const logHeading = document.createElement('h3');
  logHeading.textContent = t('viewer.executionLog');
  logCard.append(logHeading);

  const pre = document.createElement('pre');
  pre.className = 'log-console';
  pre.textContent = data.logText || t('viewer.noLogs');
  logCard.append(pre);
  logsPane.append(logCard);
}

async function renderPdfWithPdfJs(url, key) {
  const loader = document.createElement('div');
  loader.className = 'state-card';
  const sheet = document.createElement('span');
  sheet.className = 'sheet-loader';
  sheet.setAttribute('aria-hidden', 'true');
  const label = document.createElement('p');
  label.textContent = t('viewer.loadingPdf');
  loader.append(sheet, label);
  pdfPages.append(loader);

  let task = null;
  let pdf = null;
  try {
    const pdfjs = await loadPdfJs();
    if (previewKey !== key) return;

    task = pdfjs.getDocument({ url, isEvalSupported: false });
    activePdfTask = task;
    pdf = await task.promise;
    if (previewKey !== key) return;

    pdfPages.replaceChildren();
    const targetScale = 216 / 72; // 216 DPI (~1785x2526 for A4)
    const maxCanvasSide = 2600;

    for (let pageNum = 1; pageNum <= pdf.numPages; pageNum++) {
      if (previewKey !== key) return;
      const page = await pdf.getPage(pageNum);
      if (previewKey !== key) {
        page.cleanup();
        return;
      }

      const base = page.getViewport({ scale: 1 });
      const scale = Math.min(targetScale, maxCanvasSide / Math.max(base.width, base.height));
      const viewport = page.getViewport({ scale });

      const figure = document.createElement('figure');
      figure.className = 'pdf-sheet';
      const canvas = document.createElement('canvas');
      canvas.width = Math.round(viewport.width);
      canvas.height = Math.round(viewport.height);
      canvas.setAttribute('role', 'img');
      canvas.setAttribute('aria-label', t('viewer.pdfPageAria', { page: pageNum, total: pdf.numPages }));
      const caption = document.createElement('figcaption');
      caption.textContent = t('viewer.pageOf', { page: pageNum, total: pdf.numPages });
      figure.append(canvas, caption);
      pdfPages.append(figure);

      const ctx = canvas.getContext('2d');
      await page.render({ canvasContext: ctx, viewport }).promise;
      page.cleanup();
    }
  } catch {
    if (previewKey === key) {
      pdfPages.replaceChildren();
      showError(t('viewer.pdfUnavailable'));
      previewKey = null;
    }
  } finally {
    if (activePdfTask === task) activePdfTask = null;
    if (pdf) pdf.destroy().catch(() => {});
  }
}

async function preview(album, forceReload = false) {
  const isPdf = format === 'pdf';
  const isMd = format === 'md';
  const isPhotos = format === 'photos';
  const isLogs = format === 'logs';

  const key = isLogs
    ? 'logs:' + album.id + ':' + album.status + ':' + (album.report?.message || '')
    : isPhotos
      ? 'photos:' + album.id + ':' + album.photoCount
      : '/albums/' + album.id + '/' + format + '?v=' + album.version;

  if (!forceReload && key === previewKey) return;
  cancelActivePdf();
  previewKey = key;

  $('#pdf').setAttribute('aria-pressed', String(isPdf));
  $('#md').setAttribute('aria-pressed', String(isMd));
  $('#photosTab').setAttribute('aria-pressed', String(isPhotos));
  $('#logsTab').setAttribute('aria-pressed', String(isLogs));

  const downloadEl = $('#download');
  if (isPdf || isMd) {
    downloadEl.hidden = false;
    downloadEl.href = '/albums/' + album.id + '/' + format + '?download=true';
    const dlLabel = isPdf ? t('viewer.downloadPdf') : t('viewer.downloadMarkdown');
    downloadEl.setAttribute('aria-label', dlLabel);
    downloadEl.title = dlLabel;
  } else {
    downloadEl.hidden = true;
  }

  const copyBtn = $('#copyBtn');
  copyBtn.hidden = !(isMd || isLogs);
  copyBtn.classList.remove('copied');
  const copyLabel = isLogs ? t('viewer.copyLogs') : t('viewer.copyMarkdown');
  copyBtn.setAttribute('aria-label', copyLabel);
  copyBtn.title = copyLabel;

  pdfPages.hidden = !(isPdf || isPhotos);
  pdfZoomControls.hidden = !(isPdf || isPhotos);
  if (isPdf || isPhotos) setPdfZoom(1);
  article.hidden = !isMd;
  logsPane.hidden = !isLogs;

  if (isPdf) {
    copyPayload = '';
    pdfPages.replaceChildren();
    if (album.hasPreview && album.pages) {
      for (let page = 1; page <= album.pages; page++) {
        const figure = document.createElement('figure');
        figure.className = 'pdf-sheet';
        const image = new Image(992, 1403);
        image.alt = t('viewer.pdfPageAria', { page, total: album.pages });
        image.loading = page === 1 ? 'eager' : 'lazy';
        image.src = '/albums/' + album.id + '/pages/' + page + '?v=' + album.version;
        image.onerror = () => showError(t('viewer.pagePreviewUnavailable'));
        const caption = document.createElement('figcaption');
        caption.textContent = t('viewer.pageOf', { page, total: album.pages });
        figure.append(image, caption);
        pdfPages.append(figure);
      }
    } else {
      renderPdfWithPdfJs('/albums/' + album.id + '/pdf?v=' + album.version, key);
    }
    pdfPages.scrollTop = 0;
    return;
  }

  if (isPhotos) {
    copyPayload = '';
    pdfPages.replaceChildren();
    let targetFigure = null;
    for (let i = 1; i <= album.photoCount; i++) {
      const figure = document.createElement('figure');
      figure.className = 'pdf-sheet';
      const image = new Image(992, 1403);
      image.alt = t('viewer.uploadedPhotoOf', { page: i, total: album.photoCount });
      image.loading = i === selectedPhotoIndex ? 'eager' : 'lazy';
      image.src = '/albums/' + album.id + '/photos/' + i;
      image.onerror = () => showError(t('viewer.originalPhotoUnavailable'));
      const caption = document.createElement('figcaption');
      caption.textContent = t('viewer.uploadedPhotoOf', { page: i, total: album.photoCount });
      figure.append(image, caption);
      pdfPages.append(figure);
      if (i === selectedPhotoIndex) targetFigure = figure;
    }
    if (targetFigure) {
      requestAnimationFrame(() => targetFigure.scrollIntoView({ block: 'start' }));
    } else {
      pdfPages.scrollTop = 0;
    }
    return;
  }

  if (isLogs) {
    copyPayload = '';
    $('#copyBtn').disabled = true;
    if (!logsPane.children.length) {
      logsPane.textContent = t('viewer.loadingLogs');
    }
    try {
      const response = await fetch('/albums/' + album.id + '/logs');
      if (!response.ok) throw new Error();
      const data = await response.json();
      if (previewKey === key) {
        copyPayload = data.logText || '';
        $('#copyBtn').disabled = !copyPayload;
        renderLogsContent(data, album);
      }
    } catch {
      if (previewKey === key) {
        logsPane.textContent = t('viewer.logsLoadError');
        previewKey = null;
      }
    }
    return;
  }

  /* Markdown preview */
  copyPayload = '';
  $('#copyBtn').disabled = true;
  article.textContent = t('viewer.loadingMarkdown');
  try {
    const response = await fetch('/albums/' + album.id + '/md?v=' + album.version);
    if (!response.ok) throw new Error();
    const result = await response.json();
    if (previewKey === key) {
      copyPayload = result.markdown || '';
      $('#copyBtn').disabled = !copyPayload;
      article.innerHTML = result.html;
      enhanceMarkdownDom();
      article.scrollTop = 0;
    }
  } catch {
    if (previewKey === key) {
      article.textContent = t('viewer.mdLoadError');
      previewKey = null;
    }
  }
}

async function refresh() {
  const request = ++revision;
  try {
    const response = await fetch('/albums');
    if (!response.ok) throw new Error();
    const next = await response.json();
    if (request !== revision) return;
    $('#connection').hidden = true;
    const changed = JSON.stringify(next) !== JSON.stringify(albums);
    if (changed) drawThread(next);
    if (selected !== null) {
      const active = next.find(item => item.id === selected);
      if (active && format === 'logs' && ['Queued', 'Processing'].includes(active.status)) {
        preview(active, true);
      } else {
        render();
      }
    }
  } catch {
    $('#connection').hidden = false;
  }
}

async function redo(button) {
  const id = selected;
  showError();
  button.textContent = t('viewer.queuing');
  button.disabled = true;
  try {
    const response = await fetch('/albums/' + id + '/redo?skipCrop=' + $('#skip').checked, {
      method: 'POST',
      headers: { 'X-Paperoni': '1' }
    });
    if (!response.ok) {
      showError(response.status === 409
        ? t('viewer.redoBusyError')
        : t('viewer.redoQueueError'));
      return;
    }
    if (selected === id) viewer.close();
  } catch {
    showError(t('viewer.connectionError'));
  } finally {
    button.textContent = t('viewer.redoAlbum');
    button.disabled = false;
    await refresh();
  }
}

$('#options').onclick = () => $('#settings').showModal();
$('#retryConnection').onclick = refresh;
for (const button of document.querySelectorAll('.close')) {
  button.onclick = () => button.closest('dialog').close();
}
$('#pdf').onclick = () => { format = 'pdf'; render(); };
$('#md').onclick = () => { format = 'md'; render(); };
$('#photosTab').onclick = () => { format = 'photos'; selectedPhotoIndex = 1; render(); };
$('#logsTab').onclick = () => { format = 'logs'; render(); };
$('#cancelRedo').onclick = () => {
  const album = albums?.find(item => item.id === selected);
  format = album?.version ? 'pdf' : 'logs';
  render();
};
$('#redo').onclick = event => redo(event.currentTarget);

const uploader = setupUpload(async () => {
  await refresh();
  scrollToLatest();
});

/* AI Document Chat modal wired to POST /chat */
const aiDialog = $('#aiChatModal');
const aiLog = $('#aiChatLog');
const aiEmpty = $('#aiChatEmpty');
const aiInput = $('#aiChatInput');
const aiSend = $('#aiChatSend');
const aiClear = $('#aiChatClear');
const aiError = $('#aiChatError');
let aiHistory = [];
let aiBusy = false;
let aiTrigger = null;

function setAiError(text = '') {
  aiError.textContent = text;
  aiError.hidden = !text;
}

function documentLinks(sources) {
  const links = document.createElement('nav');
  links.className = 'ai-sources';
  links.setAttribute('aria-label', t('chat.sourcesAria'));
  for (const source of sources) {
    const link = document.createElement('a');
    link.textContent = source.name;
    const album = albums?.find(a => a.version && a.id === source.albumId && a.name === source.name)
      || albums?.find(a => a.version && a.name === source.name);
    if (album) {
      const mode = album.hasPdf ? 'pdf' : 'md';
      link.href = album.hasPdf ? '/albums/' + album.id + '/pdf'
        : '/chat/document?' + new URLSearchParams({ name: source.name });
      link.onclick = event => {
        if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        if (!albums?.some(a => a.id === album.id && a.version && a.name === source.name)) return;
        event.preventDefault();
        openAlbum(album.id, mode, link);
      };
    } else {
      const query = new URLSearchParams({ name: source.name });
      if (source.albumId != null) query.set('id', source.albumId);
      link.href = '/chat/document?' + query;
      link.target = '_blank';
      link.rel = 'noopener';
    }
    links.append(link);
  }
  return links;
}

function renderAiChat() {
  const hasMessages = aiHistory.length > 0;
  aiEmpty.hidden = hasMessages;
  aiClear.hidden = !hasMessages;
  for (const node of Array.from(aiLog.querySelectorAll('.ai-msg'))) {
    node.remove();
  }
  for (const item of aiHistory) {
    const bubble = document.createElement('div');
    bubble.className = 'ai-msg ' + (item.role === 'user' ? 'ai-msg-user' : 'ai-msg-bot');
    if (item.pending) {
      bubble.classList.add('ai-msg-pending');
      bubble.textContent = t('chat.thinking');
    } else if (item.role === 'assistant' && item.html) {
      const body = document.createElement('div');
      body.className = 'ai-msg-md';
      body.innerHTML = item.html;
      wrapMarkdownTables(body);
      bubble.append(body);
      if (item.sources.length) bubble.append(documentLinks(item.sources));
    } else {
      bubble.textContent = item.content;
    }
    aiLog.append(bubble);
  }
  aiLog.scrollTop = aiLog.scrollHeight;
}

async function sendAiPrompt(text) {
  const trimmed = text.trim();
  if (!trimmed || aiBusy) return;
  setAiError();
  aiBusy = true;
  aiInput.value = '';
  aiInput.disabled = true;
  aiSend.disabled = true;
  aiHistory.push({ role: 'user', content: trimmed });
  aiHistory.push({ role: 'assistant', content: '', pending: true });
  renderAiChat();

  try {
    const payload = aiHistory
      .filter(m => !m.pending)
      .map(m => ({ role: m.role, content: m.content }));
    const res = await fetch('/chat', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-Paperoni': '1' },
      body: JSON.stringify({ messages: payload })
    });
    const data = await res.json().catch(() => ({}));
    aiHistory.pop();
    if (!res.ok) {
      setAiError(data.error || t('chat.error'));
      aiHistory.pop();
      aiInput.value = trimmed;
      return;
    }
    aiHistory.push({
      role: 'assistant',
      content: data.reply || '',
      html: data.html || '',
      sources: data.sources || []
    });
  } catch {
    aiHistory.pop();
    aiHistory.pop();
    aiInput.value = trimmed;
    setAiError(t('viewer.connectionError'));
  } finally {
    aiBusy = false;
    aiInput.disabled = false;
    aiSend.disabled = false;
    renderAiChat();
    aiInput.focus();
  }
}

$('#aiChatBtn').onclick = event => {
  aiTrigger = event.currentTarget;
  setAiError();
  renderAiChat();
  if (!aiDialog.open) aiDialog.showModal();
  $('#aiChatTitle').focus();
};

aiDialog.onclose = () => {
  if (aiTrigger && document.contains(aiTrigger)) aiTrigger.focus();
  aiTrigger = null;
};

aiClear.onclick = () => {
  if (aiBusy) return;
  aiHistory = [];
  setAiError();
  renderAiChat();
};

$('#aiChatForm').onsubmit = event => {
  event.preventDefault();
  sendAiPrompt(aiInput.value);
};

for (const chip of document.querySelectorAll('.ai-chip')) {
  chip.onclick = () => sendAiPrompt(chip.textContent);
}

let lastConfig = null;

function renderConfigModels(cfg) {
  const notConfigured = t('settings.models.notConfigured');
  const setModel = (id, value, fallback = notConfigured) => {
    const el = $(id);
    if (el) el.textContent = value || fallback;
  };
  setModel('#modelSummary', cfg?.summaryModel);
  setModel('#modelChat', cfg?.chatModel);
  setModel('#modelDecision', cfg ? (cfg.decisionEnabled ? cfg.decisionModel : t('settings.models.disabled')) : null);
  const chatChip = $('#aiChatModel');
  if (chatChip && cfg?.chatModel) {
    chatChip.textContent = cfg.chatModel;
    chatChip.hidden = false;
  }
}

async function loadConfig() {
  renderConfigModels(null);
  try {
    const response = await fetch('/config');
    if (!response.ok) return;
    lastConfig = await response.json();
    renderConfigModels(lastConfig);
  } catch {
    /* Non-critical metadata */
  }
}

onLanguageChange(() => {
  refreshDateFormatters();
  syncThemeButton();
  renderConfigModels(lastConfig);
  if (albums) drawThread(albums, true);
  if (selected !== null) {
    previewKey = null;
    render();
  }
  if (aiHistory.length) renderAiChat();
});

async function poll() {
  await refresh();
  const active = albums?.some(a => ['Queued', 'Processing'].includes(a.status));
  setTimeout(poll, active ? 1000 : 3000);
}
loadConfig();
poll();
