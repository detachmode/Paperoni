export function setupCamera() {
  let stream: MediaStream | null = null
  let facingMode = 'environment'

  function hasLiveCamera() {
    return Boolean(navigator.mediaDevices && typeof navigator.mediaDevices.getUserMedia === 'function')
  }

  function stop(videoEl: HTMLVideoElement) {
    if (stream) {
      stream.getTracks().forEach((track) => track.stop())
      stream = null
    }
    if (videoEl) {
      videoEl.srcObject = null
    }
  }

  async function start(videoEl: HTMLVideoElement) {
    stop(videoEl)
    if (!hasLiveCamera() || !videoEl) return false
    try {
      stream = await navigator.mediaDevices.getUserMedia({
        video: {
          facingMode: { ideal: facingMode },
          width: { ideal: 2560 },
          height: { ideal: 1920 },
        },
        audio: false,
      })
      videoEl.srcObject = stream
      await videoEl.play()
      return true
    } catch {
      stop(videoEl)
      return false
    }
  }

  async function flip(videoEl: HTMLVideoElement) {
    facingMode = facingMode === 'environment' ? 'user' : 'environment'
    const ok = await start(videoEl)
    if (!ok) {
      facingMode = facingMode === 'environment' ? 'user' : 'environment'
      return start(videoEl)
    }
    return true
  }

  async function capture(videoEl: HTMLVideoElement) {
    if (!stream || !videoEl) return null
    let blob = null
    const track = stream.getVideoTracks()[0]
    if (track && typeof window.ImageCapture === 'function') {
      try {
        blob = await new window.ImageCapture(track).takePhoto()
      } catch {
        blob = null
      }
    }
    if (!blob) {
      const w = videoEl.videoWidth || 1600
      const h = videoEl.videoHeight || 1200
      const canvas = document.createElement('canvas')
      canvas.width = w
      canvas.height = h
      canvas.getContext('2d')!.drawImage(videoEl, 0, 0, w, h)
      blob = await new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, 'image/jpeg', 0.92))
    }
    if (!blob) return null
    const ext = blob.type === 'image/png' ? 'png' : 'jpg'
    return new File([blob], 'scan-' + Date.now() + '.' + ext, { type: blob.type || 'image/jpeg' })
  }

  return {
    hasLiveCamera,
    isActive: () => Boolean(stream),
    start,
    stop,
    flip,
    capture,
  }
}
