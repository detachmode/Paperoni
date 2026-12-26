import {
  t,
  detectBrowserLanguage,
  getLanguagePreference,
  setLanguagePreference,
  SUPPORTED_LANGUAGES,
} from './i18n'
import type { Config } from './api'
import { backdrop, closeDialog } from './dialogs'
import { autoEnabled, setAuto } from './scanner'
export function Settings({ config }: { config?: Config }) {
  const detected = SUPPORTED_LANGUAGES.find((l) => l.code === detectBrowserLanguage())?.label || 'English'
  return (
    <dialog id="settings" onClick={backdrop} className="sheet-dialog" aria-labelledby="settings-title">
      <div className="dialog-surface settings-surface">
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
            <option value="auto">{t('lang.auto', { lang: detected })}</option>
            {SUPPORTED_LANGUAGES.map((l) => (
              <option key={l.code} value={l.code}>
                {l.label}
              </option>
            ))}
          </select>
        </label>
        <label className="switch-row" id="autoAiRow" hidden={!config?.decisionEnabled}>
          <span className="switch-copy">
            <strong>{t('settings.autoAi.label')}</strong>
            <small>{t('settings.autoAi.help')}</small>
          </span>
          <input
            type="checkbox"
            id="autoAi"
            defaultChecked={autoEnabled()}
            onChange={(e) => setAuto(e.target.checked)}
            autoComplete="off"
            className="toggle"
          />
        </label>
        <section className="settings-models" aria-label={t('settings.models.aria')}>
          <h3 className="settings-section-title">{t('settings.models.title')}</h3>
          <dl className="model-list">
            <div className="model-row">
              <dt>{t('settings.models.summary')}</dt>
              <dd>
                <code id="modelSummary">{config?.summaryModel || t('settings.models.notConfigured')}</code>
              </dd>
            </div>
            <div className="model-row">
              <dt>{t('settings.models.chat')}</dt>
              <dd>
                <code id="modelChat">{config?.chatModel || t('settings.models.notConfigured')}</code>
              </dd>
            </div>
            <div className="model-row">
              <dt>{t('settings.models.decision')}</dt>
              <dd>
                <code id="modelDecision">
                  {(config && !config.decisionEnabled
                    ? t('settings.models.disabled')
                    : config?.decisionModel) || t('settings.models.notConfigured')}
                </code>
              </dd>
            </div>
          </dl>
        </section>
        <p className="settings-note">{t('settings.note')}</p>
      </div>
    </dialog>
  )
}
