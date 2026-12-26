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
export interface Detection {
  decisionEnabled: boolean
  corners: Point[] | null
  bestPreset: string | null
  presets: Preset[]
}
export interface ScanPage {
  file: File
  url: string
  originalUrl: string
  previewUrl: string | null
  croppedUrl?: string | null
  rotation: number
  cropRev?: number
  cropChosen?: boolean
  full?: boolean
  activePreset?: string | null
  corners?: Point[] | null
  detected?: Point[] | null
  bestPreset?: string | null
  presets?: Preset[]
  detection?: Promise<Detection | null>
  decisionEnabled?: boolean
  aiJob?: AbortController | null
  aiCorners?: Point[] | null
  aiFailed?: boolean
}

// Scanner modules are imported after the studio mounts.
export function element<T extends Element = HTMLElement>(selector: string) {
  const node = document.querySelector<T>(selector)
  if (!node) throw new Error('Missing studio element ' + selector)
  return node
}
