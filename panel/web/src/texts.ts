import { createElement, Fragment, type ReactNode } from 'react'

// Texts for people. They are written in English and found by that in languages/*.json at the top of the project. Write whole sentences with {0} for
// whatever changes, because other languages put the parts in another order. tools/languages.mjs collects the texts and tells which translations are missing.

type File = { name: string; /** Whether someone who speaks the language has read all of it. */ checked: boolean; texts: Record<string, string | string[]> }
type Plain = string | number | null | undefined

const files = import.meta.glob<File>('../../../languages/*.json', { import: 'default' })
const path = (code: string) => `../../../languages/${code}.json`
const setting = 'boxkeeper-language'

/** What people can choose, each in its own language. */
export const languages: Record<string, string> = { en: 'English', de: 'Deutsch', es: 'Español', fr: 'Français', ru: 'Русский' }

const isKnown = (code: string | null) => code === 'en' || (code !== null && path(code) in files)

function chosen() {
  const saved = localStorage.getItem(setting)
  if (saved && isKnown(saved)) return saved
  return navigator.languages.map((l) => l.split('-')[0].toLowerCase()).find(isKnown) ?? 'en'
}

/** The language of these pages. The panel answers in it too. */
export const language = chosen()

// Everything that shows a text waits for this, so that a page never starts in the wrong language. Without its file, it is English.
const file = language === 'en' ? null : await files[path(language)]().catch(() => null)
const texts = file?.texts ?? {}
document.documentElement.lang = language

export const isChecked = file?.checked ?? true

/** Shows everything in another language, which takes a fresh start. */
export function switchTo(code: string) {
  localStorage.setItem(setting, code)
  location.reload()
}

/** Which form goes with a number. The addon (say.server.csx) and the panel (Texts.cs) have the same rules. */
function form(count: number) {
  if (language === 'fr') return count < 2 ? 0 : 1
  if (language !== 'ru') return count === 1 ? 0 : 1
  const last = count % 10
  const isTeen = count % 100 >= 11 && count % 100 <= 14
  return last === 1 && !isTeen ? 0 : last >= 2 && last <= 4 && !isTeen ? 1 : 2
}

const place = /\{(\d)\}/

function fill(text: string, parts: ReactNode[]): ReactNode {
  // Every other piece is the number of a part.
  const pieces = text.split(place).map((piece, i) => (i % 2 === 0 ? piece : parts[Number(piece)]))
  if (pieces.every((p) => p == null || typeof p === 'string' || typeof p === 'number')) return pieces.join('')
  return pieces.map((piece, i) => createElement(Fragment, { key: i }, piece))
}

/** A text in the language of these pages. The parts can be names and numbers, or elements such as a link. */
export function t(text: string, ...parts: Plain[]): string
export function t(text: string, ...parts: ReactNode[]): ReactNode
export function t(text: string, ...parts: ReactNode[]): ReactNode {
  const found = texts[text]
  if (parts.length === 0 && !found) return text // It may come from a module, and mean its brackets.
  return fill((Array.isArray(found) ? found[0] : found) || text, parts)
}

/** For texts that the server sends and that may be missing. They have one sentence on each line. */
export const maybe = (text: string | null | undefined) => text && text.split('\n').map((line) => t(line)).join(' ')

/** "A, B and C". */
export const listed = (names: string[]) => new Intl.ListFormat(language).format(names)

/** A text that depends on a number, which is {0}. "one" is the English text for 1. */
export function count(number: number, one: string, many: string, ...parts: Plain[]): string
export function count(number: number, one: string, many: string, ...parts: ReactNode[]): ReactNode
export function count(number: number, one: string, many: string, ...parts: ReactNode[]): ReactNode {
  const found = texts[many]
  const forms = typeof found === 'string' ? [found] : found
  return fill(forms?.[Math.min(form(number), forms.length - 1)] || (number === 1 ? one : many), [number, ...parts])
}
