import {t} from '../../i18n'

// Keep the studio mounted while camera streams and draft pages are active.
export function Studio() {
    return (
        <>
            <dialog id="cameraModal" className="sheet-dialog" aria-labelledby="camTitle">
                <div className="dialog-surface camera-surface">
                    <progress
                        id="uploadProgress"
                        max="100"
                        value="0"
                        hidden
                        aria-label={t('studio.uploadProgress')}
                    ></progress>
                    <div className="camera-head">
                        <div className="camera-head-copy">
                            <h2 id="camTitle" tabIndex={-1}>
                                {t('studio.newAlbum')}
                            </h2>
                            <span id="camCounter" className="camera-counter"></span>
                        </div>
                        <div className="camera-head-actions">
                            <button
                                type="button"
                                id="camTorch"
                                className="icon-btn cam-icon-btn cam-torch-btn"
                                aria-pressed="false"
                                aria-label={t('studio.flashOff')}
                                title={t('studio.flashOff')}
                                hidden
                            >
                                <svg viewBox="0 0 24 24" aria-hidden="true">
                                    <path className="torch-bolt" d="M13 2 5 13h6l-1 9 9-12h-6l0-8Z"/>
                                    <path className="torch-slash" d="M4 4l16 16"/>
                                </svg>
                            </button>
                            <button
                                type="button"
                                id="camFlip"
                                className="icon-btn cam-icon-btn"
                                aria-label={t('studio.switchCamera')}
                                title={t('studio.switchCamera')}
                                hidden
                            >
                                <svg viewBox="0 0 24 24" aria-hidden="true">
                                    <path
                                        d="M4 11a8 8 0 0 1 13.7-5.6L20 7.7M20 4v4h-4M20 13a8 8 0 0 1-13.7 5.6L4 16.3M4 20v-4h4"/>
                                </svg>
                            </button>
                            <button
                                type="button"
                                id="camClose"
                                className="icon-btn cam-icon-btn"
                                aria-label={t('studio.discardCloseAria')}
                                title={t('viewer.close')}
                            >
                                <svg viewBox="0 0 24 24" aria-hidden="true">
                                    <path d="M6 6l12 12M18 6 6 18"/>
                                </svg>
                            </button>
                        </div>
                    </div>

                    <p id="camError" className="inline-alert" role="alert" hidden></p>

                    <div id="cameraStage" className="camera-stage">
                        <video id="camVideo" autoPlay playsInline muted hidden></video>
                        <img id="camPreviewImg" className="camera-preview-img" alt={t('studio.previewAlt')}
                             draggable={false} hidden/>
                        <div id="camEmpty" className="camera-empty" hidden>
                            <p>{t('studio.empty')}</p>
                        </div>
                        <div id="camFlash" className="cam-flash" aria-hidden="true"></div>
                        <span id="studioPageLabel" className="studio-page-badge" hidden></span>
                        <div id="studioPageBar" className="studio-page-bar" role="toolbar"
                             aria-label={t('editor.toolbarAria')} hidden>
                            <button type="button" id="camEdit" className="studio-chip">
                                <svg viewBox="0 0 24 24" aria-hidden="true">
                                    <path d="M6.5 2.5v15h15M2.5 6.5h15v15"/>
                                </svg>
                                <span>{t('studio.crop')}</span>
                            </button>
                            <span className="studio-bar-sep" aria-hidden="true"></span>
                            <button
                                type="button"
                                id="camRotate"
                                className="studio-chip"
                                aria-label={t('studio.rotateAria')}
                                title={t('studio.rotateTitle')}
                            >
                                <svg viewBox="0 0 24 24" aria-hidden="true">
                                    <path d="M20 11a8 8 0 1 0-2 5.4M20 5v6h-6"/>
                                </svg>
                                <span>90°</span>
                            </button>
                            <span className="studio-bar-sep" aria-hidden="true"></span>
                            <button
                                type="button"
                                id="camColorMode"
                                className="studio-chip studio-icon-chip studio-color-chip"
                                aria-pressed="true"
                                aria-label={`${t('studio.colorMode')}: ${t('studio.autoLevel')}`}
                                title={`${t('studio.colorMode')}: ${t('studio.autoLevel')}`}
                            >
                                <svg viewBox="0 0 24 24" aria-hidden="true">
                                    <circle cx="12" cy="12" r="8"/>
                                    <path d="M12 4a8 8 0 0 1 0 16Z" fill="currentColor" stroke="none"/>
                                </svg>
                            </button>
                            <span className="studio-bar-sep" aria-hidden="true"></span>
                            <button
                                type="button"
                                id="camRemove"
                                className="studio-chip studio-icon-chip studio-danger"
                                aria-label={t('studio.removeAria')}
                                title={t('studio.removeTitle')}
                            >
                                <svg viewBox="0 0 24 24" aria-hidden="true">
                                    <path d="M4 6.5h16M9.5 6.5V4h5v2.5M6.5 6.5l1 13.5h9l1-13.5M10 10.5v6m4-6v6"/>
                                </svg>
                            </button>
                        </div>
                    </div>

                    <div
                        id="camStrip"
                        className="cam-strip"
                        role="group"
                        aria-label={t('studio.stripAria')}
                        hidden
                    ></div>

                    <label id="captionRow" className="studio-caption" htmlFor="caption" hidden>
                        <span className="caption-label">{t('studio.aiHint')}</span>
                        <input
                            type="text"
                            id="caption"
                            name="caption"
                            maxLength={2000}
                            placeholder={t('studio.captionPlaceholder')}
                            enterKeyHint="done"
                        />
                    </label>

                    <p id="camHint" className="camera-hint" role="status" hidden></p>

                    <div className="camera-controls">
                        <button type="button" id="camUndo" className="cam-secondary" disabled hidden>
                            {t('studio.undo')}
                        </button>
                        <button
                            type="button"
                            id="camShutter"
                            className="cam-shutter"
                            aria-label={t('studio.takePhoto')}
                            title={t('studio.takePhoto')}
                            hidden
                        ></button>
                        <button
                            type="button"
                            id="camShootMore"
                            className="cam-shoot-btn"
                            aria-label={t('studio.shootNext')}
                            title={t('studio.shootNext')}
                        >
                            <svg viewBox="0 0 24 24" aria-hidden="true">
                                <path
                                    d="M3 9a2 2 0 0 1 2-2h2.6l1.7-2.5h5.4L16.4 7H19a2 2 0 0 1 2 2v8.5a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Z"/>
                                <circle cx="12" cy="13" r="3.6"/>
                            </svg>
                        </button>
                        <button type="button" id="generate" className="primary cam-post-btn" disabled>
                            <svg viewBox="0 0 24 24" aria-hidden="true">
                                <path d="M21 3 10 14M21 3l-7 18-4-7-7-4 18-7Z"/>
                            </svg>
                            <span id="generateLabel">{t('studio.send')}</span>
                        </button>
                    </div>
                </div>
            </dialog>
            <dialog id="discardConfirm" className="sheet-dialog confirm-dialog" aria-labelledby="discardTitle">
                <div className="dialog-surface confirm-surface">
                    <h2 id="discardTitle" tabIndex={-1}>
                        {t('studio.discardTitle')}
                    </h2>
                    <p id="discardMessage" className="confirm-message"></p>
                    <div className="confirm-actions">
                        <button type="button" id="keepEditing" className="secondary-btn">
                            {t('studio.keepEditing')}
                        </button>
                        <button type="button" id="confirmDiscard" className="primary">
                            {t('studio.discard')}
                        </button>
                    </div>
                </div>
            </dialog>
            <dialog id="editor" className="sheet-dialog" aria-labelledby="summary">
                <div className="dialog-surface editor-surface">
                    <div className="editor-head">
                        <div className="page-nav" role="group" aria-label={t('editor.switchPageAria')}>
                            <button
                                type="button"
                                id="prevPage"
                                className="icon-btn cam-icon-btn"
                                aria-label={t('editor.prevPage')}
                                title={t('editor.prevPage')}
                            >
                                <svg viewBox="0 0 24 24" aria-hidden="true">
                                    <path d="m15 6-6 6 6 6"/>
                                </svg>
                            </button>
                            <h2 id="summary" tabIndex={-1}>
                                Page 1 of 1
                            </h2>
                            <button
                                type="button"
                                id="nextPage"
                                className="icon-btn cam-icon-btn"
                                aria-label={t('editor.nextPage')}
                                title={t('editor.nextPage')}
                            >
                                <svg viewBox="0 0 24 24" aria-hidden="true">
                                    <path d="m9 6 6 6-6 6"/>
                                </svg>
                            </button>
                        </div>
                    </div>

                    <div id="stage">
                        <div id="image" hidden>
                            <img alt={t('editor.imageAlt')} width="900" height="1200"/>
                            <svg viewBox="0 0 1 1" preserveAspectRatio="none" aria-hidden="true">
                                <path fillRule="evenodd"/>
                                <polygon className="crop-outline" vectorEffect="non-scaling-stroke"/>
                                <line className="edge-hit" vectorEffect="non-scaling-stroke"/>
                                <line className="edge-hit" vectorEffect="non-scaling-stroke"/>
                                <line className="edge-hit" vectorEffect="non-scaling-stroke"/>
                                <line className="edge-hit" vectorEffect="non-scaling-stroke"/>
                            </svg>
                            <button type="button" className="edge-handle" aria-label={t('editor.edgeTop')}></button>
                            <button type="button" className="edge-handle" aria-label={t('editor.edgeRight')}></button>
                            <button type="button" className="edge-handle" aria-label={t('editor.edgeBottom')}></button>
                            <button type="button" className="edge-handle" aria-label={t('editor.edgeLeft')}></button>
                            <button type="button" className="handle" aria-label={t('editor.cornerTL')}></button>
                            <button type="button" className="handle" aria-label={t('editor.cornerTR')}></button>
                            <button type="button" className="handle" aria-label={t('editor.cornerBR')}></button>
                            <button type="button" className="handle" aria-label={t('editor.cornerBL')}></button>
                        </div>
                        <canvas width="220" height="220" hidden aria-hidden="true"></canvas>
                    </div>

                    <div
                        id="presets"
                        className="preset-bar"
                        role="group"
                        aria-label={t('editor.presetsAria')}
                        hidden
                    ></div>

                    <p id="guide" className="editor-guide" role="status"></p>

                    <div className="editor-toolbar" role="group" aria-label={t('editor.toolbarAria')}>
                        <button
                            type="button"
                            id="rotate"
                            className="tool-btn tool-rotate"
                            aria-label={t('studio.rotateAria')}
                            title={t('studio.rotateTitle')}
                        >
                            <svg viewBox="0 0 24 24" aria-hidden="true">
                                <path d="M20 11a8 8 0 1 0-2 5.4M20 5v6h-6"/>
                            </svg>
                            <span>{t('editor.rotate90')}</span>
                        </button>
                        <button type="button" id="resetCrop" className="tool-btn" title={t('editor.resetTitle')}>
                            <svg viewBox="0 0 24 24" aria-hidden="true">
                                <path d="M4 11a8 8 0 1 1 2 5.4M4 5v6h6"/>
                            </svg>
                            <span>{t('editor.reset')}</span>
                        </button>
                        <button
                            type="button"
                            className="primary close"
                            onClick={(e) => e.currentTarget.closest('dialog')?.close()}
                        >
                            {t('settings.done')}
                        </button>
                    </div>
                </div>
            </dialog>
        </>
    )
}
