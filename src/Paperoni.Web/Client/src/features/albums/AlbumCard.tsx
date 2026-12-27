import {memo, useState} from 'react'
import {type Album, busy, type OpenAlbum} from '../../shared/api'
import {t, translateStatus, translateStepState, useLanguage} from '../../i18n'
import {formatBytes, formatDuration, statusMessage, timeLabel, title} from '../../shared/format'
import {onRedo} from '../studio/scanner'

interface Props {
    album: Album
    selected: boolean
    onOpen: OpenAlbum
}

export const AlbumCard = memo(function AlbumCard({album, selected, onOpen}: Props) {
    useLanguage()
    const [failedKey, setFailedKey] = useState('')
    const done = album.status === 'Ready' && !!album.version
    const pdf = done && album.hasPdf
    const src = pdf
        ? '/albums/' + album.id + '/thumbnail?v=' + album.version
        : album.photoCount
            ? '/albums/' + album.id + '/photos/1?thumb=true'
            : ''
    const imgKey = src + '|' + album.status + '|' + (album.version ?? '')
    const count = album.photoCount || album.pages
    const telegram = Boolean(album.isTelegram)
    const name = done
        ? title(album)
        : album.name ||
        (count === 1 ? t('card.photoOne') : t('card.photoMany', {count})) + (telegram ? ' · Telegram' : '')
    const steps = album.report?.steps ?? []
    const message = done
        ? [
            formatDuration(album.report?.durationSeconds ?? null),
            album.archived ? t('card.library') : '',
            formatBytes(album.pdfSize),
            telegram ? 'Telegram' : '',
        ]
            .filter(Boolean)
            .join(' · ')
        : album.report?.message || statusMessage(album.status) || translateStatus(album.status)
    const result = pdf ? 'pdf' : done && album.hasMarkdown ? 'md' : 'logs'
    return (
        <section className="album-entry" data-id={album.id}>
            <article
                className={selected ? 'album-card is-selected' : 'album-card'}
                data-mode={done ? 'output' : 'input'}
                data-status={album.status}
            >
                {src && failedKey !== imgKey && (
                    <div className="card-hero">
                        <button
                            className="hero-trigger"
                            aria-label={done ? t('card.openAlbum', {title: title(album)}) : t('card.viewPhotos')}
                            onClick={(e) => onOpen(album, done ? result : 'photos', e.currentTarget)}
                        >
                            <img
                                className={pdf ? 'hero-img pdf-thumbnail' : 'hero-img'}
                                src={src}
                                loading="lazy"
                                width="420"
                                height="440"
                                alt={pdf ? t('card.firstPdfPage') : ''}
                                onError={() => setFailedKey(imgKey)}
                            />
                        </button>
                        <div className="hero-top">
                            {!done && (
                                <span
                                    className="stage-pill">{translateStatus(album.report?.stage || album.status)}</span>
                            )}
                            {!album.archived && <time dateTime={album.date}>{timeLabel(album.date)}</time>}
                        </div>
                        {album.photoCount > 1 ? (
                            <button
                                className="more-badge"
                                title={t('card.photosUploaded', {count: album.photoCount})}
                                aria-label={t('card.viewAllPhotos', {count: album.photoCount})}
                                onClick={(e) => onOpen(album, 'photos', e.currentTarget)}
                            >
                                <span className="more-pill">+{album.photoCount - 1}</span>
                            </button>
                        ) : (
                            pdf &&
                            album.pages > 1 && (
                                <button
                                    className="more-badge"
                                    title={t('card.pageMany', {count: album.pages})}
                                    aria-label={t('card.pageMany', {count: album.pages})}
                                    onClick={(e) => onOpen(album, 'pdf', e.currentTarget)}
                                >
                                    <span className="more-pill">+{album.pages - 1}</span>
                                </button>
                            )
                        )}
                    </div>
                )}
                <button className="title-btn" onClick={(e) => onOpen(album, result, e.currentTarget)}>
                    <strong className="card-title">{name}</strong>
                    {album.userInstruction && <span className="caption">{album.userInstruction}</span>}
                    <span className="micro-status">
            <span className="status-dot" aria-hidden="true"/>
            <span className="micro-text">{message}</span>
                        {!done && steps.length > 0 && (
                            <span
                                className="mini-steps"
                                role="img"
                                aria-label={t('card.stepsDone', {
                                    done: steps.filter((s) => s.state === 'done').length,
                                    total: steps.length,
                                })}
                            >
                {steps.map((step, i) => (
                    <span
                        key={i}
                        className="mini-step"
                        data-state={step.state}
                        title={step.label + ': ' + translateStepState(step.state)}
                    />
                ))}
              </span>
                        )}
                        {(!src || failedKey === imgKey) && !album.archived && (
                            <time className="fallback-time" dateTime={album.date}>
                                {timeLabel(album.date)}
                            </time>
                        )}
          </span>
                </button>
                <div className="actions">
                    <button
                        type="button"
                        className="pdf"
                        hidden={!album.version || !album.hasPdf}
                        onClick={(e) => onOpen(album, 'pdf', e.currentTarget)}
                    >
                        <span>{t('card.pdf')}</span>
                    </button>
                    <button
                        type="button"
                        className="md"
                        hidden={!album.version || !album.hasMarkdown}
                        onClick={(e) => onOpen(album, 'md', e.currentTarget)}
                    >
                        <span>{t('card.markdown')}</span>
                    </button>
                    <button
                        type="button"
                        className="logs"
                        hidden={album.archived || !!album.version}
                        onClick={(e) => onOpen(album, 'logs', e.currentTarget)}
                    >
                        <span>{t('card.logs')}</span>
                    </button>
                    <button
                        type="button"
                        className="retry"
                        disabled={!album.hasImages || busy(album)}
                        hidden={busy(album) || album.archived}
                        onClick={(e) => onRedo(album, e.currentTarget)}
                        aria-label={t('card.redoTooltip')}
                        title={t('card.redoTooltip')}
                    >
                        <svg viewBox="0 0 24 24" aria-hidden="true">
                            <path d="M20 11a8 8 0 1 0-2 5.4M20 5v6h-6"/>
                        </svg>
                    </button>
                </div>
            </article>
        </section>
    )
})
