import {QueryClient, queryOptions} from '@tanstack/react-query'

export interface Report {
    stage: string
    message: string
    error: string | null
    durationSeconds: number | null
    steps: { label: string; state: string; durationSeconds: number | null }[]
}

export interface AlbumPageOptions {
    full?: boolean
    corners?: { x: number; y: number }[] | null
}

export interface Album {
    id: number | string
    date: string
    name: string | null
    userInstruction: string
    pages: number
    status: 'Queued' | 'Processing' | 'Ready' | 'Failed' | 'Incomplete'
    hasPreview: boolean
    version: string | null
    hasImages: boolean
    pdfSize: number | null
    photoCount: number
    report: Report | null
    archived: boolean
    hasPdf: boolean
    hasMarkdown: boolean
    keepOriginal?: boolean
    pageOptions?: (AlbumPageOptions | null)[] | null
    isTelegram?: boolean
}

export type CorrectionMode = 'AutoLevels' | 'ShadowNormalized' | 'None'

export interface Config {
    aiMaxPages: number
    summaryModel: string | null
    chatModel: string | null
    correctionMode?: CorrectionMode
    version?: string
    commitSha?: string
}

export interface ChatSource {
    name: string
    albumId?: Album['id']
}

export type Format = 'pdf' | 'md' | 'photos' | 'logs'
export type OpenAlbum = (album: Album, format: Format, trigger: HTMLElement) => void
export type OpenChatDocument = (source: ChatSource, trigger: HTMLElement) => void
export const busy = (a: Album) => a.status === 'Queued' || a.status === 'Processing'

export async function get<T>(url: string, signal: AbortSignal): Promise<T> {
    const response = await fetch(url, {signal})
    if (!response.ok) throw new Error(String(response.status))
    return response.json()
}

export const client = new QueryClient({
    defaultOptions: {queries: {retry: false, refetchOnWindowFocus: true}},
})
export const albumsQuery = queryOptions({
    queryKey: ['albums'],
    staleTime: 500,
    queryFn: ({signal}) => get<Album[]>('/albums', signal),
    refetchInterval: (query) => (query.state.data?.some(busy) ? 1000 : 3000),
})
