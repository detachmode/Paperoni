import en from './locales/en'
import {useSyncExternalStore} from 'react'

const STORAGE_KEY = 'paperoni-lang'

export const SUPPORTED_LANGUAGES = [
    {code: 'en', label: 'English'},
    {code: 'de', label: 'Deutsch'},
    {code: 'es', label: 'Español'},
    {code: 'fr', label: 'Français'},
    {code: 'it', label: 'Italiano'},
    {code: 'pt', label: 'Português'},
    {code: 'ja', label: '日本語'},
    {code: 'zh', label: '中文'},
]

const SUPPORTED_CODES = new Set(SUPPORTED_LANGUAGES.map((l) => l.code))

function matchLanguageTag(tag: string) {
    if (!tag || typeof tag !== 'string') return null
    const primary = tag.trim().toLowerCase().split(/[-_]/)[0]
    return SUPPORTED_CODES.has(primary) ? primary : null
}

export function detectBrowserLanguage() {
    const candidates =
        Array.isArray(navigator.languages) && navigator.languages.length
            ? navigator.languages
            : [navigator.language]
    for (const tag of candidates) {
        const matched = matchLanguageTag(tag)
        if (matched) return matched
    }
    return 'en'
}

function getSavedLanguagePreference() {
    try {
        const saved = localStorage.getItem(STORAGE_KEY)
        if (saved === 'auto' || (saved && SUPPORTED_CODES.has(saved))) return saved
    } catch {
        // Ignore storage restrictions in private browsing.
    }
    return 'auto'
}

function resolveLanguage(preference: string) {
    return preference === 'auto' ? detectBrowserLanguage() : preference
}

type Dictionary = Record<string, string>
const locales = import.meta.glob<Dictionary>(['./locales/*.ts', '!./locales/en.ts'], {import: 'default'})
let dictionary: Dictionary = en
let preference = getSavedLanguagePreference()
let active = 'en'
const listeners = new Set<() => void>()

export function onLanguageChange(listener: () => void) {
    listeners.add(listener)
    return () => {
        listeners.delete(listener)
    }
}

export function useLanguage() {
    return useSyncExternalStore(onLanguageChange, () => active + ':' + preference)
}

export function getLanguage() {
    return active
}

export function getLanguagePreference() {
    return preference
}

export function t(key: string, vars?: Record<string, string | number>) {
    let value = dictionary[key] ?? (en as Dictionary)[key] ?? key
    for (const [name, replacement] of Object.entries(vars ?? {}))
        value = value.replaceAll('{' + name + '}', String(replacement))
    return value
}

export function translateStatus(status: string) {
    return dictionary['status.' + status] ?? (en as Dictionary)['status.' + status] ?? status
}

export function translateStepState(state: string) {
    return dictionary['stepState.' + state] ?? (en as Dictionary)['stepState.' + state] ?? state
}

export async function loadLanguage() {
    const language = resolveLanguage(preference)
    const load = locales['./locales/' + language + '.ts']
    const next = load ? await load().catch(() => en) : en
    if (resolveLanguage(preference) !== language) return
    dictionary = next
    active = language
    document.documentElement.lang = language
    for (const listener of listeners) listener()
}

export function setLanguagePreference(next: string) {
    preference = SUPPORTED_CODES.has(next) ? next : 'auto'
    try {
        if (preference === 'auto') localStorage.removeItem(STORAGE_KEY)
        else localStorage.setItem(STORAGE_KEY, preference)
    } catch {
    }
    void loadLanguage()
}

window.addEventListener('languagechange', () => {
    if (preference === 'auto') void loadLanguage()
})
