interface PhotoCapabilitiesLike {
    fillLightMode?: string[]
}

interface ImageCaptureWithPhoto {
    getPhotoCapabilities?: () => Promise<PhotoCapabilitiesLike>

    takePhoto(settings?: { fillLightMode?: string }): Promise<Blob>
}

export function setupCamera() {
    let stream: MediaStream | null = null
    let sessionId = 0
    let facingMode = 'environment'
    let preferredBackDeviceId: string | null = null
    let photoFlashSupported = false
    let torchApplied = false
    let torchOn = false

    function hasLiveCamera() {
        return Boolean(navigator.mediaDevices && typeof navigator.mediaDevices.getUserMedia === 'function')
    }

    function detectTorch(mediaStream: MediaStream | null) {
        const track = mediaStream?.getVideoTracks()[0]
        if (!track || typeof track.getCapabilities !== 'function') return false
        try {
            const caps = track.getCapabilities() as MediaTrackCapabilities & { torch?: boolean }
            return Boolean(caps?.torch)
        } catch {
            return false
        }
    }

    async function detectPhotoFlash(mediaStream: MediaStream | null) {
        const track = mediaStream?.getVideoTracks()[0]
        if (!track || typeof window.ImageCapture !== 'function') return false
        try {
            const cap = new window.ImageCapture(track) as unknown as ImageCaptureWithPhoto
            if (typeof cap.getPhotoCapabilities !== 'function') return false
            const photoCaps = await cap.getPhotoCapabilities()
            return Boolean(photoCaps?.fillLightMode?.includes('flash'))
        } catch {
            return false
        }
    }

    async function applyTorchConstraint(track: MediaStreamTrack, enabled: boolean) {
        if (typeof track.applyConstraints !== 'function') return false
        try {
            await track.applyConstraints({
                advanced: [{torch: enabled} as MediaTrackConstraintSet],
            })
            return true
        } catch {
            try {
                await track.applyConstraints({torch: enabled} as unknown as MediaTrackConstraints)
                return true
            } catch {
                return false
            }
        }
    }

    function videoConstraintsFor(deviceId?: string | null): MediaTrackConstraints {
        const base: MediaTrackConstraints = {
            width: {ideal: 2560},
            height: {ideal: 1920},
        }
        if (deviceId) {
            return {...base, deviceId: {exact: deviceId}}
        }
        return {...base, facingMode: {ideal: facingMode}}
    }

    function scoreBackCamera(device: MediaDeviceInfo) {
        const label = (device.label || '').toLowerCase()
        let score = 0
        if (/back|rear|environment/.test(label)) score += 20
        if (/camera2\s*0\b|camera\s*0\b|\bmain\b/.test(label)) score += 15
        if (/ultra|wide|tele|macro|depth|ir|bokeh/.test(label)) score -= 12
        return score
    }

    function stop(videoEl: HTMLVideoElement) {
        sessionId++
        if (stream) {
            stream.getTracks().forEach((track) => track.stop())
            stream = null
        }
        photoFlashSupported = false
        torchApplied = false
        torchOn = false
        if (videoEl) {
            videoEl.srcObject = null
        }
    }

    async function start(
        videoEl: HTMLVideoElement,
        explicitDeviceId?: string | null,
        allowBetterProbe = true,
    ): Promise<boolean> {
        stop(videoEl)
        const session = sessionId
        if (!hasLiveCamera() || !videoEl) return false
        const deviceId = explicitDeviceId ?? (facingMode === 'environment' ? preferredBackDeviceId : null)
        try {
            const nextStream = await navigator.mediaDevices.getUserMedia({
                video: videoConstraintsFor(deviceId),
                audio: false,
            })
            if (session !== sessionId) {
                nextStream.getTracks().forEach((track) => track.stop())
                return false
            }
            stream = nextStream
            videoEl.srcObject = stream
            await videoEl.play()
            if (session !== sessionId) {
                stop(videoEl)
                return false
            }
            const torchSupported = detectTorch(stream)
            if (
                allowBetterProbe &&
                !explicitDeviceId &&
                facingMode === 'environment' &&
                !torchSupported &&
                typeof navigator.mediaDevices?.enumerateDevices === 'function'
            ) {
                const currentId = stream.getVideoTracks()[0]?.getSettings?.().deviceId
                const devices = await navigator.mediaDevices.enumerateDevices().catch(() => [])
                if (session !== sessionId) return false
                const currentDev = devices.find((d) => d.kind === 'videoinput' && d.deviceId === currentId)
                const currentScore = currentDev ? scoreBackCamera(currentDev) : 0
                const better = devices
                    .filter((d) => d.kind === 'videoinput' && d.deviceId && d.deviceId !== currentId)
                    .filter((d) => !/front|user|selfie/i.test(d.label || ''))
                    .sort((a, b) => scoreBackCamera(b) - scoreBackCamera(a))[0]
                if (better && scoreBackCamera(better) > currentScore) {
                    preferredBackDeviceId = better.deviceId
                    return start(videoEl, better.deviceId, false)
                }
            }
            if (torchSupported && facingMode === 'environment') {
                const activeId = stream.getVideoTracks()[0]?.getSettings?.().deviceId
                if (activeId) preferredBackDeviceId = activeId
            }
            photoFlashSupported = false
            torchApplied = false
            torchOn = false
            const activeStream = stream
            void detectPhotoFlash(activeStream).then((supported) => {
                if (stream === activeStream) photoFlashSupported = supported
            })
            return true
        } catch {
            if (session !== sessionId) return false
            if (deviceId) {
                preferredBackDeviceId = null
                return start(videoEl, null, false)
            }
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

    async function detectTorchWithRetry(mediaStream: MediaStream | null) {
        if (detectTorch(mediaStream)) return true
        await new Promise((resolve) => setTimeout(resolve, 150))
        return detectTorch(mediaStream)
    }

    async function switchToTorchCamera(videoEl: HTMLVideoElement) {
        if (facingMode !== 'environment' || typeof navigator.mediaDevices?.enumerateDevices !== 'function') {
            return false
        }
        const currentId = stream?.getVideoTracks()[0]?.getSettings?.().deviceId
        const devices = await navigator.mediaDevices.enumerateDevices().catch(() => [])
        const candidates = devices
            .filter((d) => d.kind === 'videoinput' && d.deviceId && d.deviceId !== currentId)
            .filter((d) => !/front|user|selfie/i.test(d.label || ''))
            .sort((a, b) => scoreBackCamera(b) - scoreBackCamera(a))

        if (!candidates.length) return false

        // Release active rear lens first (Android Camera2 HAL often rejects opening two rear lenses at once).
        stop(videoEl)
        const session = sessionId

        for (const candidate of candidates) {
            if (session !== sessionId) return false
            let candidateStream: MediaStream | null = null
            try {
                candidateStream = await navigator.mediaDevices.getUserMedia({
                    video: videoConstraintsFor(candidate.deviceId),
                    audio: false,
                })
                if (session !== sessionId) {
                    candidateStream.getTracks().forEach((t) => t.stop())
                    return false
                }
                const track = candidateStream.getVideoTracks()[0]
                if (!track) {
                    candidateStream.getTracks().forEach((t) => t.stop())
                    continue
                }
                // Attach and play so Android Camera2 initializes capabilities before querying torch.
                videoEl.srcObject = candidateStream
                await videoEl.play().catch(() => {
                })
                const canTorch = await detectTorchWithRetry(candidateStream)
                if (session !== sessionId) {
                    videoEl.srcObject = null
                    candidateStream.getTracks().forEach((t) => t.stop())
                    return false
                }
                if (canTorch && (await applyTorchConstraint(track, true))) {
                    if (session !== sessionId) {
                        videoEl.srcObject = null
                        candidateStream.getTracks().forEach((t) => t.stop())
                        return false
                    }
                    stream = candidateStream
                    preferredBackDeviceId = candidate.deviceId
                    torchApplied = true
                    torchOn = true
                    return true
                }
                videoEl.srcObject = null
                candidateStream.getTracks().forEach((t) => t.stop())
            } catch {
                videoEl.srcObject = null
                candidateStream?.getTracks().forEach((t) => t.stop())
            }
        }

        if (session !== sessionId) return false
        // Restore original camera if no alternate rear lens supported torch.
        await start(videoEl, currentId || null, false)
        return false
    }

    async function toggleTorch(videoEl: HTMLVideoElement) {
        const track = stream?.getVideoTracks()[0]
        if (!track) return false
        const next = !torchOn

        // Turning OFF: try constraint first; if Samsung/Android bug rejects turning off, restart stream to kill LED.
        if (!next) {
            if (torchApplied) {
                const applied = await applyTorchConstraint(track, false)
                const stillOn = Boolean((track.getSettings?.() as MediaTrackSettings & { torch?: boolean })?.torch)
                if (!applied || stillOn) {
                    await start(videoEl)
                }
            }
            torchOn = false
            torchApplied = false
            return true
        }

        // Turning ON: verify the active lens actually exposes torch so a silent no-op advanced constraint doesn't mask a wrong lens.
        const currentCanTorch = await detectTorchWithRetry(stream)
        if (currentCanTorch && (await applyTorchConstraint(track, true))) {
            torchApplied = true
            torchOn = true
            return true
        }

        // Multi-lens Android/Samsung phones: facingMode:"environment" may have picked a lens without torch.
        if (await switchToTorchCamera(videoEl)) {
            return true
        }

        // Fallback to ImageCapture single-shot photo flash if supported.
        if (!photoFlashSupported) {
            photoFlashSupported = await detectPhotoFlash(stream)
        }
        if (photoFlashSupported) {
            torchApplied = false
            torchOn = true
            return true
        }

        torchOn = false
        return false
    }

    async function capture(videoEl: HTMLVideoElement) {
        if (!stream || !videoEl) return null
        let blob = null
        const track = stream.getVideoTracks()[0]
        if (track && typeof window.ImageCapture === 'function') {
            try {
                const cap = new window.ImageCapture(track) as unknown as ImageCaptureWithPhoto
                if (torchOn && !torchApplied && photoFlashSupported) {
                    blob = await cap.takePhoto({fillLightMode: 'flash'})
                } else {
                    blob = await cap.takePhoto()
                }
                if (torchOn && torchApplied) {
                    void applyTorchConstraint(track, true)
                }
            } catch {
                blob = null
            }
        }
        if (!blob) {
            const w = videoEl.videoWidth
            const h = videoEl.videoHeight
            if (!w || !h) return null
            const canvas = document.createElement('canvas')
            canvas.width = w
            canvas.height = h
            canvas.getContext('2d')!.drawImage(videoEl, 0, 0, w, h)
            blob = await new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, 'image/jpeg', 0.92))
        }
        if (!blob) return null
        const ext = blob.type === 'image/png' ? 'png' : 'jpg'
        return new File([blob], 'scan-' + Date.now() + '.' + ext, {type: blob.type || 'image/jpeg'})
    }

    return {
        hasLiveCamera,
        isActive: () => Boolean(stream),
        isTorchOn: () => torchOn,
        start,
        stop,
        flip,
        toggleTorch,
        capture,
    }
}
