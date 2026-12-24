import { showPage } from './corners.js';

const $ = selector => document.querySelector(selector);
const form = $('#upload');
const editor = $('#editor');
const pages = [];
let index = 0;
let busy = false;

function message(text = '') {
  $('#fileError').textContent = text;
  $('#fileError').hidden = !text;
}

function lock(value) {
  busy = value;
  for (const selector of ['#add', '#take', '#options']) {
    $(selector).disabled = busy;
  }
  $('#generate').disabled = busy || !pages.length;
  $('#caption').readOnly = busy;
  $('#draft').inert = $('#image').inert = busy;
}

function selectPage(position) {
  index = position;
  const page = pages[index];
  for (const [i, thumb] of Array.from($('#pages').children).entries()) {
    thumb.setAttribute('aria-pressed', i === index);
    if (i === index && !editor.open) thumb.scrollIntoView({ block: 'nearest', inline: 'nearest' });
  }
  $('#summary').textContent = 'Page ' + (index + 1) + ' of ' + pages.length;
  $('#earlier').disabled = !index;
  $('#later').disabled = index >= pages.length - 1;
  if (editor.open) showPage(page, form.elements.skipCrop.checked);
}

function renderPages() {
  const count = pages.length;
  form.classList.toggle('filled', count > 0);
  $('#draft').hidden = !count;
  $('#generate').disabled = busy || !count;
  $('#pages').replaceChildren();
  pages.forEach((page, i) => {
    const thumb = document.createElement('button');
    thumb.type = 'button';
    thumb.setAttribute('aria-label', 'Edit page ' + (i + 1));
    const image = new Image(50, 64);
    image.src = page.url;
    image.alt = '';
    thumb.append(image);
    thumb.onclick = () => {
      editor.showModal();
      selectPage(i);
    };
    thumb.onkeydown = event => {
      if (!['ArrowLeft', 'ArrowRight'].includes(event.key)) return;
      const to = i + (event.key === 'ArrowLeft' ? -1 : 1);
      if (!pages[to]) return;
      event.preventDefault();
      if (event.altKey) move(to);
      else selectPage(to);
      $('#pages').children[to].focus();
    };
    thumb.draggable = true;
    image.draggable = false;
    thumb.ondragstart = event => event.dataTransfer.setData('text/plain', String(i));
    thumb.ondrop = event => {
      if (event.dataTransfer.files.length) return;
      event.preventDefault();
      const from = event.dataTransfer.getData('text/plain');
      if (!from || !pages[Number(from)]) return;
      index = Number(from);
      move(i);
    };
    $('#pages').append(thumb);
  });
  selectPage(index);
}

function move(to) {
  if (!pages[to]) return;
  pages.splice(to, 0, pages.splice(index, 1)[0]);
  index = to;
  renderPages();
}

async function add(files) {
  if (!files.length || busy) return;
  message();
  const bytes = pages.reduce((sum, page) => sum + page.file.size, 0);
  if (pages.length + files.length > 20 || bytes + files.reduce((sum, f) => sum + f.size, 0) > 29980000) {
    message('Choose fewer photos. The limit is 20 pages and 30 MB per album.');
    return;
  }
  lock(true);
  $('#uploadStatus').textContent = 'Reading photos…';
  const added = [];
  try {
    for (const file of files) {
      if (!['image/jpeg', 'image/png'].includes(file.type)) throw new Error();
      const url = URL.createObjectURL(file);
      added.push({ file, url });
      const image = new Image();
      image.src = url;
      await image.decode();
    }
    index = pages.length;
    pages.push(...added);
    renderPages();
  } catch {
    added.forEach(page => URL.revokeObjectURL(page.url));
    message('Couldn’t open these photos. Choose JPEG or PNG files.');
  } finally {
    $('#uploadStatus').textContent = '';
    lock(false);
  }
}

function upload(body) {
  return new Promise((resolve, reject) => {
    const request = new XMLHttpRequest();
    request.open('POST', '/albums');
    request.setRequestHeader('X-Paperoni', '1');
    request.responseType = 'json';
    request.upload.onprogress = event => {
      if (event.lengthComputable) {
        $('#uploadStatus').textContent = 'Uploading ' + Math.round(100 * event.loaded / event.total) + '%';
      }
    };
    request.onerror = reject;
    request.onload = () => request.status === 202 ? resolve(request.response.id) : reject();
    request.send(body);
  });
}

export function setupUpload(onUploaded) {
  editor.onclose = () => showPage(null);
  $('#add').onclick = () => $('#files').click();
  $('#take').onclick = () => $('#camera').click();
  $('#caption').onkeydown = event => {
    if (event.key === 'Enter' && !event.isComposing) {
      event.preventDefault();
      event.currentTarget.blur();
    }
  };
  for (const input of [$('#files'), $('#camera')]) {
    input.onchange = () => {
      const files = Array.from(input.files);
      input.value = '';
      add(files);
    };
  }
  document.ondragover = event => {
    event.preventDefault();
    if (event.dataTransfer.types.includes('Files')) form.classList.add('over');
  };
  document.ondragleave = event => {
    if (!form.contains(event.relatedTarget)) form.classList.remove('over');
  };
  document.ondrop = event => {
    event.preventDefault();
    form.classList.remove('over');
    add(Array.from(event.dataTransfer.files));
  };
  $('#earlier').onclick = () => move(index - 1);
  $('#later').onclick = () => move(index + 1);
  $('#crop').onclick = () => {
    pages[index].full = !pages[index].full;
    selectPage(index);
  };
  $('#remove').onclick = () => {
    message();
    editor.close();
    URL.revokeObjectURL(pages[index].url);
    pages.splice(index, 1);
    index = Math.max(0, Math.min(index, pages.length - 1));
    renderPages();
    ($('#pages').children[index] || $('#add')).focus();
  };
  form.elements.skipCrop.onchange = () => selectPage(index);
  form.onsubmit = async event => {
    event.preventDefault();
    if (!pages.length || busy) return;
    const body = new FormData(form);
    pages.forEach((page, i) => {
      body.append('files', page.file, page.file.type === 'image/png' ? 'page.png' : 'page.jpg');
      if (page.full) body.append('full' + i, 'true');
      if (page.corners) body.append('corners' + i, JSON.stringify(page.corners));
    });
    message();
    lock(true);
    $('#uploadStatus').textContent = 'Uploading…';
    let id;
    try {
      id = await upload(body);
    } catch {
      message('Upload failed. Your pages are still here. Check your connection and try again.');
      return;
    } finally {
      $('#uploadStatus').textContent = '';
      lock(false);
    }
    pages.splice(0).forEach(page => URL.revokeObjectURL(page.url));
    index = 0;
    form.reset();
    renderPages();
    await onUploaded(id);
  };
}
