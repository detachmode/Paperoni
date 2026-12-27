import {useEffect, useRef, useState} from 'react'
import {type Album, busy, type Report} from '../../shared/api'
import {t, translateStatus, translateStepState} from '../../i18n'
import {dateLabel, formatBytes, formatDuration} from '../../shared/format'
import {onRedo} from '../studio/scanner'

export interface LogData {
    logText: string
    report: Report | null
    status: string
}

export function Logs({
                         data,
                         album,
                         onDeleted,
                     }: {
    data: LogData
    album: Album
    onDeleted: () => void
}) {
    const [confirmingDelete, setConfirmingDelete] = useState(false)
    const [deleting, setDeleting] = useState(false)
    const [deleteError, setDeleteError] = useState('')
    const cancelDeleteRef = useRef<HTMLButtonElement>(null)
    const report = data.report ?? album.report
    const details = [
        album.isTelegram ? 'Telegram' : t('card.webUpload'),
        dateLabel(album.date),
        album.pages === 1 ? t('card.pageOne') : t('card.pageMany', {count: album.pages}),
        formatBytes(album.pdfSize),
    ]
        .filter(Boolean)
        .join(' · ')

    useEffect(() => {
        if (confirmingDelete) {
            cancelDeleteRef.current?.focus()
        }
    }, [confirmingDelete])

    async function confirmDelete() {
        if (deleting) return
        setDeleting(true)
        setDeleteError('')
        try {
            const response = await fetch('/albums/' + album.id, {
                method: 'DELETE',
                headers: {'X-Paperoni': '1'},
            })
            if (response.ok || response.status === 404) {
                onDeleted()
                return
            }
            let code = ''
            try {
                const body = (await response.json()) as { code?: string }
                code = body?.code || ''
            } catch {
                // Ignore non-JSON error bodies.
            }
            if (response.status === 403 || code === 'permission_denied') {
                setDeleteError(t('viewer.deletePermissionError'))
            } else if (response.status === 409 || code === 'busy') {
                setDeleteError(t('viewer.deleteBusyError'))
            } else {
                setDeleteError(t('viewer.deleteError'))
            }
        } catch {
            setDeleteError(t('viewer.connectionError'))
        } finally {
            setDeleting(false)
        }
    }

    return (
        <div className="logs-pane" tabIndex={0} aria-label={t('viewer.logsPaneAria')}>
            <section className="diag-card">
                <div className="diag-head">
                    <h3>{t('viewer.statusReport')}</h3>
                    <span className="diag-badge" data-status={data.status}>
            {translateStatus(report?.stage || data.status)}
          </span>
                </div>
                {report?.message && <p className="diag-message">{report.message}</p>}
                <div className="diag-meta-row">
                    <span className="viewer-details">{details}</span>
                    {!busy(album) && (
                        <div className="diag-actions">
                            {album.hasImages && (
                                <button
                                    type="button"
                                    className="secondary-btn diag-redo-btn"
                                    title={t('card.redoTooltip')}
                                    disabled={deleting}
                                    onClick={(e) => {
                                        e.currentTarget.closest('dialog')?.close()
                                        onRedo(album, null)
                                    }}
                                >
                                    <svg viewBox="0 0 24 24" aria-hidden="true">
                                        <path d="M20 11a8 8 0 1 0-2 5.4M20 5v6h-6"/>
                                    </svg>
                                    <span>{t('viewer.redoAlbum')}</span>
                                </button>
                            )}
                            {!confirmingDelete && (
                                <button
                                    type="button"
                                    id="deleteAlbumBtn"
                                    className="secondary-btn diag-delete-btn"
                                    disabled={deleting}
                                    onClick={() => {
                                        setDeleteError('')
                                        setConfirmingDelete(true)
                                    }}
                                >
                                    <svg viewBox="0 0 24 24" aria-hidden="true">
                                        <path d="M4 6.5h16M9.5 6.5V4h5v2.5M6.5 6.5l1 13.5h9l1-13.5M10 10.5v6m4-6v6"/>
                                    </svg>
                                    <span>{t('viewer.deleteAlbum')}</span>
                                </button>
                            )}
                        </div>
                    )}
                </div>
                {confirmingDelete && (
                    <div className="diag-delete-confirm" role="group" aria-label={t('viewer.deleteAlbum')}>
                        <p className="diag-delete-confirm-text">{t('viewer.deleteConfirm')}</p>
                        <div className="diag-delete-confirm-actions">
                            <button
                                type="button"
                                ref={cancelDeleteRef}
                                className="secondary-btn"
                                disabled={deleting}
                                onClick={() => {
                                    setConfirmingDelete(false)
                                    setDeleteError('')
                                }}
                            >
                                {t('viewer.cancel')}
                            </button>
                            <button
                                type="button"
                                id="confirmDeleteAlbumBtn"
                                className="primary"
                                disabled={deleting}
                                onClick={() => void confirmDelete()}
                            >
                                {deleting ? t('viewer.deleting') : t('viewer.deleteConfirmButton')}
                            </button>
                        </div>
                    </div>
                )}
                {deleteError && (
                    <p id="deleteError" className="inline-alert" role="alert">
                        {deleteError}
                    </p>
                )}
                {report?.error && <p className="inline-alert">{report.error}</p>}
                {!!report?.steps?.length && (
                    <ol className="diag-steps">
                        {report.steps.map((step, i) => (
                            <li key={i} className="diag-step" data-state={step.state}>
                                <span className="step-mark" aria-hidden="true"/>
                                <div className="diag-step-body">
                                    <strong>{step.label}</strong>
                                    <span className="diag-step-meta">
                                        {[translateStepState(step.state), formatDuration(step.durationSeconds)]
                                            .filter(Boolean)
                                            .join(' · ')}
                                    </span>
                                </div>
                            </li>
                        ))}
                    </ol>
                )}
            </section>
            <section className="diag-card">
                <h3>{t('viewer.executionLog')}</h3>
                <pre className="log-console">{data.logText || t('viewer.noLogs')}</pre>
            </section>
        </div>
    )
}
