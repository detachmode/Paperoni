import { busy, type Album, type Report } from './api'
import { t, translateStatus, translateStepState } from './i18n'
import { formatDuration, dateLabel, formatBytes } from './format'
import { onRedo } from './scanner'
interface Crop {
  sourceFile?: string
  finalStrategy?: string
  mode?: string
  reason?: string
  openCv?: { confidence?: string; score?: number }
}
export interface LogData {
  logText: string
  report: Report | null
  status: string
  cropDecisions?: Crop[]
}

export function Logs({ data, album }: { data: LogData; album: Album }) {
  const report = data.report ?? album.report
  const details = [
    Number(album.id) > 0 ? 'Telegram' : t('card.webUpload'),
    dateLabel(album.date),
    album.pages === 1 ? t('card.pageOne') : t('card.pageMany', { count: album.pages }),
    formatBytes(album.pdfSize),
  ]
    .filter(Boolean)
    .join(' · ')
  return (
    <div id="logsPane" className="logs-pane" tabIndex={0} aria-label={t('viewer.logsPaneAria')}>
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
          {album.hasImages && !busy(album) && (
            <button
              className="secondary-btn diag-redo-btn"
              title={t('card.redoTooltip')}
              onClick={(e) => {
                e.currentTarget.closest('dialog')?.close()
                onRedo(album, e.currentTarget)
              }}
            >
              <svg viewBox="0 0 24 24" aria-hidden="true">
                <path d="M20 11a8 8 0 1 0-2 5.4M20 5v6h-6" />
              </svg>
              <span>{t('viewer.redoAlbum')}</span>
            </button>
          )}
        </div>
        {report?.error && <p className="inline-alert">{report.error}</p>}
        {!!report?.steps?.length && (
          <ol className="diag-steps">
            {report.steps.map((step, i) => (
              <li key={i} className="diag-step" data-state={step.state}>
                <div className="diag-step-top">
                  <span className="step-mark" aria-hidden="true" />
                  <strong>{step.label}</strong>
                </div>
                <span className="diag-step-meta">
                  {[translateStepState(step.state), formatDuration(step.durationSeconds)]
                    .filter(Boolean)
                    .join(' · ')}
                </span>
              </li>
            ))}
          </ol>
        )}
      </section>
      {!!data.cropDecisions?.length && (
        <section className="diag-card">
          <h3>{t('viewer.cropDecisions')}</h3>
          <div className="crop-list">
            {data.cropDecisions.map((item, i) => {
              const cv = item.openCv
              const score = typeof cv?.score === 'number' ? ' (' + cv.score.toFixed(2) + ')' : ''
              const reason = [cv ? 'OpenCV: ' + (cv.confidence || 'n/a') + score : '', item.reason]
                .filter(Boolean)
                .join(' · ')
              return (
                <div className="crop-row" key={i}>
                  <div className="crop-row-head">
                    <strong>{item.sourceFile || t('viewer.page')}</strong>
                    <span className="crop-strategy">
                      {[item.finalStrategy, item.mode].filter(Boolean).join(' · ')}
                    </span>
                  </div>
                  {reason && <p className="crop-reason">{reason}</p>}
                </div>
              )
            })}
          </div>
        </section>
      )}
      <section className="diag-card">
        <h3>{t('viewer.executionLog')}</h3>
        <pre className="log-console">{data.logText || t('viewer.noLogs')}</pre>
      </section>
    </div>
  )
}
