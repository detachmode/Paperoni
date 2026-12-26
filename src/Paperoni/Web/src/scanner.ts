import type { Album } from './api'
import { albumsQuery, client } from './api'
import { t } from './i18n'
import { useEffect, useState, type ChangeEvent } from 'react'

type Scanner = ReturnType<typeof import('./upload').setupUpload>
let scanner: Promise<Scanner> | undefined
function load() {
  return (scanner ??= import('./upload')
    .then(({ setupUpload }) =>
      setupUpload(async () => {
        await client.invalidateQueries({ queryKey: albumsQuery.queryKey })
        requestAnimationFrame(scrollToLatest)
      }),
    )
    .catch((error) => {
      scanner = undefined
      throw error
    }))
}
export function scrollToLatest() {
  const thread = document.getElementById('thread')
  if (thread) thread.scrollTop = thread.scrollHeight
}
function failed() {
  const error = document.getElementById('fileError')!
  error.hidden = false
  error.textContent = t('studio.errorOpen')
}
export function onRedo(album: Album, trigger: HTMLElement) {
  void load()
    .then((s) => s.openRedo(album, trigger))
    .catch(failed)
}
export function scan(trigger: HTMLElement) {
  if (!navigator.mediaDevices?.getUserMedia) {
    document.getElementById('camera')?.click()
    return
  }
  void load()
    .then((s) => s.launchCamera(trigger))
    .catch(failed)
}
export function choose(event: ChangeEvent<HTMLInputElement>) {
  const input = event.currentTarget
  const files = Array.from(input.files ?? [])
  input.value = ''
  const trigger = document.getElementById(input.id === 'camera' ? 'take' : 'add')
  if (files.length)
    void load()
      .then((s) => s.stage(files, trigger))
      .catch(failed)
}
const autoKey = 'paperoni-auto-ai-edges'
export function autoEnabled() {
  try {
    return localStorage.getItem(autoKey) === 'on'
  } catch {
    return false
  }
}
export function setAuto(enabled: boolean) {
  try {
    localStorage.setItem(autoKey, enabled ? 'on' : 'off')
  } catch {}
  void scanner?.then((s) => s.syncAutomaticCrops()).catch(failed)
}
export function useDrop() {
  const [dragging, setDragging] = useState(false)
  useEffect(() => {
    let depth = 0
    const controller = new AbortController()
    function drag(event: DragEvent) {
      if (!event.dataTransfer?.types.includes('Files')) return
      event.preventDefault()
      if (event.type === 'dragenter') depth++
      if (event.type === 'dragleave') depth = Math.max(0, depth - 1)
      if (event.type === 'drop') {
        depth = 0
        const files = Array.from(event.dataTransfer.files)
        if (files.length)
          void load()
            .then((s) => s.stage(files, null))
            .catch(failed)
      }
      setDragging(depth > 0)
    }
    for (const type of ['dragenter', 'dragover', 'dragleave', 'drop'] as const)
      document.addEventListener(type, drag, { signal: controller.signal })
    return () => controller.abort()
  }, [])
  return dragging
}
