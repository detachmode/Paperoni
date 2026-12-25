import { setupUpload } from './upload.js';

const $ = selector => document.querySelector(selector);
const thread = $('#thread');
const viewer = $('#album');
const latest = $('#latest');
const pdfPages = $('#document');
const article = $('article');
const logsPane = $('#logsPane');
const searchBar = $('#searchBar');
const searchInput = $('#searchInput');
const searchToggle = $('#searchToggle');
const clearSearch = $('#clearSearch');
const filterSummary = $('#filterSummary');
const themeToggle = $('#themeToggle');
const headerMeta = $('#headerMeta');

const dateFmt = new Intl.DateTimeFormat(undefined, { month: 'short', day: 'numeric', year: 'numeric' });
const timeFmt = new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit' });

let albums;
let selected = null;
let format = 'pdf';
let selectedPhotoIndex = 1;
let previewKey;
let copyPayload = '';
let revision = 0;
let searchQuery = '';
let sourceFilter = 'all';
let lastTrigger = null;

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

function dayLabel(isoDate) {
  const target = new Date(isoDate);
  const now = new Date();
  const startOfDay = d => new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();
  const diffDays = Math.round((startOfDay(now) - startOfDay(target)) / 86400000);
  if (diffDays === 0) return 'Today';
  if (diffDays === 1) return 'Yesterday';
  return dateFmt.format(target);
}

function title(album) {
  return album.name || (album.id > 0 ? 'Telegram album ' + album.id : 'Photo album');
}

const messages = {
  Queued: 'Queued for scanning...',
  Processing: 'Processing pages and writing note...',
  Failed: 'Processing failed. Inspect logs or try Redo.',
  Incomplete: 'Output files are not ready yet.'
};

/* Theme handling (Paper light / Darkroom dark) */
function activeTheme() {
  const explicit = document.documentElement.dataset.theme;
  if (explicit === 'light' || explicit === 'dark') return explicit;
  return matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
}

function syncThemeButton() {
  const dark = activeTheme() === 'dark';
  themeToggle.setAttribute('aria-pressed', String(dark));
  themeToggle.setAttribute('aria-label', dark ? 'Switch to Paper light theme' : 'Switch to Darkroom dark theme');
  themeToggle.title = dark ? 'Switch to Paper (light)' : 'Switch to Darkroom (dark)';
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

/* Backdrop click dismissal for Settings, Viewer, and AI Chat dialogs */
for (const dialog of [$('#settings'), viewer, $('#aiChatModal')]) {
  dialog.addEventListener('click', event => {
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
  const countText = total === 1 ? '1 album' : total + ' albums';
  headerMeta.textContent = active > 0
    ? countText + ' · ' + active + ' processing'
    : total > 0 ? countText : 'Document scanner';
}

function matchesFilter(album) {
  if (sourceFilter === 'web' && album.id > 0) return false;
  if (sourceFilter === 'telegram' && album.id <= 0) return false;
  if (!searchQuery) return true;
  const haystack = [
    title(album),
    album.caption || '',
    album.status || '',
    album.report?.message || '',
    dateFmt.format(new Date(album.date)),
    dayLabel(album.date),
    album.id > 0 ? 'telegram' : 'web'
  ].join(' ').toLowerCase();
  return haystack.includes(searchQuery);
}

function renderMiniSteps(listEl, steps) {
  listEl.replaceChildren();
  if (!steps || !steps.length) return;
  const doneCount = steps.filter(s => s.state === 'done').length;
  listEl.setAttribute('aria-label', doneCount + ' of ' + steps.length + ' processing steps done');
  for (const step of steps) {
    const dot = document.createElement('span');
    dot.className = 'mini-step';
    dot.dataset.state = step.state;
    dot.title = step.label + ': ' + step.state;
    listEl.append(dot);
  }
}

function post(album) {
  const section = $('#post').content.firstElementChild.cloneNode(true);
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

  /* Hero image: ONLY the first uploaded photo (fallback to PDF page 1 if originals were cleaned up) */
  const heroBox = find('.card-hero');
  const heroSrc = album.photoCount > 0
    ? '/albums/' + album.id + '/photos/1?thumb=true'
    : (album.hasPreview && album.version ? '/albums/' + album.id + '/pages/1?v=' + album.version : '');

  if (heroSrc) {
    heroBox.hidden = false;
    const heroImg = find('.hero-img');
    heroImg.loading = 'lazy';
    heroImg.src = heroSrc;
    heroImg.onerror = () => { heroBox.hidden = true; find('.fallback-time').hidden = false; };

    const heroTrigger = find('.hero-trigger');
    heroTrigger.setAttribute('aria-label', isDone
      ? 'Open ' + title(album)
      : 'View uploaded photos');
    heroTrigger.onclick = event => openAlbum(
      album.id,
      isDone ? 'pdf' : (album.photoCount > 0 ? 'photos' : 'logs'),
      event.currentTarget,
      1
    );

    const timeEl = find('.hero-top time');
    timeEl.dateTime = album.date;
    timeEl.textContent = formattedTime;

    const stagePill = find('.stage-pill');
    if (!isDone) {
      stagePill.hidden = false;
      stagePill.textContent = album.report?.stage || album.status;
    } else {
      stagePill.hidden = true;
    }

    const moreBadge = find('.more-badge');
    const morePill = find('.more-pill');
    if (album.photoCount > 1) {
      const extra = album.photoCount - 1;
      moreBadge.hidden = false;
      morePill.textContent = '+' + extra;
      moreBadge.setAttribute('aria-label', 'View all ' + album.photoCount + ' uploaded photos');
      moreBadge.title = album.photoCount + ' photos uploaded';
      moreBadge.onclick = event => openAlbum(album.id, 'photos', event.currentTarget, 1);
    } else {
      moreBadge.hidden = true;
    }
  } else {
    heroBox.hidden = true;
    const fbTime = find('.fallback-time');
    fbTime.hidden = false;
    fbTime.dateTime = album.date;
    fbTime.textContent = formattedTime;
  }

  /* Prominent Title + compact micro-status */
  const titleEl = find('.card-title');
  titleEl.textContent = isDone
    ? title(album)
    : (album.name || (photoTotal + (photoTotal === 1 ? ' photo' : ' photos') + (album.id > 0 ? ' · Telegram' : '')));

  const titleBtn = find('.title-btn');
  titleBtn.onclick = event => openAlbum(album.id, isDone ? 'pdf' : 'logs', event.currentTarget);

  const captionEl = find('.caption');
  captionEl.textContent = album.caption || '';
  captionEl.hidden = !album.caption;

  const microText = find('.micro-text');
  const miniSteps = find('.mini-steps');
  if (isDone) {
    const dur = album.report?.durationSeconds != null ? formatDuration(album.report.durationSeconds) : '';
    const pagesLabel = album.pages + 'p';
    const size = formatBytes(album.pdfSize);
    microText.textContent = [
      dur,
      pagesLabel,
      size,
      album.id > 0 ? 'Telegram' : ''
    ].filter(Boolean).join(' · ');
    miniSteps.hidden = true;
  } else {
    microText.textContent = album.report?.message || messages[album.status] || album.status;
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

  pdfBtn.hidden = !hasResult;
  mdBtn.hidden = !hasResult;
  pdfBtn.onclick = event => openAlbum(album.id, 'pdf', event.currentTarget);
  mdBtn.onclick = event => openAlbum(album.id, 'md', event.currentTarget);
  logsBtn.onclick = event => openAlbum(album.id, 'logs', event.currentTarget);

  retryBtn.hidden = isBusy;
  retryBtn.disabled = !album.hasImages || isBusy;
  retryBtn.onclick = event => uploader.openRedo(album, event.currentTarget);

  return section;
}

function createEmptyState(filtered) {
  const box = document.createElement('div');
  box.id = 'empty';
  box.className = 'state-card';
  if (filtered) {
    const heading = document.createElement('h2');
    heading.textContent = 'No matching albums';
    const note = document.createElement('p');
    note.textContent = 'Try another search term or switch the source filter back to All.';
    const resetBtn = document.createElement('button');
    resetBtn.type = 'button';
    resetBtn.className = 'secondary-btn';
    resetBtn.textContent = 'Clear filter';
    resetBtn.onclick = resetFilters;
    box.append(heading, note, resetBtn);
  } else {
    const img = new Image(56, 56);
    img.src = '/icon.svg';
    img.alt = '';
    const heading = document.createElement('h2');
    heading.textContent = 'Ready for your next document';
    const note = document.createElement('p');
    note.textContent = 'Add photos below or drop them anywhere here to create an A4 PDF and a Markdown note.';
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

  const isFiltered = Boolean(searchQuery) || sourceFilter !== 'all';
  const visible = isFiltered ? next.filter(matchesFilter) : next;
  filterSummary.textContent = isFiltered
    ? visible.length + ' of ' + next.length
    : '';

  const nodes = [];
  let currentDay;
  for (const album of [...visible].reverse()) {
    const label = dayLabel(album.date);
    if (currentDay !== label) {
      currentDay = label;
      const key = 'day:' + label;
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

  if (follow) scrollToLatest();
  else if (anchor) {
    const replacement = thread.querySelector('section[data-id="' + anchor.dataset.id + '"]');
    if (replacement) thread.scrollTop += replacement.getBoundingClientRect().top - offset;
  }
}

/* Search & Source Filtering */
function applyFilters() {
  searchQuery = searchInput.value.trim().toLowerCase();
  clearSearch.hidden = !searchInput.value;
  if (albums) drawThread(albums, true);
}

function resetFilters() {
  searchInput.value = '';
  sourceFilter = 'all';
  for (const btn of document.querySelectorAll('.filter-chip')) {
    btn.setAttribute('aria-pressed', String(btn.dataset.source === 'all'));
  }
  applyFilters();
  searchInput.focus();
}

searchToggle.onclick = () => {
  const open = searchBar.hidden;
  searchBar.hidden = !open;
  searchToggle.setAttribute('aria-expanded', String(open));
  if (open) {
    searchInput.focus();
  } else if (searchQuery || sourceFilter !== 'all') {
    resetFilters();
  }
};

searchInput.oninput = applyFilters;
searchInput.onkeydown = event => {
  if (event.key === 'Escape') {
    if (searchInput.value) {
      searchInput.value = '';
      applyFilters();
    } else {
      searchBar.hidden = true;
      searchToggle.setAttribute('aria-expanded', 'false');
      searchToggle.focus();
    }
  }
};
clearSearch.onclick = () => {
  searchInput.value = '';
  applyFilters();
  searchInput.focus();
};
for (const btn of document.querySelectorAll('.filter-chip')) {
  btn.onclick = () => {
    sourceFilter = btn.dataset.source;
    for (const chip of document.querySelectorAll('.filter-chip')) {
      chip.setAttribute('aria-pressed', String(chip === btn));
    }
    applyFilters();
  };
}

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
    btn.setAttribute('aria-label', 'Copied');
    btn.title = 'Copied';
  } catch {
    btn.classList.remove('copied');
    btn.setAttribute('aria-label', 'Copy failed');
    btn.title = 'Copy failed';
  }
  clearTimeout(copyTimer);
  copyTimer = setTimeout(() => {
    btn.classList.remove('copied');
    const label = format === 'logs' ? 'Copy logs' : 'Copy Markdown';
    btn.setAttribute('aria-label', label);
    btn.title = label;
  }, 1800);
};

/* Album Viewer, Photos, Logs & Retry modal */
function openAlbum(id, mode, trigger = null, photoIndex = 1) {
  lastTrigger = trigger || document.activeElement;
  selected = id;
  format = mode;
  selectedPhotoIndex = photoIndex;
  previewKey = null;
  $('#skip').checked = false;
  showError();
  render();
  if (!viewer.open) viewer.showModal();
  $('#title').focus();
}

viewer.onclose = () => {
  selected = null;
  previewKey = null;
  copyPayload = '';
  pdfPages.replaceChildren();
  article.replaceChildren();
  logsPane.replaceChildren();
  if (lastTrigger && document.contains(lastTrigger)) {
    lastTrigger.focus();
  }
  lastTrigger = null;
};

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
    album.id > 0 ? 'Telegram' : 'Web upload',
    dateFmt.format(new Date(album.date)),
    album.pages + (album.pages === 1 ? ' page' : ' pages'),
    size
  ].filter(Boolean).join(' · ');

  const busy = ['Queued', 'Processing'].includes(album.status);
  const canRedo = album.hasImages && !busy;
  $('#redo').disabled = $('#skip').disabled = !canRedo;

  if (retrying) {
    $('#download').hidden = true;
    $('#copyBtn').hidden = true;
    $('#refreshLogs').hidden = true;
  }

  const statusParts = [];
  if (album.report?.message && format !== 'logs') {
    if (album.status !== 'Ready') statusParts.push(album.report.message);
  } else if (messages[album.status] && format !== 'logs') {
    statusParts.push(messages[album.status]);
  }
  if (!retrying && hasResult && album.status !== 'Ready' && (format === 'pdf' || format === 'md')) {
    statusParts.push('Showing the previous result.');
  }
  if (!album.hasImages && retrying) {
    statusParts.push('Original photos unavailable.');
  }
  $('#status').textContent = statusParts.join(' ');

  $('#pdf').hidden = !hasResult;
  $('#md').hidden = !hasResult;
  $('#photosTab').hidden = !(album.photoCount > 0);
  $('#logsTab').hidden = false;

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
    label.textContent = 'Frontmatter';
    firstPre.replaceWith(box);
    box.append(label, firstPre);
  }
  for (const table of article.querySelectorAll('table')) {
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
  statusHeading.textContent = 'Status report';
  const badge = document.createElement('span');
  badge.className = 'diag-badge';
  badge.dataset.status = data.status;
  badge.textContent = report?.stage || data.status;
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
    album.id > 0 ? 'Telegram' : 'Web upload',
    dateFmt.format(new Date(album.date)),
    album.pages + (album.pages === 1 ? ' page' : ' pages'),
    size
  ].filter(Boolean).join(' · ');
  metaRow.append(metaText);

  const busy = ['Queued', 'Processing'].includes(album.status);
  if (album.hasImages && !busy) {
    const redoLink = document.createElement('button');
    redoLink.type = 'button';
    redoLink.className = 'secondary-btn';
    redoLink.textContent = 'Redo album';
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
      sub.textContent = dur ? step.state + ' · ' + dur : step.state;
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
    cropHeading.textContent = 'Crop decisions';
    cropCard.append(cropHeading);

    const list = document.createElement('div');
    list.className = 'crop-list';
    for (const item of data.cropDecisions) {
      const row = document.createElement('div');
      row.className = 'crop-row';
      const head = document.createElement('div');
      head.className = 'crop-row-head';
      const file = document.createElement('strong');
      file.textContent = item.sourceFile || 'Page';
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
  logHeading.textContent = 'Execution log & trace';
  logCard.append(logHeading);

  const pre = document.createElement('pre');
  pre.className = 'log-console';
  pre.textContent = data.logText || 'No log entries recorded for this album yet.';
  logCard.append(pre);
  logsPane.append(logCard);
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
  previewKey = key;

  $('#pdf').setAttribute('aria-pressed', String(isPdf));
  $('#md').setAttribute('aria-pressed', String(isMd));
  $('#photosTab').setAttribute('aria-pressed', String(isPhotos));
  $('#logsTab').setAttribute('aria-pressed', String(isLogs));

  const downloadEl = $('#download');
  if (isPdf || isMd) {
    downloadEl.hidden = false;
    downloadEl.href = '/albums/' + album.id + '/' + format + '?download=true';
    const dlLabel = isPdf ? 'Download PDF' : 'Download Markdown';
    downloadEl.setAttribute('aria-label', dlLabel);
    downloadEl.title = dlLabel;
  } else {
    downloadEl.hidden = true;
  }

  $('#refreshLogs').hidden = !isLogs;
  const copyBtn = $('#copyBtn');
  copyBtn.hidden = !(isMd || isLogs);
  copyBtn.classList.remove('copied');
  const copyLabel = isLogs ? 'Copy logs' : 'Copy Markdown';
  copyBtn.setAttribute('aria-label', copyLabel);
  copyBtn.title = copyLabel;

  pdfPages.hidden = !(isPdf || isPhotos);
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
        image.alt = 'PDF page ' + page + ' of ' + album.pages;
        image.loading = page === 1 ? 'eager' : 'lazy';
        image.src = '/albums/' + album.id + '/pages/' + page + '?v=' + album.version;
        image.onerror = () => showError('Page preview unavailable. Download the PDF to view it.');
        const caption = document.createElement('figcaption');
        caption.textContent = 'Page ' + page + ' of ' + album.pages;
        figure.append(image, caption);
        pdfPages.append(figure);
      }
    } else {
      const frame = document.createElement('iframe');
      frame.title = 'PDF preview';
      frame.src = '/albums/' + album.id + '/pdf?v=' + album.version + '#toolbar=0&view=Fit';
      pdfPages.append(frame);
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
      image.alt = 'Uploaded photo ' + i + ' of ' + album.photoCount;
      image.loading = i === selectedPhotoIndex ? 'eager' : 'lazy';
      image.src = '/albums/' + album.id + '/photos/' + i;
      image.onerror = () => showError('Original photo unavailable.');
      const caption = document.createElement('figcaption');
      caption.textContent = 'Uploaded photo ' + i + ' of ' + album.photoCount;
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
      logsPane.textContent = 'Loading logs...';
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
        logsPane.textContent = 'Could not load logs. Select Refresh to try again.';
        previewKey = null;
      }
    }
    return;
  }

  /* Markdown preview */
  copyPayload = '';
  $('#copyBtn').disabled = true;
  article.textContent = 'Loading Markdown...';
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
      article.textContent = 'Could not load Markdown. Select Markdown again to retry.';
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
  const label = button.textContent;
  button.textContent = 'Queuing...';
  button.disabled = true;
  try {
    const response = await fetch('/albums/' + id + '/redo?skipCrop=' + $('#skip').checked, {
      method: 'POST',
      headers: { 'X-Paperoni': '1' }
    });
    if (!response.ok) {
      showError(response.status === 409
        ? 'Album is currently busy or original photos are missing.'
        : 'Could not queue the album. Check the server logs and try again.');
      return;
    }
    if (selected === id) viewer.close();
  } catch {
    showError('Could not reach Paperoni. Check your connection and try again.');
  } finally {
    button.textContent = label;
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
$('#refreshLogs').onclick = () => {
  const album = albums?.find(item => item.id === selected);
  if (album) preview(album, true);
};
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
  links.setAttribute('aria-label', 'Source documents');
  for (const source of sources) {
    const link = document.createElement('a');
    link.textContent = source.name;
    const album = albums?.find(a => a.version && a.id === source.albumId && a.name === source.name)
      || albums?.find(a => a.version && a.name === source.name);
    if (album) {
      link.href = '/albums/' + album.id + '/pdf';
      link.onclick = event => {
        if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        if (!albums?.some(a => a.id === album.id && a.version && a.name === source.name)) return;
        event.preventDefault();
        openAlbum(album.id, 'pdf', link);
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
      bubble.textContent = 'Thinking...';
    } else if (item.role === 'assistant' && item.html) {
      const body = document.createElement('div');
      body.className = 'ai-msg-md';
      body.innerHTML = item.html;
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
      setAiError(data.error || 'Could not reach AI chat. Please try again.');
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
    setAiError('Could not reach Paperoni. Check your connection and try again.');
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

async function poll() {
  await refresh();
  const active = albums?.some(a => ['Queued', 'Processing'].includes(a.status));
  setTimeout(poll, active ? 1000 : 3000);
}
poll();
