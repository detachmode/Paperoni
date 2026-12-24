import { setupUpload } from './upload.js';

const $ = selector => document.querySelector(selector);
const form = $('#upload');
const list = $('#list');
const pdfPages = $('#document');
const article = $('article');
const date = new Intl.DateTimeFormat(undefined, { month: 'short', day: 'numeric', year: 'numeric' });
let albums = [];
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

function drawList() {
  const focus = document.activeElement?.dataset.album;
  list.replaceChildren();
  if (!albums.length) list.textContent = 'No albums yet. Add photos to start.';
  for (const album of albums) {
    const button = document.createElement('button');
    button.dataset.album = album.id;
    button.textContent = title(album);
    const detail = document.createElement('small');
    detail.textContent = date.format(new Date(album.date)) + ' · ' +
      new Date(album.date).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) + ' · ' + album.status;
    if (album.hasPreview && album.version) {
      const thumb = new Image(42, 58);
      thumb.alt = '';
      thumb.loading = 'lazy';
      thumb.src = '/albums/' + album.id + '/pages/1?v=' + album.version;
      button.prepend(thumb);
    }
    button.append(detail);
    button.onclick = () => select(album.id);
    list.append(button);
    if (focus === button.dataset.album) button.focus({ preventScroll: true });
  }
}

function select(id) {
  $('#library').close();
  selected = id;
  $('#skip').checked = false;
  showError();
  render();
  (id === null ? $('#add') : $('#title')).focus({ preventScroll: true });
  window.scrollTo(0, 0);
}

function render() {
  const album = albums.find(item => item.id === selected);
  for (const button of list.children) {
    if (Number(button.dataset.album) === selected) button.setAttribute('aria-current', 'true');
    else button.removeAttribute('aria-current');
  }
  form.hidden = !!album;
  $('#options').hidden = !!album;
  $('#new').textContent = form.classList.contains('filled') ? 'Resume scan' : 'New scan';
  $('#album').hidden = !album;
  if (!album) {
    previewKey = null;
    pdfPages.replaceChildren();
    article.replaceChildren();
    return;
  }
  $('#title').textContent = title(album);
  $('#details').textContent = [
    album.id > 0 ? 'Telegram' : 'Web upload',
    date.format(new Date(album.date)),
    album.pages + (album.pages === 1 ? ' page' : ' pages')
  ].join(' · ');
  const busy = ['Queued', 'Processing'].includes(album.status);
  $('#redo').disabled = $('#skip').disabled = busy || !album.hasImages;
  const messages = {
    Queued: 'Waiting for the worker.',
    Processing: 'Generating PDF and Markdown…',
    Failed: 'Processing failed. Check the Paperoni log and try again.',
    Incomplete: 'The files aren’t ready yet.'
  };
  $('#status').textContent = (messages[album.status] || '') +
    (album.version && album.status !== 'Ready' ? ' Showing the previous result.' : '') +
    (!album.hasImages ? ' Original photos unavailable.' : '');
  $('#preview').hidden = !album.version;
  if (album.version) preview(album);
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
    if (selected !== null && !next.some(a => a.id === selected)) selected = null;
    if (JSON.stringify(next) !== JSON.stringify(albums) || !list.children.length) {
      albums = next;
      drawList();
    }
    render();
  } catch {
    $('#connection').hidden = false;
  }
}

async function redo(button) {
  showError();
  const label = button.textContent;
  button.textContent = 'Queuing…';
  button.disabled = true;
  try {
    const response = await fetch('/albums/' + selected + '/redo?skipCrop=' + $('#skip').checked,
      { method: 'POST', headers: { 'X-Paperoni': '1' } });
    if (!response.ok) {
      showError(response.status === 409 ? 'Album busy or original photos missing.' :
        'Couldn’t submit the album. Check the file types and size, then try again.');
      return;
    }
    $('#skip').checked = false;
  } catch {
    showError('Couldn’t reach Paperoni. Check the connection and try again.');
  } finally {
    button.textContent = label;
    button.disabled = false;
    await refresh();
  }
}

$('#history').onclick = () => $('#library').showModal();
$('#options').onclick = () => $('#settings').showModal();
for (const button of document.querySelectorAll('.close')) {
  button.onclick = () => button.closest('dialog').close();
}
$('#new').onclick = () => select(null);
$('#pdf').onclick = () => { format = 'pdf'; render(); };
$('#md').onclick = () => { format = 'md'; render(); };
$('#redo').onclick = event => redo(event.currentTarget);
setupUpload(async id => {
  selected = id;
  format = 'pdf';
  await refresh();
  select(id);
});

async function poll() {
  await refresh();
  setTimeout(poll, 3000);
}
poll();
