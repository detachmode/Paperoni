import {useEffect, useLayoutEffect, useRef, useState} from 'react'
import {keepPreviousData, useQuery} from '@tanstack/react-query'
import {type Album, busy, type ChatSource, client, type Format, get} from '../../shared/api'
import {t} from '../../i18n'
import {backdrop, closeDialog, desktop} from '../../shared/dialogs'
import {statusMessage, title} from '../../shared/format'
import {copyText} from '../../shared/copy'
import {type LogData, Logs} from '../logs/Logs'
import {Markdown} from './Markdown'
import {Pages, ZoomControls} from './Pages'

interface Props {
    album?: Album
    chatDocument?: ChatSource
    selection: { format: Format; trigger: HTMLElement }
    close: () => void
}

export default function Viewer({album, chatDocument, selection, close}: Props) {
    const dialog = useRef<HTMLDialogElement>(null)
    const [mode, setMode] = useState(selection.format)
    const [error, setError] = useState('')
    const [copied, setCopied] = useState('')
    const format = album ? ((mode === 'pdf' || mode === 'md') && !album.version ? 'logs' : mode) : 'md'
    const base = album ? '/albums/' + album.id + '/' : ''
    const chatQuery = chatDocument
        ? new URLSearchParams(
            chatDocument.albumId != null
                ? {name: chatDocument.name, id: String(chatDocument.albumId)}
                : {name: chatDocument.name},
        ).toString()
        : ''
    const pages = !!album && (format === 'pdf' || format === 'photos')
    const download = format === 'md' || format === 'pdf'
    const logs = useQuery({
        queryKey: ['logs', album?.id, album?.status, album?.report?.message],
        enabled: !!album && format === 'logs',
        queryFn: ({signal}) => get<LogData>(base + 'logs', signal),
        placeholderData: keepPreviousData,
        refetchInterval: album && busy(album) ? 1000 : false,
        gcTime: 0,
    })
    const md = useQuery({
        queryKey: album
            ? ['md', album.id, album.version]
            : ['chat-document', chatDocument?.name, chatDocument?.albumId],
        enabled: format === 'md' && (!!album || !!chatDocument),
        queryFn: ({signal}) =>
            get<{ html: string; markdown: string }>(
                album ? base + 'md?v=' + album.version : '/chat/document?' + chatQuery,
                signal,
            ),
        gcTime: 0,
    })
    const payload = format === 'md' ? md.data?.markdown : logs.data?.logText
    const copyLabel = t(copied || (format === 'logs' ? 'viewer.copyLogs' : 'viewer.copyMarkdown'))
    const downloadLabel = t(format === 'pdf' ? 'viewer.downloadPdf' : 'viewer.downloadMarkdown')
    const downloadHref = !download
        ? undefined
        : album
            ? base + format + '?download=true'
            : '/chat/document?' + chatQuery + '&download=true'
    const message =
        !album || format === 'logs'
            ? ''
            : [
                album.status !== 'Ready' ? album.report?.message || statusMessage(album.status) : '',
                download && album.status !== 'Ready' ? t('viewer.previousResult') : '',
            ]
                .filter(Boolean)
                .join(' ')

    function change(next: Format) {
        setMode(next)
        setCopied('')
        setError('')
    }

    async function copy() {
        if (!payload) return
        try {
            await copyText(payload)
            setCopied('viewer.copied')
        } catch {
            setCopied('viewer.copyFailed')
        }
    }

    useEffect(() => {
        if (!copied) return
        const timer = setTimeout(() => setCopied(''), 1800)
        return () => clearTimeout(timer)
    }, [copied])
    useLayoutEffect(() => {
        const el = dialog.current!

        function show() {
            if (el.open) el.close()
            if (desktop.matches) el.show()
            else el.showModal()
        }

        function escape(e: KeyboardEvent) {
            if (e.key === 'Escape' && desktop.matches && !document.querySelector('dialog:modal')) el.close()
        }

        show()
        desktop.addEventListener('change', show)
        document.addEventListener('keydown', escape)
        return () => {
            desktop.removeEventListener('change', show)
            document.removeEventListener('keydown', escape)
        }
    }, [])
    useLayoutEffect(() => {
        change(selection.format)
        const trigger = selection.trigger
        if (desktop.matches) trigger.closest('section')?.scrollIntoView({block: 'nearest'})
        document.getElementById('title')?.focus()
        return () => {
            if (trigger.isConnected) trigger.focus({preventScroll: true})
        }
    }, [selection])
    return (
        <dialog
            id="album"
            ref={dialog}
            onClick={(e) => {
                if (!desktop.matches) backdrop(e)
            }}
            onClose={(e) => {
                if (!e.currentTarget.open) close()
            }}
            className="sheet-dialog"
            aria-labelledby="title"
        >
            <div className="dialog-surface viewer-surface">
                <div className="viewer-bar">
                    <h2 id="title" className="viewer-title" tabIndex={-1}>
                        {album ? title(album) : chatDocument?.name}
                    </h2>
                    <div className="viewer-bar-actions">
                        <button
                            type="button"
                            className="icon-btn close-icon close"
                            onClick={closeDialog}
                            aria-label={t('viewer.close')}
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
                <p className="inline-status" role="status">
                    {message}
                </p>
                <div className="preview-shell">
                    <div className="viewer-tabs" role="group" aria-label={t('viewer.tabsAria')}>
                        <button
                            type="button"
                            hidden={!album?.hasPdf || !album.version}
                            aria-pressed={format === 'pdf'}
                            onClick={() => change('pdf')}
                        >
                            {t('card.pdf')}
                        </button>
                        <button
                            type="button"
                            id="md"
                            hidden={album ? !album.hasMarkdown || !album.version : false}
                            aria-pressed={format === 'md'}
                            onClick={() => change('md')}
                        >
                            {t('card.markdown')}
                        </button>
                        <button
                            type="button"
                            id="photosTab"
                            hidden={!album?.photoCount}
                            aria-pressed={format === 'photos'}
                            onClick={() => change('photos')}
                        >
                            {t('viewer.photosTab')}
                        </button>
                        <button
                            type="button"
                            id="logsTab"
                            hidden={!album || album.archived}
                            aria-pressed={format === 'logs'}
                            onClick={() => change('logs')}
                        >
                            {t('viewer.detailsTab')}
                        </button>
                        {pages && <ZoomControls/>}
                    </div>
                    {album && pages && (
                        <Pages
                            key={format + album.version + album.photoCount + String(album.hasPreview) + album.pages}
                            album={album}
                            photos={format === 'photos'}
                            showError={setError}
                        />
                    )}
                    {album && format === 'logs' &&
                        (logs.data ? (
                            <Logs
                                data={logs.data}
                                album={album}
                                onDeleted={() => {
                                    void client.invalidateQueries({queryKey: ['albums']})
                                    dialog.current?.close()
                                    close()
                                }}
                            />
                        ) : (
                            <p role="status">{t(logs.isError ? 'viewer.logsLoadError' : 'viewer.loadingLogs')}</p>
                        ))}
                    {format === 'md' &&
                        (md.data ? (
                            <Markdown html={md.data.html}/>
                        ) : (
                            <p role="status">{t(md.isError ? 'viewer.mdLoadError' : 'viewer.loadingMarkdown')}</p>
                        ))}
                    <div className="viewer-overlay-actions">
                        <button
                            type="button"
                            id="copyBtn"
                            className={copied === 'viewer.copied' ? 'viewer-fab copied' : 'viewer-fab'}
                            hidden={pages}
                            disabled={!payload}
                            onClick={copy}
                            aria-label={copyLabel}
                            title={copyLabel}
                        >
                            <svg className="icon-copy" viewBox="0 0 24 24" aria-hidden="true">
                                <rect x="9" y="9" width="11" height="11" rx="2"/>
                                <path d="M5 15H4a1.5 1.5 0 0 1-1.5-1.5v-9A1.5 1.5 0 0 1 4 3h9a1.5 1.5 0 0 1 1.5 1.5V5"/>
                            </svg>
                            <svg className="icon-check" viewBox="0 0 24 24" aria-hidden="true">
                                <path d="m5 12.5 4.5 4.5L19 7.5"/>
                            </svg>
                        </button>
                        <a
                            id="download"
                            className="viewer-fab download-icon"
                            hidden={!download}
                            href={downloadHref}
                            title={downloadLabel}
                            aria-label={downloadLabel}
                            download
                        >
                            <svg viewBox="0 0 24 24" aria-hidden="true">
                                <path d="M12 4v11m0 0-4-4m4 4 4-4M4 18.5h16"/>
                            </svg>
                        </a>
                    </div>
                </div>
            </div>
        </dialog>
    )
}
