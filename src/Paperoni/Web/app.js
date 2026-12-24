import { setupUpload } from './upload.js';

const $ = selector => document.querySelector(selector);
const thread = $('#thread');
const viewer = $('#album');
const latest = $('#latest');
const pdfPages = $('#document');
const article = $('article');
const date = new Intl.DateTimeFormat(undefined, { month: 'short', day: 'numeric', year: 'numeric' });
const time = new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit' });
let albums;
let selected = null;
let format = 'pdf';
let previewKey;
let revision = 0;

function showError(message = '') {
  $('#error').hidden = !message;
  $('#error').textContent = message;
}

function title(album) {
  return album.name || (album.id > 0 ? 'Telegram album ' + album.id : 'Photo album');
}

const messages = {
  Queued: 'Waiting to process…',
  Processing: 'Generating PDF and Markdown…',
  Failed: 'Processing failed. Try again with Redo.',
  Incomplete: 'The files aren’t ready yet.'
};

function post(album) {
  const section = $('#post').content.firstElementChild.cloneNode(true);
  const find = selector => section.querySelector(selector);
  section.dataset.id = album.id;
  const pages = album.pages + (album.pages === 1 ? ' page' : ' pages');
  find('.count').textContent = album.pages + (album.pages === 1 ? ' photo' : ' photos') +
    (album.id > 0 ? ' · Telegram' : '');
  find('time').dateTime = album.date;
  find('time').textContent = time.format(new Date(album.date));
  find('.caption').textContent = album.caption;
  find('.progress').textContent = messages[album.status] || '';
  find('.retry').disabled = !album.hasImages || ['Queued', 'Processing'].includes(album.status);
  find('.retry').onclick = () => openAlbum(album.id, 'retry');
  find('.attachment').hidden = find('.pdf').hidden = find('.md').hidden = !album.version;
  find('.actions').hidden = !album.version && find('.retry').disabled;
  if (album.version) {
    find('strong').textContent = title(album);
    find('.meta').textContent = 'PDF · ' + pages;
    if (album.hasPreview) {
      const thumb = new Image(48, 68);
      thumb.alt = '';
      thumb.loading = 'lazy';
      thumb.src = '/albums/' + album.id + '/pages/1?v=' + album.version;
      thumb.onerror = () => thumb.remove();
      find('.paper').append(thumb);
    }
    find('.attachment').onclick = find('.pdf').onclick = () => openAlbum(album.id, 'pdf');
    find('.md').onclick = () => openAlbum(album.id, 'md');
  }
  return section;
}

function nearBottom() {
  return thread.scrollHeight - thread.clientHeight - thread.scrollTop < 36;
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

function drawThread(next) {
  const follow = !albums || nearBottom();
  const top = thread.getBoundingClientRect().top;
  const anchor = !follow && Array.from(thread.querySelectorAll('section'))
    .find(node => node.getBoundingClientRect().bottom > top);
  const offset = anchor && anchor.getBoundingClientRect().top;
  const existing = new Map(Array.from(thread.children, node => [node.dataset.id, node]));
  const previous = new Map(albums?.map(album => [album.id, album]));
  const nodes = [];
  let day;
  for (const album of [...next].reverse()) {
    const label = date.format(new Date(album.date));
    if (day !== label) {
      day = label;
      const divider = existing.get(day) || document.createElement('div');
      divider.className = 'day';
      divider.dataset.id = day;
      if (!divider.textContent) divider.textContent = day;
      nodes.push(divider);
    }
    const same = JSON.stringify(previous.get(album.id)) === JSON.stringify(album);
    nodes.push(same ? existing.get(String(album.id)) : post(album));
  }
  if (!next.length) {
    const empty = document.createElement('p');
    empty.id = 'empty';
    empty.textContent = 'Add photos to create a PDF and a Markdown note.';
    nodes.push(empty);
  }
  const keep = new Set(nodes);
  for (const node of existing.values()) {
    if (!keep.has(node)) node.remove();
  }
  nodes.forEach((node, i) => {
    if (thread.children[i] !== node) thread.insertBefore(node, thread.children[i] || null);
  });
  albums = next;
  if (follow) scrollToLatest();
  else if (anchor) {
    const replacement = thread.querySelector('section[data-id="' + anchor.dataset.id + '"]');
    if (replacement) thread.scrollTop += replacement.getBoundingClientRect().top - offset;
  }
}

function openAlbum(id, mode) {
  selected = id;
  format = mode;
  $('#skip').checked = false;
  showError();
  render();
  viewer.showModal();
  viewer.scrollTop = 0;
}

viewer.onclose = () => {
  selected = null;
  previewKey = null;
  pdfPages.replaceChildren();
  article.replaceChildren();
};

function render() {
  if (selected === null) return;
  const album = albums.find(item => item.id === selected);
  if (!album) {
    viewer.close();
    return;
  }
  viewer.classList.toggle('retrying', format === 'retry');
  $('#retryOptions').hidden = format !== 'retry';
  $('#title').textContent = title(album);
  $('#details').textContent = [
    album.id > 0 ? 'Telegram' : 'Web upload',
    date.format(new Date(album.date)),
    album.pages + (album.pages === 1 ? ' page' : ' pages')
  ].join(' · ');
  const busy = ['Queued', 'Processing'].includes(album.status);
  $('#redo').disabled = $('#skip').disabled = busy || !album.hasImages;
  $('#status').textContent = (messages[album.status] || '') +
    (format !== 'retry' && album.version && album.status !== 'Ready' ? ' Showing the previous result.' : '') +
    (!album.hasImages ? ' Original photos unavailable.' : '');
  $('#preview').hidden = !album.version || format === 'retry';
  if (!$('#preview').hidden) preview(album);
}

async function preview(album) {
  const path = '/albums/' + album.id + '/' + format;
  const key = path + '?v=' + album.version;
  if (key === previewKey) return;
  previewKey = key;
  const pdf = format === 'pdf';
  $('#pdf').setAttribute('aria-pressed', pdf);
  $('#md').setAttribute('aria-pressed', !pdf);
  $('#download').href = path + '?download=true';
  $('#download').textContent = pdf ? 'Download PDF' : 'Download Markdown';
  pdfPages.hidden = !pdf;
  article.hidden = pdf;
  if (pdf) {
    pdfPages.replaceChildren();
    if (album.hasPreview && album.pages) {
      for (let page = 1; page <= album.pages; page++) {
        const image = new Image(992, 1403);
        image.alt = 'PDF page ' + page;
        image.loading = page === 1 ? 'eager' : 'lazy';
        image.src = '/albums/' + album.id + '/pages/' + page + '?v=' + album.version;
        image.onerror = () => showError('Page preview unavailable. Download the PDF to view it.');
        pdfPages.append(image);
      }
    } else {
      const frame = document.createElement('iframe');
      frame.title = 'PDF preview';
      frame.src = key + '#toolbar=0&view=Fit';
      pdfPages.append(frame);
    }
    return;
  }
  article.textContent = 'Loading Markdown…';
  try {
    const response = await fetch(key);
    if (!response.ok) throw new Error();
    const result = await response.json();
    if (previewKey === key) {
      article.innerHTML = result.html;
      article.scrollTop = 0;
    }
  } catch {
    if (previewKey === key) {
      article.textContent = 'Can’t load Markdown. Select Markdown to try again.';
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
    if (JSON.stringify(next) !== JSON.stringify(albums)) drawThread(next);
    render();
  } catch {
    $('#connection').hidden = false;
  }
}

async function redo(button) {
  const id = selected;
  showError();
  const label = button.textContent;
  button.textContent = 'Queuing…';
  button.disabled = true;
  try {
    const response = await fetch('/albums/' + id + '/redo?skipCrop=' + $('#skip').checked,
      { method: 'POST', headers: { 'X-Paperoni': '1' } });
    if (!response.ok) {
      showError(response.status === 409 ? 'Album busy or original photos missing.' :
        'Couldn’t submit the album. Check the file types and size, then try again.');
      return;
    }
    if (selected === id) viewer.close();
  } catch {
    showError('Couldn’t reach Paperoni. Check the connection and try again.');
  } finally {
    button.textContent = label;
    button.disabled = false;
    await refresh();
  }
}

$('#options').onclick = () => $('#settings').showModal();
for (const button of document.querySelectorAll('.close')) {
  button.onclick = () => button.closest('dialog').close();
}
$('#pdf').onclick = () => { format = 'pdf'; render(); };
$('#md').onclick = () => { format = 'md'; render(); };
$('#redo').onclick = event => redo(event.currentTarget);
setupUpload(async () => {
  await refresh();
  scrollToLatest();
});

async function poll() {
  await refresh();
  setTimeout(poll, 3000);
}
poll();
