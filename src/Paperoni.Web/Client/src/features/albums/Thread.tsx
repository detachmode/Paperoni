import {Fragment, useLayoutEffect, useRef, useState} from 'react'
import {t} from '../../i18n'
import type {Album, OpenAlbum} from '../../shared/api'
import {monthLabel} from '../../shared/format'
import {AlbumCard} from './AlbumCard'
import {scrollToLatest, useDrop} from '../studio/scanner'

interface Props {
    visible: Album[]
    selected?: Album['id']
    loading: boolean
    filtered: boolean
    reset: () => void
    onOpen: OpenAlbum
}

export function Thread({visible, selected, loading, filtered, reset, onOpen}: Props) {
    const dragging = useDrop()
    const thread = useRef<HTMLDivElement>(null)
    const [following, setFollowing] = useState(true)
    const anchor = useRef<{ id: string | undefined; top: number } | null>(null)

    function track() {
        const el = thread.current!
        const near = el.scrollHeight - el.scrollTop - el.clientHeight < 40
        setFollowing(near)
        const top = el.getBoundingClientRect().top
        const item =
            !near && Array.from(el.querySelectorAll('section')).find((s) => s.getBoundingClientRect().bottom > top)
        anchor.current = item ? {id: item.dataset.id, top: item.getBoundingClientRect().top} : null
    }

    useLayoutEffect(() => {
        const el = thread.current!
        if (following) {
            scrollToLatest()
        } else {
            if (anchor.current) {
                const item = el.querySelector('section[data-id="' + CSS.escape(String(anchor.current.id)) + '"]')
                if (item) el.scrollTop += item.getBoundingClientRect().top - anchor.current.top
            }
            if (el.scrollHeight - el.scrollTop - el.clientHeight < 40) {
                setFollowing(true)
            }
        }
    }, [visible, following])
    useLayoutEffect(() => {
        const observer = new ResizeObserver(() => {
            if (following) scrollToLatest()
        })
        observer.observe(thread.current!)
        return () => observer.disconnect()
    }, [following])
    return (
        <div id="chat">
            <div className="drop-overlay" hidden={!dragging} aria-hidden="true">
                <div className="drop-card">
                    <svg viewBox="0 0 24 24" aria-hidden="true">
                        <path d="M12 16V4m0 0-4.5 4.5M12 4l4.5 4.5"/>
                        <path d="M4 15v3a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-3"/>
                    </svg>
                    <strong>{t('drop.title')}</strong>
                    <span>{t('drop.subtitle')}</span>
                </div>
            </div>
            <div id="thread" ref={thread} onScroll={track} role="log" tabIndex={0} aria-label={t('thread.aria')}>
                {loading ? (
                    <div className="state-card">
                        <span className="sheet-loader" aria-hidden="true"></span>
                        <p>{t('thread.loading')}</p>
                    </div>
                ) : visible.length ? (
                    visible.map((album, i) => {
                        const month = monthLabel(album.date)
                        return (
                            <Fragment key={album.id}>
                                {(!i || month !== monthLabel(visible[i - 1].date)) && (
                                    <div className="day">
                                        {month}
                                    </div>
                                )}
                                <AlbumCard album={album} selected={album.id === selected} onOpen={onOpen}/>
                            </Fragment>
                        )
                    })
                ) : (
                    <div className="state-card">
                        {filtered ? (
                            <>
                                <h2>{t('empty.filteredTitle')}</h2>
                                <p>{t('empty.filteredNote')}</p>
                                <button className="secondary-btn" onClick={reset}>
                                    {t('empty.clearFilter')}
                                </button>
                            </>
                        ) : (
                            <>
                                <img width="56" height="56" src="/icon.svg" alt=""/>
                                <h2>{t('empty.title')}</h2>
                                <p>{t('empty.note')}</p>
                            </>
                        )}
                    </div>
                )}
            </div>
            <button type="button" id="latest" hidden={following} onClick={scrollToLatest}>
                <span>{t('thread.latest')}</span>
                <svg viewBox="0 0 24 24" aria-hidden="true">
                    <path d="M12 5v14m-6-6 6 6 6-6"/>
                </svg>
            </button>
        </div>
    )
}
