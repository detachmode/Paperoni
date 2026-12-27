const vid = document.getElementById('vid')
const camSelect = document.getElementById('camSelect')
const logEl = document.getElementById('log')
let stream = null

function log(msg, data) {
  const line = data === undefined ? msg : msg + ' ' + JSON.stringify(data, null, 2)
  logEl.textContent = `[${new Date().toLocaleTimeString()}] ${line}\n` + logEl.textContent
}

function stopStream() {
  if (stream) {
    stream.getTracks().forEach((t) => t.stop())
    stream = null
  }
  vid.srcObject = null
}

async function refreshDevices() {
  const devices = (await navigator.mediaDevices.enumerateDevices()).filter((d) => d.kind === 'videoinput')
  const prev = camSelect.value
  camSelect.innerHTML = '<option value="">Default (facingMode: environment)</option>'
  devices.forEach((d, i) => {
    const opt = document.createElement('option')
    opt.value = d.deviceId
    opt.textContent = `[${i}] ${d.label || d.deviceId.slice(0, 12)}`
    camSelect.append(opt)
  })
  if (prev) camSelect.value = prev
  log('Video devices:', devices.map((d, i) => ({ i, label: d.label, id: d.deviceId.slice(0, 10) })))
}

async function start(deviceId) {
  stopStream()
  const video = deviceId
    ? { deviceId: { exact: deviceId } }
    : { facingMode: { ideal: 'environment' } }
  try {
    stream = await navigator.mediaDevices.getUserMedia({ video, audio: false })
    vid.srcObject = stream
    await vid.play()
    const track = stream.getVideoTracks()[0]
    log('Started:', { label: track.label, settings: track.getSettings?.() })
    log('Capabilities:', track.getCapabilities?.() ?? 'not supported')
    if (typeof window.ImageCapture === 'function') {
      try {
        const cap = new window.ImageCapture(track)
        const photoCaps = await cap.getPhotoCapabilities?.()
        log('ImageCapture.getPhotoCapabilities:', photoCaps ?? 'not supported')
      } catch (e) {
        log('ImageCapture.getPhotoCapabilities error:', String(e))
      }
    } else {
      log('ImageCapture: unavailable')
    }
    await refreshDevices()
  } catch (e) {
    log('getUserMedia error:', String(e))
  }
}

document.getElementById('btnStart').onclick = () => start(camSelect.value || null)
document.getElementById('btnStop').onclick = () => {
  stopStream()
  log('Stopped')
}
camSelect.onchange = () => {
  if (stream) start(camSelect.value || null)
}

document.getElementById('btnTorchAdvOn').onclick = async () => {
  const track = stream?.getVideoTracks()[0]
  if (!track) return log('No active track')
  try {
    await track.applyConstraints({ advanced: [{ torch: true }] })
    log('advanced torch:true resolved. settings:', track.getSettings?.())
  } catch (e) {
    log('advanced torch:true ERROR:', String(e))
  }
}

document.getElementById('btnTorchAdvOff').onclick = async () => {
  const track = stream?.getVideoTracks()[0]
  if (!track) return log('No active track')
  try {
    await track.applyConstraints({ advanced: [{ torch: false }] })
    log('advanced torch:false resolved. settings:', track.getSettings?.())
  } catch (e) {
    log('advanced torch:false ERROR:', String(e))
  }
}

document.getElementById('btnTorchTopOn').onclick = async () => {
  const track = stream?.getVideoTracks()[0]
  if (!track) return log('No active track')
  try {
    await track.applyConstraints({ torch: true })
    log('top-level torch:true resolved. settings:', track.getSettings?.())
  } catch (e) {
    log('top-level torch:true ERROR:', String(e))
  }
}

document.getElementById('btnTakeFlash').onclick = async () => {
  const track = stream?.getVideoTracks()[0]
  if (!track) return log('No active track')
  if (typeof window.ImageCapture !== 'function') return log('ImageCapture not supported')
  try {
    const blob = await new window.ImageCapture(track).takePhoto({ fillLightMode: 'flash' })
    log('takePhoto({ fillLightMode: "flash" }) OK, bytes:', blob.size)
  } catch (e) {
    log('takePhoto({ fillLightMode: "flash" }) ERROR:', String(e))
  }
}

document.getElementById('btnProbeAll').onclick = async () => {
  if (!stream) await start(null)
  const devices = (await navigator.mediaDevices.enumerateDevices()).filter((d) => d.kind === 'videoinput')
  stopStream()
  for (const d of devices) {
    try {
      const s = await navigator.mediaDevices.getUserMedia({ video: { deviceId: { exact: d.deviceId } }, audio: false })
      vid.srcObject = s
      await vid.play().catch(() => {})
      await new Promise((r) => setTimeout(r, 150))
      const t = s.getVideoTracks()[0]
      const caps = t.getCapabilities?.() || {}
      let fillLight = null
      if (typeof window.ImageCapture === 'function') {
        try {
          fillLight = (await new window.ImageCapture(t).getPhotoCapabilities?.())?.fillLightMode ?? null
        } catch {}
      }
      log(`Probe "${d.label}"`, { torch: caps.torch, fillLight, facingMode: caps.facingMode })
      s.getTracks().forEach((tr) => tr.stop())
      vid.srcObject = null
    } catch (e) {
      log(`Probe "${d.label}" ERROR:`, String(e))
    }
  }
}
