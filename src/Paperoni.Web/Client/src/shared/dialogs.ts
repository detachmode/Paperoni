import type {MouseEvent} from 'react'

export const desktop = matchMedia('(min-width: 960px)')

export function backdrop(e: MouseEvent<HTMLDialogElement>) {
    if (e.target === e.currentTarget) e.currentTarget.close()
}

export function closeDialog(e: MouseEvent<HTMLButtonElement>) {
    e.currentTarget.closest('dialog')?.close()
}
