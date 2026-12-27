import {getLanguage, t} from '../i18n'
import type {Album} from './api'

let locale: string
let dates: Intl.DateTimeFormat, months: Intl.DateTimeFormat, times: Intl.DateTimeFormat

function update() {
    if (locale === getLanguage()) return
    locale = getLanguage()
    dates = new Intl.DateTimeFormat(locale, {month: 'short', day: 'numeric', year: 'numeric'})
    months = new Intl.DateTimeFormat(locale, {month: 'long', year: 'numeric'})
    times = new Intl.DateTimeFormat(locale, {hour: '2-digit', minute: '2-digit'})
}

export function dateLabel(iso: string) {
    update()
    return dates.format(new Date(iso))
}

export function monthLabel(iso: string) {
    update()
    return months.format(new Date(iso))
}

export function timeLabel(iso: string) {
    update()
    return times.format(new Date(iso))
}

export function formatBytes(bytes: number | null) {
    if (!bytes || bytes < 0) return ''
    if (bytes < 1024) return bytes + ' B'
    if (bytes < 1024 * 1024) return Math.round(bytes / 1024) + ' KB'
    return (bytes / (1024 * 1024)).toFixed(1) + ' MB'
}

export function formatDuration(seconds: number | null) {
    if (seconds === null || seconds === undefined || Number.isNaN(seconds)) return ''
    if (seconds >= 60) {
        const mins = Math.floor(seconds / 60)
        const rem = Math.round(seconds % 60)
        return mins + 'm ' + rem + 's'
    }
    return seconds < 0.1 && seconds > 0 ? '<0.1s' : seconds.toFixed(1) + 's'
}

export function dayLabel(isoDate: string) {
    const target = new Date(isoDate)
    const now = new Date()
    const startOfDay = (d: Date) => new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime()
    const diffDays = Math.round((startOfDay(now) - startOfDay(target)) / 86400000)
    if (diffDays === 0) return t('date.today')
    if (diffDays === 1) return t('date.yesterday')
    return dateLabel(isoDate)
}

export function title(album: Album) {
    return (
        album.name || (Number(album.id) > 0 ? t('card.telegramAlbum', {id: album.id}) : t('card.photoAlbum'))
    )
}

export function statusMessage(status: string) {
    const key = 'msg.' + status
    const translated = t(key)
    return translated === key ? '' : translated
}
