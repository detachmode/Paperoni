const $ = selector => document.querySelector(selector);
const stage = $('#stage');
const box = $('#image');
const photo = $('#image img');
const lens = $('canvas');
const handles = Array.from(box.querySelectorAll('button'));
const clamp = value => Math.max(0, Math.min(1, value));
const fullPage = [{ x: 0, y: 0 }, { x: 1, y: 0 }, { x: 1, y: 1 }, { x: 0, y: 1 }];

function valid(points) {
  const edge = (a, b) => Math.hypot((a.x - b.x) * photo.naturalWidth, (a.y - b.y) * photo.naturalHeight);
  const [a, b, c, d] = points;
  if (Math.max(edge(a, b), edge(d, c)) < 201 || Math.max(edge(a, d), edge(b, c)) < 201) return false;
  return points.every((p, index) => {
    const q = points[(index + 1) % 4];
    const r = points[(index + 2) % 4];
    return (q.x - p.x) * (r.y - p.y) > (q.y - p.y) * (r.x - p.x);
  });
}

function draw(points) {
  const path = points.map(p => p.x + ',' + p.y).join(' ');
  $('#image polygon').setAttribute('points', path);
  $('#image path').setAttribute('d', 'M0 0H1V1H0Z M' + path + 'Z');
  handles.forEach((handle, i) => {
    handle.style.left = points[i].x * 100 + '%';
    handle.style.top = points[i].y * 100 + '%';
  });
}

function magnify(point) {
  const ctx = lens.getContext('2d');
  const radius = photo.naturalWidth / box.clientWidth * 25;
  ctx.fillStyle = '#171619';
  ctx.fillRect(0, 0, 220, 220);
  ctx.drawImage(photo, point.x * photo.naturalWidth - radius, point.y * photo.naturalHeight - radius,
    radius * 2, radius * 2, 0, 0, 220, 220);
  ctx.fillStyle = '#101215';
  ctx.fillRect(108, 0, 4, 220);
  ctx.fillRect(0, 108, 220, 4);
  ctx.fillStyle = '#aeed4c';
  ctx.fillRect(109, 0, 2, 220);
  ctx.fillRect(0, 109, 220, 2);
  lens.classList.toggle('right', point.x < .5);
  lens.hidden = false;
}

let revision = 0;
const observer = new ResizeObserver(() => {
  if (!photo.naturalWidth || !stage.clientWidth) return;
  const scale = Math.min((stage.clientWidth - 52) / photo.naturalWidth, (stage.clientHeight - 52) / photo.naturalHeight);
  box.style.width = scale * photo.naturalWidth + 'px';
  box.style.height = scale * photo.naturalHeight + 'px';
});

export async function showPage(page, skip) {
  const request = ++revision;
  observer.disconnect();
  lens.hidden = true;
  box.hidden = true;
  $('#guide').textContent = '';
  if (!page) {
    photo.removeAttribute('src');
    return;
  }
  $('#crop').disabled = $('#resetCrop').disabled = true;
  box.classList.add('original');
  photo.src = page.url;
  try {
    await photo.decode();
  } catch {
    return;
  }
  if (request !== revision) return;
  box.hidden = false;
  observer.observe(stage);
  $('#crop').setAttribute('aria-pressed', !skip && !page.full);
  $('#crop').disabled = skip;
  if (skip || page.full) {
    $('#guide').textContent = skip ? 'Full pages enabled in settings' : 'Full page';
    return;
  }
  if (page.detected === undefined) {
    $('#guide').textContent = 'Finding edges…';
    page.detection ??= detect(page.file);
    page.detected = await page.detection;
    if (request !== revision) return;
  }
  const initial = page.detected && valid(page.detected) ? page.detected : fullPage;
  let points = page.corners || initial;
  if (!valid(points)) {
    $('#guide').textContent = 'Photo too small to crop';
    return;
  }
  box.classList.remove('original');
  draw(points);
  $('#guide').textContent = page.corners ? 'Crop adjusted' : 'Drag corners to adjust the crop';
  $('#resetCrop').disabled = !page.corners;
  $('#resetCrop').onclick = () => {
    points = initial;
    page.corners = null;
    $('#resetCrop').disabled = true;
    $('#guide').textContent = 'Drag corners to adjust the crop';
    draw(points);
  };
  handles.forEach((handle, i) => {
    function move(x, y) {
      const next = points.slice();
      next[i] = { x: clamp(x), y: clamp(y) };
      if (valid(next)) {
        points = next;
        page.corners = next;
        $('#resetCrop').disabled = false;
        $('#guide').textContent = 'Crop adjusted';
        draw(points);
      }
    }
    handle.onpointerdown = event => {
      const rect = box.getBoundingClientRect();
      const start = points[i];
      handle.setPointerCapture(event.pointerId);
      magnify(start);
      handle.onpointermove = drag => {
        move(start.x + (drag.clientX - event.clientX) / rect.width,
          start.y + (drag.clientY - event.clientY) / rect.height);
        magnify(points[i]);
      };
    };
    handle.onlostpointercapture = () => {
      handle.onpointermove = null;
      lens.hidden = true;
    };
    handle.onkeydown = event => {
      const delta = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] }[event.key];
      if (!delta) return;
      event.preventDefault();
      move(points[i].x + delta[0] / box.clientWidth, points[i].y + delta[1] / box.clientHeight);
    };
  });
}

async function detect(file) {
  try {
    const response = await fetch('/corners', {
      method: 'POST', body: file, headers: { 'X-Paperoni': '1' }
    });
    if (response.ok) return (await response.json()).corners;
  } catch {
    // Keep manual adjustment available when detection is offline.
  }
  return null;
}
