import {lazy, Suspense, useCallback, useEffect, useMemo, useState} from 'react'
import {useQuery} from '@tanstack/react-query'
import {
    type Album,
    albumsQuery,
    busy,
    type ChatSource,
    type Config,
    type Format,
    get,
    type OpenAlbum,
    type OpenChatDocument,
} from './shared/api'
import {dateLabel, dayLabel, monthLabel, title} from './shared/format'
import {t, useLanguage} from './i18n'
import {desktop} from './shared/dialogs'
import {Header} from './shared/components/Header'
import {Thread} from './features/albums/Thread'
import {Settings} from './features/settings/Settings'
import {Studio} from './features/studio/Studio'
import {choose, scan} from './features/studio/scanner'

const Chat = lazy(() => import('./features/chat/Chat'))
const Viewer = lazy(() => import('./features/viewer/Viewer'))

function useSearch(albums: Album[] | undefined, search: string) {
    const language = useLanguage()
    const query = search.trim().toLowerCase()
    const [debounced, setDebounced] = useState('')
    useEffect(() => {
        const timer = setTimeout(() => setDebounced(query), 150)
        return () => clearTimeout(timer)
    }, [query])
    const {data} = useQuery({
        queryKey: ['search', debounced],
        enabled: !!query && debounced === query,
        queryFn: ({signal}) => get<Album['id'][]>('/albums/search?q=' + encodeURIComponent(debounced), signal),
        gcTime: 0,
    })
    return useMemo(() => {
        const all = albums?.slice().reverse() ?? []
        if (!query) return all
        const matches = new Set(query === debounced ? data?.map(String) : [])
        const terms = query.split(/\s+/)
        return all.filter((a) => {
            if (matches.has(String(a.id))) return true
            const source = a.archived ? 'library' : a.isTelegram ? 'telegram' : 'web'
            const text = [
                title(a),
                a.userInstruction,
                a.status,
                a.report?.message,
                dateLabel(a.date),
                monthLabel(a.date),
                dayLabel(a.date),
                source,
            ]
                .join(' ')
                .toLowerCase()
            return terms.every((term) => text.includes(term))
        })
    }, [albums, query, debounced, data, language])
}

type Selection =
    | { kind: 'album'; id: Album['id']; format: Format; trigger: HTMLElement; anchorTop?: number; wasOpen?: boolean }
    | { kind: 'chat'; source: ChatSource; format: 'md'; trigger: HTMLElement }

export function App() {
    useLanguage()
    const {data: albums, isError, refetch} = useQuery(albumsQuery)
    const {data: config} = useQuery({
        queryKey: ['config'],
        queryFn: ({signal}) => get<Config>('/config', signal),
        staleTime: Infinity,
    })
    const [search, setSearch] = useState('')
    const visible = useSearch(albums, search)
    const [chat, setChat] = useState<boolean | null>(null)
    const [selection, select] = useState<Selection | null>(null)
    const album = selection?.kind === 'album' ? albums?.find((a) => a.id === selection.id) : undefined
    const detailOpen = !!selection && (selection.kind === 'chat' || !!album)
    const open = useCallback<OpenAlbum>((album, format, trigger) => {
        if (desktop.matches) setChat((current) => (current === null ? null : false))
        const thread = document.getElementById('thread')
        const section = trigger.closest<HTMLElement>('#thread section[data-id]')
        const anchorTop =
            thread && section ? section.getBoundingClientRect().top - thread.getBoundingClientRect().top : undefined
        const wasOpen = document.querySelector('.workspace')?.getAttribute('data-detail') === 'open'
        select({kind: 'album', id: album.id, format, trigger, anchorTop, wasOpen})
    }, [])
    const openChatDocument = useCallback<OpenChatDocument>((source, trigger) => {
        if (desktop.matches) setChat((current) => (current === null ? null : false))
        select({kind: 'chat', source, format: 'md', trigger})
    }, [])
    useEffect(() => {
        if (selection?.kind === 'album' && !album) select(null)
    }, [album, selection])
    return (
        <div className="shell">
            <Header
                search={search}
                setSearch={setSearch}
                visible={visible.length}
                total={albums?.length ?? 0}
                active={albums?.filter(busy).length ?? 0}
            />
            <div className="workspace" data-detail={detailOpen ? 'open' : undefined}>
                <main className="left-pane">
                    <div className="connection-banner" role="alert" hidden={!isError}>
                        <span>{t('connection.offline')}</span>
                        <button type="button" onClick={() => void refetch()}>
                            {t('connection.retry')}
                        </button>
                    </div>
                    <Thread
                        visible={visible}
                        loading={!albums}
                        onOpen={open}
                        selected={album?.id}
                        reveal={selection?.kind === 'album' && album ? selection : null}
                        filtered={!!search.trim() && !!albums?.length}
                        reset={() => {
                            setSearch('')
                            document.getElementById('searchInput')?.focus()
                        }}
                    />
                    <Studio/>
                    <Settings config={config}/>
                    {chat !== null && (
                        <Suspense fallback={null}>
                            <Chat
                                open={chat}
                                close={() => setChat(false)}
                                albums={albums ?? []}
                                model={config?.chatModel}
                                onOpen={open}
                                onOpenDocument={openChatDocument}
                            />
                        </Suspense>
                    )}
                </main>
                <aside className="detail-pane" aria-label={t('detail.aria')}>
                    {detailOpen && (
                        <Suspense fallback={<p role="status">{t('thread.loading')}</p>}>
                            <Viewer
                                key={
                                    selection.kind === 'album'
                                        ? album!.id
                                        : 'chat:' + selection.source.name + ':' + (selection.source.albumId ?? '')
                                }
                                album={album}
                                chatDocument={selection.kind === 'chat' ? selection.source : undefined}
                                selection={selection}
                                close={() => select(null)}
                            />
                        </Suspense>
                    )}
                </aside>
            </div>
            <footer className="composer-dock">
                <div className="composer-inner">
                    <input id="files" onChange={choose} type="file" multiple hidden
                           accept="image/jpeg,image/png,image/webp"/>
                    <input
                        id="camera"
                        onChange={choose}
                        type="file"
                        hidden
                        accept="image/jpeg,image/png,image/webp"
                        capture="environment"
                    />
                    <p id="fileError" className="inline-alert" role="alert" hidden></p>
                    <div className="composer-actions" role="group" aria-label={t('composer.actionsAria')}>
                        <div className="scan-group" role="group" aria-label={t('composer.scanGroupAria')}>
                            <button
                                type="button"
                                id="add"
                                onClick={() => document.getElementById('files')?.click()}
                                className="add-btn"
                                aria-label={t('composer.addImagesAria')}
                                title={t('composer.addImagesTitle')}
                            >
                                <svg viewBox="0 0 24 24" aria-hidden="true">
                                    <rect x="3.5" y="4.5" width="17" height="15" rx="2.5"/>
                                    <circle cx="8.5" cy="9.5" r="1.5"/>
                                    <path d="m20.5 15.5-5-5-6 6-2.5-2.5-3.5 3.5"/>
                                </svg>
                            </button>
                            <button
                                type="button"
                                id="take"
                                onClick={(e) => scan(e.currentTarget)}
                                className="primary shoot-launch-btn"
                                aria-label={t('composer.shootPhotos')}
                                title={t('composer.shootPhotos')}
                            >
                                <svg viewBox="0 0 24 24" aria-hidden="true">
                                    <path
                                        d="M3 9a2 2 0 0 1 2-2h2.6l1.7-2.5h5.4L16.4 7H19a2 2 0 0 1 2 2v8.5a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Z"/>
                                    <circle cx="12" cy="13" r="3.6"/>
                                </svg>
                                <span>{t('composer.scan')}</span>
                            </button>
                        </div>
                        <span className="dock-divider" aria-hidden="true"></span>
                        <button type="button" id="aiChatBtn" onClick={() => setChat(true)} className="ai-launch-btn">
                            <svg viewBox="0 0 24 24" aria-hidden="true">
                                <path
                                    d="M4.5 6.5A2.5 2.5 0 0 1 7 4h10a2.5 2.5 0 0 1 2.5 2.5v7A2.5 2.5 0 0 1 17 16H9.5L5 20v-4A2.5 2.5 0 0 1 4.5 13.5Z"/>
                                <path d="M12 7.5 13 9.8l2.3 1-2.3 1-1 2.3-1-2.3-2.3-1 2.3-1Z"/>
                            </svg>
                            <span>{t('composer.askAi')}</span>
                        </button>
                    </div>
                </div>
            </footer>
        </div>
    )
}
