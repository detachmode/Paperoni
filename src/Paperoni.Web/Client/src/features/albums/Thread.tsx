import {Fragment, useLayoutEffect, useRef, useState} from 'react'
import {t} from '../../i18n'
import type {Album, OpenAlbum} from '../../shared/api'
import {desktop} from '../../shared/dialogs'
import {monthLabel} from '../../shared/format'
import {AlbumCard} from './AlbumCard'
import {scrollToLatest, useDrop} from '../studio/scanner'

interface RevealTarget {
    id: Album['id']
    anchorTop?: number
    wasOpen?: boolean
}

interface Props {
    visible: Album[]
    selected?: Album['id']
    reveal?: RevealTarget | null
    loading: boolean
    filtered: boolean
    reset: () => void
    onOpen: OpenAlbum
}

export function Thread({visible, selected, reveal, loading, filtered, reset, onOpen}: Props) {
    const dragging = useDrop()
    const thread = useRef<HTMLDivElement>(null)
    const [following, setFollowing] = useState(true)
    const followingRef = useRef(true)
    const anchor = useRef<{ id: string; offset: number } | null>(null)
    const lastWidth = useRef(0)
    const skipNextResize = useRef(false)

    function syncState(el: HTMLDivElement, preferredAnchorId?: string) {
        const near = el.scrollHeight - el.scrollTop - el.clientHeight < 40
        followingRef.current = near
        setFollowing(near)
        if (near) {
            anchor.current = null
            return
        }
        const threadRect = el.getBoundingClientRect()
        let item: HTMLElement | null = null
        if (preferredAnchorId != null) {
            const candidate = el.querySelector<HTMLElement>(
                'section[data-id="' + CSS.escape(preferredAnchorId) + '"]',
            )
            if (candidate) {
                const rect = candidate.getBoundingClientRect()
                if (rect.bottom > threadRect.top && rect.top < threadRect.bottom) {
                    item = candidate
                }
            }
        }
        if (!item) {
            item =
                Array.from(el.querySelectorAll<HTMLElement>('section[data-id]')).find(
                    (s) => s.getBoundingClientRect().bottom > threadRect.top,
                ) ?? null
        }
        anchor.current = item?.dataset.id
            ? {id: item.dataset.id, offset: item.getBoundingClientRect().top - threadRect.top}
            : null
    }

    function track() {
        const el = thread.current
        if (!el) return
        syncState(el, selected != null ? String(selected) : undefined)
    }

    useLayoutEffect(() => {
        if (!desktop.matches || !reveal) return
        const el = thread.current
        if (!el) return
        const {id, anchorTop, wasOpen} = reveal
        const item = el.querySelector<HTMLElement>('section[data-id="' + CSS.escape(String(id)) + '"]')
        if (!item) return

        const threadRect = el.getBoundingClientRect()
        const cardRect = item.getBoundingClientRect()
        const dock = document.querySelector<HTMLElement>('.composer-dock')
        const dockOverlap = dock ? Math.max(0, threadRect.bottom - dock.getBoundingClientRect().top) : 0
        const topInset = 18
        const bottomInset = dockOverlap > 0 ? dockOverlap + 16 : 18
        const safeTop = threadRect.top + topInset
        const safeBottom = Math.max(safeTop, threadRect.bottom - bottomInset)
        const safeHeight = safeBottom - safeTop
        const widthChanged = Math.abs(el.clientWidth - lastWidth.current) > 0.5

        if (!wasOpen && anchorTop != null) {
            const desiredTop = threadRect.top + anchorTop
            const clampedTop =
                cardRect.height <= safeHeight
                    ? Math.min(Math.max(desiredTop, safeTop), safeBottom - cardRect.height)
                    : safeTop
            const delta = cardRect.top - clampedTop
            if (Math.abs(delta) > 0.5) {
                el.scrollTop += delta
            }
            if (widthChanged) {
                lastWidth.current = el.clientWidth
                skipNextResize.current = true
            }
            syncState(el, String(id))
            return
        }

        let delta = 0
        if (cardRect.top < safeTop) {
            delta = cardRect.top - safeTop
        } else if (cardRect.bottom > safeBottom) {
            delta = cardRect.height <= safeHeight ? cardRect.bottom - safeBottom : cardRect.top - safeTop
        }

        if (Math.abs(delta) > 0.5) {
            const targetTop = Math.max(0, Math.min(el.scrollHeight - el.clientHeight, el.scrollTop + delta))
            const reducedMotion = matchMedia('(prefers-reduced-motion: reduce)').matches
            if (reducedMotion || !wasOpen) {
                el.scrollTop = targetTop
                if (widthChanged) {
                    lastWidth.current = el.clientWidth
                    skipNextResize.current = true
                }
                syncState(el, String(id))
            } else {
                const nearTarget = el.scrollHeight - targetTop - el.clientHeight < 40
                followingRef.current = nearTarget
                setFollowing(nearTarget)
                anchor.current = nearTarget
                    ? null
                    : {id: String(id), offset: cardRect.top - delta - threadRect.top}
                el.scrollTo({top: targetTop, behavior: 'smooth'})
            }
        } else {
            if (widthChanged) {
                lastWidth.current = el.clientWidth
                skipNextResize.current = true
            }
            syncState(el, String(id))
        }
    }, [reveal])

    useLayoutEffect(() => {
        const el = thread.current!
        if (followingRef.current) {
            scrollToLatest()
        } else {
            if (anchor.current) {
                const item = el.querySelector<HTMLElement>(
                    'section[data-id="' + CSS.escape(anchor.current.id) + '"]',
                )
                if (item) {
                    const threadTop = el.getBoundingClientRect().top
                    el.scrollTop += item.getBoundingClientRect().top - (threadTop + anchor.current.offset)
                }
            }
            if (el.scrollHeight - el.scrollTop - el.clientHeight < 40) {
                followingRef.current = true
                setFollowing(true)
                anchor.current = null
            }
        }
    }, [visible])
    useLayoutEffect(() => {
        const el = thread.current!
        lastWidth.current = el.clientWidth
        const observer = new ResizeObserver(() => {
            const widthChanged = Math.abs(el.clientWidth - lastWidth.current) > 0.5
            lastWidth.current = el.clientWidth
            if (skipNextResize.current) {
                skipNextResize.current = false
                return
            }
            if (followingRef.current) {
                scrollToLatest()
            } else if (widthChanged && anchor.current) {
                const item = el.querySelector<HTMLElement>(
                    'section[data-id="' + CSS.escape(anchor.current.id) + '"]',
                )
                if (item) {
                    const threadTop = el.getBoundingClientRect().top
                    el.scrollTop += item.getBoundingClientRect().top - (threadTop + anchor.current.offset)
                }
                syncState(el)
            }
        })
        observer.observe(el)
        return () => observer.disconnect()
    }, [])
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
