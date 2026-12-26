export interface Point {
  x: number
  y: number
}
export interface Preset {
  id: string
  label: string
  cropPercent: number
  recommended: boolean
  corners: Point[] | null
}
export interface ScanPage {
  id: string
  bytes: number
  rotation: number
  full: boolean
  corners: Point[] | null
  detected: Point[] | null
  bestPreset: string | null
  activePreset: string | null
  presets: Preset[]
  previewUrl: string
  sourceUrl: string
}
export interface DraftResponse {
  draftId: string
  redoAlbumId: number | null
  caption: string | null
  keepOriginal: boolean
  pages: ScanPage[]
}

// Scanner modules are imported after the studio mounts.
export function element<T extends Element = HTMLElement>(selector: string) {
  const node = document.querySelector<T>(selector)
  if (!node) throw new Error('Missing studio element ' + selector)
  return node
}
