import {useEffect, useRef, useState} from 'react'
import {t} from '../../i18n'
import {desktop} from '../dialogs'

const scheme = matchMedia('(prefers-color-scheme: dark)')

function isDark() {
    const theme = document.documentElement.dataset.theme
    return theme ? theme === 'dark' : scheme.matches
}

interface Props {
    search: string
    setSearch: (value: string) => void
    visible: number
    total: number
    active: number
}

export function Header({search, setSearch, visible, total, active}: Props) {
    const input = useRef<HTMLInputElement>(null)
    const toggle = useRef<HTMLButtonElement>(null)
    const [expanded, setExpanded] = useState(false)
    const [isDesktop, setIsDesktop] = useState(() => desktop.matches)
    const [dark, setDark] = useState(isDark)
    useEffect(() => {
        const change = () => setDark(isDark())
        const onViewport = () => setIsDesktop(desktop.matches)
        scheme.addEventListener('change', change)
        desktop.addEventListener('change', onViewport)
        return () => {
            scheme.removeEventListener('change', change)
            desktop.removeEventListener('change', onViewport)
        }
    }, [])

    function toggleTheme() {
        const next = dark ? 'light' : 'dark'
        document.documentElement.dataset.theme = next
        try {
            localStorage.setItem('paperoni-theme', next)
        } catch {
        }
        setDark(!dark)
    }

    const themeLabel = t(dark ? 'topbar.switchToPaperAria' : 'topbar.switchToDarkroomAria')
    const themeTitle = t(dark ? 'topbar.switchToPaperTitle' : 'topbar.switchToDarkroomTitle')
    const count = total === 1 ? t('header.docOne') : t('header.docMany', {count: total})
    const meta = active
        ? count + ' · ' + t('header.processing', {count: active})
        : total
            ? count
            : t('header.scanner')
    return (
        <header className="topbar">
            <div className="brand">
                <img className="brand-mark" src="/icon.svg" alt="" width="30" height="30" fetchPriority="high"/>
                <div className="brand-copy">
                    <h1>Paperoni</h1>
                    <p className="header-meta" aria-live="polite">
                        {meta}
                    </p>
                </div>
            </div>
            <div
                id="searchBar"
                className="search-bar"
                role="search"
                aria-label={t('topbar.filterAlbums')}
                hidden={!isDesktop && !expanded}
            >
                <label className="search-field" htmlFor="searchInput">
                    <span className="sr-only">{t('topbar.searchAlbums')}</span>
                    <svg viewBox="0 0 24 24" aria-hidden="true">
                        <circle cx="11" cy="11" r="6.5"/>
                        <path d="m16 16 4.5 4.5"/>
                    </svg>
                    <input
                        type="search"
                        id="searchInput"
                        ref={input}
                        value={search}
                        onChange={(e) => setSearch(e.target.value)}
                        onKeyDown={(e) => {
                            if (e.key !== 'Escape') return
                            e.preventDefault()
                            e.stopPropagation()
                            if (search) setSearch('')
                            else if (!desktop.matches) {
                                setExpanded(false)
                                toggle.current?.focus()
                            } else input.current?.blur()
                        }}
                        placeholder={t('topbar.searchPlaceholder')}
                        autoComplete="off"
                    />
                    <span className="filter-summary" aria-live="polite" hidden={!search.trim()}>
            {t('filter.summary', {visible, total})}
          </span>
                    <button
                        type="button"
                        id="clearSearch"
                        className="search-clear"
                        aria-label={t('topbar.clearSearch')}
                        hidden={!search}
                        onClick={() => {
                            setSearch('')
                            input.current?.focus()
                        }}
                    >
                        <svg viewBox="0 0 24 24" aria-hidden="true">
                            <path d="M6 6l12 12M18 6 6 18"/>
                        </svg>
                    </button>
                </label>
            </div>
            <nav className="toolbar-nav" aria-label={t('topbar.controls')}>
                <button
                    type="button"
                    id="searchToggle"
                    className="icon-btn"
                    aria-label={t('topbar.filterAlbums')}
                    aria-expanded={expanded}
                    ref={toggle}
                    onClick={() => {
                        setExpanded(!expanded)
                        if (expanded) setSearch('')
                        else requestAnimationFrame(() => input.current?.focus())
                    }}
                    aria-controls="searchBar"
                    title={t('topbar.filterAlbums')}
                >
                    <svg viewBox="0 0 24 24" aria-hidden="true">
                        <circle cx="11" cy="11" r="6.5"/>
                        <path d="m16 16 4.5 4.5"/>
                    </svg>
                </button>
                <button
                    type="button"
                    id="themeToggle"
                    className="icon-btn"
                    aria-pressed={dark}
                    title={themeTitle}
                    aria-label={themeLabel}
                    onClick={toggleTheme}
                >
                    <svg className="icon-sun" viewBox="0 0 24 24" aria-hidden="true">
                        <circle cx="12" cy="12" r="4.2"/>
                        <path
                            d="M12 2.5v2.3M12 19.2v2.3M4.9 4.9l1.6 1.6M17.5 17.5l1.6 1.6M2.5 12h2.3M19.2 12h2.3M4.9 19.1l1.6-1.6M17.5 6.5l1.6-1.6"/>
                    </svg>
                    <svg className="icon-moon" viewBox="0 0 24 24" aria-hidden="true">
                        <path d="M20.2 14.8A8.3 8.3 0 0 1 9.2 3.8a8.5 8.5 0 1 0 11 11Z"/>
                    </svg>
                </button>
                <button
                    type="button"
                    id="options"
                    onClick={() => document.querySelector<HTMLDialogElement>('#settings')?.showModal()}
                    className="icon-btn"
                    aria-label={t('topbar.settings')}
                    title={t('topbar.settings')}
                >
                    <svg viewBox="0 0 24 24" aria-hidden="true">
                        <path d="M3 7h4m6 0h8M3 17h10m6 0h2"/>
                        <circle cx="10" cy="7" r="2.6"/>
                        <circle cx="16" cy="17" r="2.6"/>
                    </svg>
                </button>
            </nav>
        </header>
    )
}
