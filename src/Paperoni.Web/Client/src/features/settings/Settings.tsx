import {detectBrowserLanguage, getLanguagePreference, setLanguagePreference, SUPPORTED_LANGUAGES, t,} from '../../i18n'
import type {Config} from '../../shared/api'
import {backdrop, closeDialog} from '../../shared/dialogs'

export function Settings({config}: { config?: Config }) {
    const detected = SUPPORTED_LANGUAGES.find((l) => l.code === detectBrowserLanguage())?.label || 'English'
    return (
        <dialog id="settings" onClick={backdrop} className="sheet-dialog" aria-labelledby="settings-title">
            <div className="dialog-surface">
                <div className="dialog-head">
                    <h2 id="settings-title">{t('settings.title')}</h2>
                    <button type="button" className="close" onClick={closeDialog}>
                        {t('settings.done')}
                    </button>
                </div>
                <label className="select-row" htmlFor="languageSelect">
          <span className="switch-copy">
            <strong>{t('settings.language.label')}</strong>
            <small>{t('settings.language.help')}</small>
          </span>
                    <select
                        id="languageSelect"
                        className="settings-select"
                        autoComplete="off"
                        value={getLanguagePreference()}
                        onChange={(e) => setLanguagePreference(e.target.value)}
                    >
                        <option value="auto">{t('lang.auto', {lang: detected})}</option>
                        {SUPPORTED_LANGUAGES.map((l) => (
                            <option key={l.code} value={l.code}>
                                {l.label}
                            </option>
                        ))}
                    </select>
                </label>
                <section className="settings-models" aria-label={t('settings.models.aria')}>
                    <h3 className="settings-section-title">{t('settings.models.title')}</h3>
                    <dl className="model-list">
                        <div className="model-row">
                            <dt>{t('settings.models.summary')}</dt>
                            <dd>
                                <code>{config?.summaryModel || t('settings.models.notConfigured')}</code>
                            </dd>
                        </div>
                        <div className="model-row">
                            <dt>{t('settings.models.chat')}</dt>
                            <dd>
                                <code id="modelChat">{config?.chatModel || t('settings.models.notConfigured')}</code>
                            </dd>
                        </div>
                    </dl>
                </section>
                <p className="settings-note">{t('settings.note')}</p>
                {(config?.version || (config?.commitSha && config.commitSha !== 'unknown')) && (
                    <p className="settings-version">
                        <span>{config.version ? `Paperoni v${config.version}` : 'Paperoni'}</span>
                        {config.commitSha && config.commitSha !== 'unknown' && (
                            <>
                                <span aria-hidden="true">·</span>
                                <code>{config.commitSha.slice(0, 7)}</code>
                            </>
                        )}
                    </p>
                )}
            </div>
        </dialog>
    )
}
