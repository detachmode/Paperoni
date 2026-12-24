const $ = selector => document.querySelector(selector);
const form = $('#upload');
const list = $('#list');
const frame = $('iframe');
const article = $('article');
const date = new Intl.DateTimeFormat(undefined, { month: 'short', day: 'numeric', year: 'numeric' });
let albums = [];
let selected;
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
    detail.textContent = date.format(new Date(album.date)) + ' · ' + album.status;
    button.append(detail);
    button.onclick = () => select(album.id);
    list.append(button);
    if (focus === button.dataset.album) button.focus({ preventScroll: true });
  }
}

function select(id) {
  selected = id;
  $('#skip').checked = false;
  showError();
  render();
  (id === null ? $('#files') : $('#title')).focus();
}

function render() {
  const album = albums.find(item => item.id === selected);
  for (const button of list.children) {
    if (Number(button.dataset.album) === selected) button.setAttribute('aria-current', 'true');
    else button.removeAttribute('aria-current');
  }
  form.hidden = !!album;
  $('#album').hidden = !album;
  if (!album) {
    previewKey = null;
    frame.removeAttribute('src');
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
  frame.hidden = !pdf;
  article.hidden = pdf;
  if (pdf) {
    frame.src = key + '#toolbar=0&view=Fit';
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
    const firstArrival = !albums.length && next.length && !$('#files').files.length && !$('#caption').value;
    if (selected === undefined || firstArrival || (selected !== null && !next.some(a => a.id === selected))) {
      selected = next[0]?.id ?? null;
      $('#skip').checked = false;
    }
    if (JSON.stringify(next) !== JSON.stringify(albums) || !list.children.length) {
      albums = next;
      drawList();
    }
    render();
  } catch {
    $('#connection').hidden = false;
  }
}

async function submit(path, body, button) {
  showError();
  const label = button.textContent;
  button.textContent = body ? 'Uploading…' : 'Queuing…';
  button.disabled = true;
  try {
    const response = await fetch(path, { method: 'POST', headers: { 'X-Paperoni': '1' }, body });
    if (!response.ok) {
      showError(response.status === 409 ? 'Album busy or original photos missing.' :
        'Couldn’t submit the album. Check the file types and size, then try again.');
      return;
    }
    if (body) {
      selected = (await response.json()).id;
      form.reset();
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

$('#new').onclick = () => select(null);
$('#pdf').onclick = () => { format = 'pdf'; render(); };
$('#md').onclick = () => { format = 'md'; render(); };
$('#redo').onclick = event => submit('/albums/' + selected + '/redo?skipCrop=' + $('#skip').checked,
  null, event.currentTarget);
form.onsubmit = event => {
  event.preventDefault();
  const files = Array.from($('#files').files);
  if (files.length > 20 || files.reduce((total, file) => total + file.size, 0) >= 30000000) {
    showError('Select up to 20 photos under 30 MB total.');
    return;
  }
  submit('/albums', new FormData(form), form.querySelector('button'));
};

async function poll() {
  await refresh();
  setTimeout(poll, 3000);
}
poll();
