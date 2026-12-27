import {useLayoutEffect, useRef} from 'react'
import {t} from '../../i18n'
import type {Album} from '../../shared/api'

interface Viewport {
    width: number
    height: number
}

interface PdfPage {
    getViewport(options: { scale: number }): Viewport

    render(options: { canvasContext: CanvasRenderingContext2D; viewport: Viewport }): { promise: Promise<void> }

    cleanup(): void
}

interface PdfJs {
    GlobalWorkerOptions: { workerSrc: string }

    getDocument(options: { url: string; isEvalSupported: boolean }): {
        destroy(): Promise<void>
        promise: Promise<{ numPages: number; getPage(n: number): Promise<PdfPage>; destroy(): Promise<void> }>
    }
}

async function renderPdfWithPdfJs(
    pdfPages: HTMLElement,
    url: string,
    signal: AbortSignal,
    showError: (text: string) => void,
) {
    const loader = document.createElement('div')
    loader.className = 'state-card'
    const sheet = document.createElement('span')
    sheet.className = 'sheet-loader'
    sheet.setAttribute('aria-hidden', 'true')
    const label = document.createElement('p')
    label.textContent = t('viewer.loadingPdf')
    loader.append(sheet, label)
    pdfPages.append(loader)

    let pdf = null
    try {
        const moduleUrl = '/pdf.min.mjs'
        const pdfjs: PdfJs = await import(/* @vite-ignore */ moduleUrl)
        pdfjs.GlobalWorkerOptions.workerSrc = '/pdf.worker.min.mjs'
        if (signal.aborted) return

        const task = pdfjs.getDocument({url, isEvalSupported: false})
        signal.addEventListener(
            'abort',
            () => {
                void task.destroy().catch(() => {
                })
            },
            {once: true},
        )
        pdf = await task.promise
        if (signal.aborted) return

        pdfPages.replaceChildren()
        const targetScale = 216 / 72 // 216 DPI (~1785x2526 for A4)
        const maxCanvasSide = 2600

        for (let pageNum = 1; pageNum <= pdf.numPages; pageNum++) {
            if (signal.aborted) return
            const page = await pdf.getPage(pageNum)
            if (signal.aborted) {
                page.cleanup()
                return
            }

            const base = page.getViewport({scale: 1})
            const scale = Math.min(targetScale, maxCanvasSide / Math.max(base.width, base.height))
            const viewport = page.getViewport({scale})

            const figure = document.createElement('figure')
            figure.className = 'pdf-sheet'
            const canvas = document.createElement('canvas')
            canvas.width = Math.round(viewport.width)
            canvas.height = Math.round(viewport.height)
            canvas.setAttribute('role', 'img')
            canvas.setAttribute('aria-label', t('viewer.pdfPageAria', {page: pageNum, total: pdf.numPages}))
            const caption = document.createElement('figcaption')
            caption.textContent = t('viewer.pageOf', {page: pageNum, total: pdf.numPages})
            figure.append(canvas, caption)
            pdfPages.append(figure)

            const ctx = canvas.getContext('2d')
            await page.render({canvasContext: ctx!, viewport}).promise
            page.cleanup()
        }
    } catch {
        if (!signal.aborted) {
            pdfPages.replaceChildren()
            showError(t('viewer.pdfUnavailable'))
        }
    } finally {
        if (pdf) pdf.destroy().catch(() => {
        })
    }
}

function attachZoom(pdfPages: HTMLElement, signal: AbortSignal) {
    const zoomResetBtn = document.querySelector<HTMLButtonElement>('#zoomReset')!
    const zoomOutBtn = document.querySelector<HTMLButtonElement>('#zoomOut')!
    const zoomInBtn = document.querySelector<HTMLButtonElement>('#zoomIn')!
    let pdfZoom = 1
    const MIN_PDF_ZOOM = 0.5
    const MAX_PDF_ZOOM = 3.5

    function setPdfZoom(next: number, anchorX?: number, anchorY?: number) {
        const clamped = Math.max(MIN_PDF_ZOOM, Math.min(MAX_PDF_ZOOM, next))
        const snapped = Math.abs(clamped - 1) < 0.02 ? 1 : clamped
        const prevW = pdfPages.scrollWidth
        const prevH = pdfPages.scrollHeight
        const ax = anchorX ?? pdfPages.clientWidth / 2
        const ay = anchorY ?? pdfPages.clientHeight / 2
        const ratioX = prevW > 0 ? (pdfPages.scrollLeft + ax) / prevW : 0.5
        const ratioY = prevH > 0 ? (pdfPages.scrollTop + ay) / prevH : 0

        pdfZoom = snapped
        if (pdfZoom === 1) {
            delete pdfPages.dataset.zoomed
            pdfPages.style.removeProperty('--pdf-sheet-w')
        } else {
            const baseW = Math.max(240, Math.min(pdfPages.clientWidth - 24, 820))
            pdfPages.dataset.zoomed = 'true'
            pdfPages.style.setProperty('--pdf-sheet-w', Math.round(baseW * pdfZoom) + 'px')
        }

        zoomResetBtn.textContent = Math.round(pdfZoom * 100) + '%'
        zoomOutBtn.disabled = pdfZoom <= MIN_PDF_ZOOM + 0.01
        zoomInBtn.disabled = pdfZoom >= MAX_PDF_ZOOM - 0.01

        if (prevW > 0 && prevH > 0) {
            pdfPages.scrollLeft = Math.max(0, ratioX * pdfPages.scrollWidth - ax)
            pdfPages.scrollTop = Math.max(0, ratioY * pdfPages.scrollHeight - ay)
        }
    }

    zoomOutBtn.addEventListener('click', () => setPdfZoom(Math.round((pdfZoom - 0.25) * 100) / 100), {signal})
    zoomInBtn.addEventListener('click', () => setPdfZoom(Math.round((pdfZoom + 0.25) * 100) / 100), {signal})
    zoomResetBtn.addEventListener('click', () => setPdfZoom(1), {signal})

    /* Desktop trackpad pinch & Ctrl/Cmd+wheel zoom inside PDF pane without zooming the whole app */
    pdfPages.addEventListener(
        'wheel',
        (event) => {
            if (!event.ctrlKey && !event.metaKey) return
            event.preventDefault()
            const rect = pdfPages.getBoundingClientRect()
            const factor = Math.exp(-event.deltaY * 0.008)
            setPdfZoom(pdfZoom * factor, event.clientX - rect.left, event.clientY - rect.top)
        },
        {signal, passive: false},
    )

    /* Mobile 2-finger pinch zoom inside PDF pane (keeps 1-finger 2-axis panning free) */
    let pinchState: { dist: number; zoom: number } | null = null
    pdfPages.addEventListener(
        'touchstart',
        (event) => {
            if (event.touches.length === 2) {
                const [a, b] = event.touches
                pinchState = {
                    dist: Math.hypot(b.clientX - a.clientX, b.clientY - a.clientY) || 1,
                    zoom: pdfZoom,
                }
            }
        },
        {signal, passive: true},
    )

    pdfPages.addEventListener(
        'touchmove',
        (event) => {
            if (event.touches.length !== 2 || !pinchState) return
            event.preventDefault()
            const [a, b] = event.touches
            const dist = Math.hypot(b.clientX - a.clientX, b.clientY - a.clientY)
            const rect = pdfPages.getBoundingClientRect()
            const midX = (a.clientX + b.clientX) / 2 - rect.left
            const midY = (a.clientY + b.clientY) / 2 - rect.top
            setPdfZoom(pinchState.zoom * (dist / pinchState.dist), midX, midY)
        },
        {signal, passive: false},
    )

    const endPinch = (event: TouchEvent) => {
        if (event.touches.length < 2) pinchState = null
    }
    pdfPages.addEventListener('touchend', endPinch, {signal, passive: true})
    pdfPages.addEventListener('touchcancel', endPinch, {signal, passive: true})

    /* Double-click a sheet to toggle 100% <-> 200% anchored at pointer */
    pdfPages.addEventListener(
        'dblclick',
        (event) => {
            if (!(event.target instanceof Element) || !event.target.closest('.pdf-sheet')) return
            const rect = pdfPages.getBoundingClientRect()
            setPdfZoom(pdfZoom > 1.1 ? 1 : 2, event.clientX - rect.left, event.clientY - rect.top)
        },
        {signal},
    )
    document.addEventListener(
        'keydown',
        (event) => {
            if (document.querySelector('dialog:modal:not(#album)')) return
            const active = document.activeElement
            if (active?.matches('input,textarea,select,[contenteditable="true"]')) return
            if (active && !active.closest('#album') && active !== document.body) return
            if (['+', '=', '-', '0'].includes(event.key)) {
                event.preventDefault()
                setPdfZoom(event.key === '0' ? 1 : pdfZoom + (event.key === '-' ? -0.25 : 0.25))
            }
        },
        {signal},
    )
    setPdfZoom(1)
}

export function ZoomControls() {
    return (
        <div className="zoom-controls" role="group" aria-label={t('viewer.zoomAria')}>
            <button
                type="button"
                id="zoomOut"
                className="zoom-btn"
                aria-label={t('viewer.zoomOut')}
                title={t('viewer.zoomOut')}
            >
                −
            </button>
            <button
                type="button"
                id="zoomReset"
                className="zoom-level"
                aria-label={t('viewer.zoomResetAria')}
                title={t('viewer.zoomResetTitle')}
            >
                100%
            </button>
            <button
                type="button"
                id="zoomIn"
                className="zoom-btn"
                aria-label={t('viewer.zoomIn')}
                title={t('viewer.zoomIn')}
            >
                +
            </button>
        </div>
    )
}

interface Props {
    album: Album
    photos: boolean
    showError: (message: string) => void
}

export function Pages({album, photos, showError}: Props) {
    const ref = useRef<HTMLDivElement>(null)
    const count = photos ? album.photoCount : album.hasPreview ? album.pages : 0
    const base = '/albums/' + album.id
    const version = '?v=' + album.version
    useLayoutEffect(() => {
        const controller = new AbortController()
        const el = ref.current!
        attachZoom(el, controller.signal)
        const imperativePdf = !photos && !count
        if (imperativePdf) void renderPdfWithPdfJs(el, base + '/pdf' + version, controller.signal, showError)
        return () => {
            controller.abort()
            if (imperativePdf) el.replaceChildren()
        }
    }, [count, base, version, photos, showError])
    return (
        <div id="document" className="document-desk" aria-label={t('viewer.docPagesAria')} role="group" ref={ref}>
            {Array.from({length: count}, (_, index) => {
                const page = index + 1
                const vars = {page, total: count}
                return (
                    <figure className="pdf-sheet" key={page}>
                        <img
                            width="992"
                            height="1403"
                            loading={index ? 'lazy' : 'eager'}
                            alt={t(photos ? 'viewer.uploadedPhotoOf' : 'viewer.pdfPageAria', vars)}
                            src={photos ? base + '/photos/' + page : base + '/pages/' + page + version}
                            onError={() =>
                                showError(t(photos ? 'viewer.originalPhotoUnavailable' : 'viewer.pagePreviewUnavailable'))
                            }
                        />
                        <figcaption>{t(photos ? 'viewer.uploadedPhotoOf' : 'viewer.pageOf', vars)}</figcaption>
                    </figure>
                )
            })}
        </div>
    )
}
