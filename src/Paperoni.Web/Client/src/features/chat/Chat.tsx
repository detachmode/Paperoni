import {useEffect, useRef, useState} from 'react'
import {t} from '../../i18n'
import {backdrop, closeDialog} from '../../shared/dialogs'
import type {Album, ChatSource, OpenAlbum, OpenChatDocument} from '../../shared/api'
import {Markdown} from '../viewer/Markdown'

interface Message {
    role: 'assistant' | 'user'
    content: string
    html?: string
    sources?: ChatSource[]
}

interface Props {
    open: boolean
    close: () => void
    albums: Album[]
    model?: string | null
    onOpen: OpenAlbum
    onOpenDocument: OpenChatDocument
}

export default function Chat({open, close, albums, model, onOpen, onOpenDocument}: Props) {
    const dialog = useRef<HTMLDialogElement>(null)
    const input = useRef<HTMLInputElement>(null)
    const log = useRef<HTMLDivElement>(null)
    const inflight = useRef<AbortController | null>(null)
    const [history, setHistory] = useState<Message[]>([])
    const [busy, setBusy] = useState(false)
    const [error, setError] = useState('')
    useEffect(() => {
        if (open) {
            setError('')
            dialog.current!.showModal()
            document.getElementById('aiChatTitle')?.focus()
        } else {
            inflight.current?.abort()
            inflight.current = null
            dialog.current!.close()
        }
    }, [open])
    useEffect(() => () => inflight.current?.abort(), [])
    useEffect(() => {
        log.current!.scrollTop = log.current!.scrollHeight
    }, [history, busy, open])

    async function send(text: string) {
        const content = text.trim()
        if (!content || busy) return
        const next: Message[] = [...history, {role: 'user', content}]
        setHistory(next)
        setBusy(true)
        setError('')
        input.current!.value = ''
        const controller = new AbortController()
        inflight.current = controller
        try {
            const response = await fetch('/chat', {
                method: 'POST',
                headers: {'X-Paperoni': '1', 'Content-Type': 'application/json'},
                body: JSON.stringify({messages: next.map(({role, content}) => ({role, content}))}),
                signal: controller.signal,
            })
            const data = (await response.json().catch(() => null)) as {
                reply?: string
                html?: string
                sources?: Message['sources']
                error?: string
            } | null
            if (!response.ok || !data?.reply) {
                throw new Error(data?.error || t('chat.error'))
            }
            setHistory([
                ...next,
                {role: 'assistant', content: data.reply, html: data.html, sources: data.sources},
            ])
        } catch (e) {
            if (controller.signal.aborted) {
                setHistory(history)
                return
            }
            setHistory(history)
            input.current!.value = content
            setError(e instanceof Error && e.constructor === Error ? e.message : t('viewer.connectionError'))
        } finally {
            if (inflight.current === controller) inflight.current = null
            setBusy(false)
            if (dialog.current?.open) {
                requestAnimationFrame(() => input.current?.focus())
            }
        }
    }

    return (
        <dialog
            id="aiChatModal"
            ref={dialog}
            onClose={close}
            onClick={backdrop}
            className="sheet-dialog"
            aria-labelledby="aiChatTitle"
        >
            <div className="dialog-surface ai-chat-surface">
                <div className="ai-chat-head">
                    <div className="ai-chat-title-wrap">
                        <div className="ai-chat-title-row">
                            <h2 id="aiChatTitle" tabIndex={-1}>
                                {t('chat.title')}
                            </h2>
                            <code className="model-chip" hidden={!model}>
                                {model}
                            </code>
                        </div>
                        <p className="ai-chat-sub">{t('chat.subtitle')}</p>
                    </div>
                    <div className="ai-chat-head-actions">
                        <button
                            type="button"
                            id="aiChatClear"
                            className="icon-btn"
                            aria-label={t('chat.clear')}
                            title={t('chat.clear')}
                            hidden={!history.length}
                            disabled={busy}
                            onClick={() => {
                                setHistory([])
                                setError('')
                            }}
                        >
                            <svg viewBox="0 0 24 24" aria-hidden="true">
                                <path d="M4 6.5h16M9.5 6.5V4h5v2.5M6.5 6.5l1 13.5h9l1-13.5M10 10.5v6m4-6v6"/>
                            </svg>
                        </button>
                        <button
                            type="button"
                            className="icon-btn close-icon close"
                            onClick={closeDialog}
                            aria-label={t('chat.closeAria')}
                            title={t('viewer.close')}
                        >
                            <svg viewBox="0 0 24 24" aria-hidden="true">
                                <path d="M6 6l12 12M18 6 6 18"/>
                            </svg>
                        </button>
                    </div>
                </div>

                <p className="inline-alert" role="alert" hidden={!error}>
                    {error}
                </p>

                <div ref={log} className="ai-chat-log" role="log" aria-live="polite">
                    <div id="aiChatEmpty" hidden={!!history.length} className="ai-chat-empty">
                        <p>{t('chat.empty')}</p>
                        <div className="ai-suggestions">
                            <button
                                type="button"
                                className="ai-chip"
                                onClick={(e) => void send(e.currentTarget.textContent)}
                            >
                                {t('chat.chip1')}
                            </button>
                            <button
                                type="button"
                                className="ai-chip"
                                onClick={(e) => void send(e.currentTarget.textContent)}
                            >
                                {t('chat.chip2')}
                            </button>
                            <button
                                type="button"
                                className="ai-chip"
                                onClick={(e) => void send(e.currentTarget.textContent)}
                            >
                                {t('chat.chip3')}
                            </button>
                        </div>
                    </div>

                    {history.map((item, i) => (
                        <div key={i} className={'ai-msg ' + (item.role === 'user' ? 'ai-msg-user' : 'ai-msg-bot')}>
                            {item.html ? <Markdown chat html={item.html}/> : item.content}
                            {!!item.sources?.length && (
                                <nav className="ai-sources" aria-label={t('chat.sourcesAria')}>
                                    {item.sources.map((source, j) => {
                                        const candidates = albums.filter((a) => a.version && a.name === source.name)
                                        const album = candidates.find((a) => a.id === source.albumId) ?? candidates[0]
                                        const query = new URLSearchParams({name: source.name, download: 'true'})
                                        if (source.albumId != null && !album) query.set('id', String(source.albumId))
                                        const href = album?.hasPdf
                                            ? '/albums/' + album.id + '/pdf'
                                            : album
                                                ? '/albums/' + album.id + '/md?download=true'
                                                : '/chat/document?' + query
                                        return (
                                            <a
                                                key={j}
                                                href={href}
                                                rel="noopener"
                                                onClick={(e) => {
                                                    if (e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return
                                                    e.preventDefault()
                                                    if (album) onOpen(album, album.hasPdf ? 'pdf' : 'md', e.currentTarget)
                                                    else onOpenDocument(source, e.currentTarget)
                                                }}
                                            >
                                                {source.name}
                                            </a>
                                        )
                                    })}
                                </nav>
                            )}
                        </div>
                    ))}
                    {busy && <div className="ai-msg ai-msg-bot ai-msg-pending">{t('chat.thinking')}</div>}
                </div>

                <form
                    onSubmit={(e) => {
                        e.preventDefault()
                        void send(input.current!.value)
                    }}
                    className="ai-chat-form"
                >
                    <label className="sr-only" htmlFor="aiChatInput">
                        {t('chat.inputLabel')}
                    </label>
                    <input
                        type="text"
                        id="aiChatInput"
                        ref={input}
                        disabled={busy}
                        maxLength={2000}
                        placeholder={t('chat.inputPlaceholder')}
                        autoComplete="off"
                        enterKeyHint="send"
                    />
                    <button
                        type="submit"
                        disabled={busy}
                        className="primary ai-send-btn"
                        aria-label={t('chat.sendAria')}
                        title={t('chat.sendTitle')}
                    >
                        <svg viewBox="0 0 24 24" aria-hidden="true">
                            <path d="M21 3 10 14M21 3l-7 18-4-7-7-4 18-7Z"/>
                        </svg>
                    </button>
                </form>
            </div>
        </dialog>
    )
}
