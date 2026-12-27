import {useLayoutEffect, useRef} from 'react'
import {t, useLanguage} from '../../i18n'

// Only render HTML from Paperoni's server-side Markdown renderer.
export function Markdown({html, chat = false}: { html: string; chat?: boolean }) {
    const ref = useRef<HTMLDivElement>(null)
    const language = useLanguage()
    useLayoutEffect(() => {
        const article = ref.current!
        article.innerHTML = html
        if (!chat) {
            const first = article.firstElementChild
            if (first?.tagName === 'PRE') {
                const box = document.createElement('div')
                box.className = 'frontmatter-box'
                const label = document.createElement('div')
                label.className = 'frontmatter-title'
                label.textContent = t('viewer.frontmatter')
                first.replaceWith(box)
                box.append(label, first)
            }
        }
        for (const table of article.querySelectorAll('table')) {
            const wrap = document.createElement('div')
            wrap.className = 'table-wrap'
            table.replaceWith(wrap)
            wrap.append(table)
        }
    }, [html, chat, language])
    return chat ? (
        <div ref={ref} className="ai-msg-md"/>
    ) : (
        <article ref={ref} className="markdown-sheet" tabIndex={0} aria-label={t('viewer.mdPreviewAria')}/>
    )
}
