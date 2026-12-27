export function copyText(text: string) {
    if (navigator.clipboard && window.isSecureContext) {
        return navigator.clipboard.writeText(text)
    }
    const host = document.querySelector('dialog[open]') || document.body
    const previous = document.activeElement
    const area = document.createElement('textarea')
    area.value = text
    area.setAttribute('readonly', '')
    area.style.position = 'fixed'
    area.style.top = '0'
    area.style.left = '0'
    area.style.opacity = '0'
    host.append(area)
    area.focus()
    area.select()
    area.setSelectionRange(0, text.length)
    const ok = document.execCommand('copy')
    area.remove()
    if (previous instanceof HTMLElement && document.contains(previous)) previous.focus()
    return ok ? Promise.resolve() : Promise.reject()
}
