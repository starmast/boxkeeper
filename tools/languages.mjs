#!/usr/bin/env node
// Looks after the translations in languages/*.json, which the addon, the panel and its pages share. Needs only Node.js.
//
//   node tools/languages.mjs check    Finds missing and wrong translations. Runs with the other checks on GitHub.
//   node tools/languages.mjs write    Puts the texts in each file in order, adds the missing ones and drops the unused ones. Then it writes the
//                                     addon's part to addon/core/languages, because a script in the game can't read other files.
//   node tools/languages.mjs list     Shows every text and where it is.
//
// A text is found by its English words. Where a number changes the sentence, a translation is a list: two forms for most languages, the first one for 1,
// and three for Russian. A missing translation is an empty one, and people see English there. docs/languages.md has more.
import { readdirSync, readFileSync, writeFileSync } from 'node:fs'
import { dirname, join, relative } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = join(dirname(fileURLToPath(import.meta.url)), '..')
const forms = { ru: 3 }
const formsOf = (language) => forms[language] ?? 2

const files = (folder, ending) => readdirSync(join(root, folder), { recursive: true, withFileTypes: true })
  .filter((f) => f.isFile() && f.name.endsWith(ending)).map((f) => join(f.parentPath, f.name))
  .filter((f) => !/[\\/](bin|obj|node_modules|tests|languages)[\\/]/.test(f)).sort()

/** Every string in a piece of code, with where it starts and ends. What is put into it becomes {0}, {1} and so on. */
function strings(code) {
  const found = []
  let at = 0
  const skip = (end) => (at = end < 0 ? code.length : end)

  function string(quote, isVerbatim, isFilled, start) {
    let text = ''
    let parts = 0
    while (at < code.length) {
      const c = code[at]
      if (isVerbatim && c === quote && code[at + 1] === quote) { text += quote; at += 2 }
      else if (c === quote) { at++; break }
      else if (c === '\\' && !isVerbatim) {
        const escapes = { n: '\n', t: '\t', r: '\r', 0: '\0' }
        text += escapes[code[at + 1]] ?? code[at + 1]
        at += 2
      } else if (isFilled === '{' && c === '{' && code[at + 1] === '{') { text += '{'; at += 2 }
      else if (isFilled === '{' && c === '}' && code[at + 1] === '}') { text += '}'; at += 2 }
      else if (isFilled && code.startsWith(isFilled, at)) {
        at += isFilled.length
        text += `{${parts++}}`
        until('}')
      } else { text += c; at++ }
    }
    found.push({ text, start, end: at, isFilled: !!isFilled, parts })
  }

  /** Goes through code up to a closing bracket. */
  function until(close) {
    let depth = 0
    while (at < code.length) {
      const c = code[at]
      const start = at
      if (code.startsWith('//', at)) skip(code.indexOf('\n', at))
      else if (code.startsWith('/*', at)) skip(code.indexOf('*/', at) + 2)
      else if (code.startsWith('$@"', at) || code.startsWith('@$"', at)) { at += 3; string('"', true, '{', start) }
      else if (code.startsWith('$"', at)) { at += 2; string('"', false, '{', start) }
      else if (code.startsWith('@"', at)) { at += 2; string('"', true, null, start) }
      else if (c === '"') { at++; string('"', false, null, start) }
      else if (c === "'") { const end = /^'(\\.[^']*|[^'\\])'/.exec(code.slice(at, at + 12)); at += end ? end[0].length : 1 }
      else if (c === close && depth === 0) { at++; return }
      else { if ('({['.includes(c)) depth++; else if (')}]'.includes(c)) depth--; at++ }
    }
  }
  until(null)
  return found.sort((a, b) => a.start - b.start)
}

/** Splits what is between a bracket and its end into the parts between commas. */
function parts(code, start) {
  const all = []
  let [depth, begin, quote] = [0, start, null]
  for (let i = start; i < code.length; i++) {
    const c = code[i]
    if (quote) { if (c === '\\') i++; else if (c === quote) quote = null }
    else if (`'"\``.includes(c)) quote = c
    else if ('({['.includes(c)) depth++
    else if (')}]'.includes(c)) { if (depth-- === 0) return [...all, code.slice(begin, i)] }
    else if (c === ',' && depth === 0) { all.push(code.slice(begin, i)); begin = i + 1 }
  }
  return all
}

const literal = (code) => {
  const [, quote, text] = /^\s*(['"])((?:\\.|(?!\1).)*)\1\s*$/.exec(code) ?? []
  return quote ? text.replace(/\\(.)/g, (_, c) => (c === 'n' ? '\n' : c)) : null
}

const hasWords = (text) => /[A-Za-z]{2}/.test(text.replace(/\{\d\}|\[Boxkeeper\]/g, ''))

/** Words for people start with a capital letter or have a space in them. Names in code don't. */
const isText = (text) => !/^[!.[]|; \}/.test(text) && text !== 'Boxkeeper' && /[A-Za-z]{2}/.test(text.replace(/\{\d\}/g, '')) && (/^[A-Z][a-z]+\W*$/.test(text) || (/[A-Za-z,.:!?}] [A-Za-z{"(]/.test(text) && !/^[a-z]+ [a-z]+\??( [a-z]+\??)*$/.test(text)))

const texts = new Map()
function add(text, where, isPlural = false) {
  const known = texts.get(text) ?? { places: [], isPlural, isInGame: false }
  known.places.push(where)
  known.isInGame ||= where.startsWith('addon')
  known.isPlural ||= isPlural
  texts.set(text, known)
}

function collect() {
  const place = (file, code, at) => `${relative(root, file).replaceAll('\\', '/')}:${code.slice(0, at).split('\n').length}`

  // The addon and the panel. A line with "not a text" in a comment is left out.
  const inCode = (file, isWanted) => {
    const code = readFileSync(file, 'utf8')
    const all = strings(code)

    // The compiler makes one text out of neighbours.
    for (let i = all.length - 2; i >= 0; i--) {
      const [one, next] = [all[i], all[i + 1]]
      if (!one.isFilled || !next.isFilled || !/^\s*\+\s*$/.test(code.slice(one.end, next.start))) continue
      one.text += next.text.replace(/\{(\d)\}/g, (_, n) => `{${Number(n) + one.parts}}`)
      one.parts += next.parts
      one.end = next.end
      all.splice(i + 1, 1)
    }
    const counted = new Map()
    for (const call of code.matchAll(/\b(?:BoxkeeperSay|Text)\.Count\(/g)) {
      const inside = parts(code, call.index + call[0].length)
      const second = call.index + call[0].length + inside[0].length + 1
      const third = second + inside[1].length + 1
      const [one, many] = [all.find((s) => s.start >= second), all.find((s) => s.start >= third)]
      counted.set(one, false).set(many, true)
    }
    // Whatever goes straight into the translator is a text, also a single small word such as "frozen". What it is compared with isn't.
    const said = new Set()
    for (const call of code.matchAll(/\bBoxkeeperSay\.It\(/g)) {
      const start = call.index + call[0].length
      const end = start + parts(code, start)[0].length
      for (const s of all) if (s.start >= start && s.end <= end && !/([=!]=|\w\() *$/.test(code.slice(start, s.start)) && hasWords(s.text)) said.add(s)
    }
    // Words that only get there through a variable are listed in a comment.
    for (const list of code.matchAll(/\/\/ texts: (.+)/g)) for (const text of list[1].trim().split(', ')) add(text, place(file, code, list.index))

    for (const s of all) {
      if (counted.get(s) === false) continue
      const line = code.slice(code.lastIndexOf('\n', s.start) + 1, (code.indexOf('\n', s.end) + 1 || code.length + 1) - 1)
      if (counted.get(s) || said.has(s) && !/\/\/ not a text/.test(line) || (isText(s.text) && isWanted(s, line, code))) add(s.text, place(file, code, s.start), counted.get(s))
    }
  }
  const isAside = (line) => /\/\/ not a text|GameObject\(|NewScreen\(/.test(line)
  // The debug file is always in English, like everything in the console.
  for (const file of [...files('addon/core', '.csx'), ...files('addon/games', '.csx'), ...files('addon/modules', '.csx')])
    inCode(file, (s, line) => !isAside(line) && !/debug\.server\.csx$/.test(file) && !/\bLog\.|\bBoxkeeperDebug\.|\bAttempt\( "|Exception\(|\[\w+\(/.test(line))
  // Where the panel talks to its database, only what is marked as a text is one. The rest is for the database, or for whoever starts the panel.
  // The details for a report are always in English.
  const isStorage = (file) => /[\\/]Storage[\\/]|(ProblemReport|DebugLogs|Hiding|PageErrors)\.cs$/.test(file)
  for (const file of files('panel/src/Boxkeeper.Panel', '.cs'))
    inCode(file, (s, line) => !isAside(line) && (!isStorage(file) || /\bText Text =>/.test(line)) && (s.isFilled || /new\("panel\.\w+", "/.test(line)) && !/\blogger\.|\blog\.Write\(|Console\.(Error\.)?WriteLine|\bsay\(|InvalidOperationException\(|SELECT |DELETE |UPDATE |ALTER TABLE |CREATE INDEX |json_extract|AND \(|"Bearer/.test(line))

  // The modules that come with Boxkeeper.
  for (const file of files('addon/modules', 'module.json')) {
    const about = JSON.parse(readFileSync(file, 'utf8'))
    for (const text of [about.name, about.about]) if (text) add(text, place(file, '', 0))
  }

  // The pages.
  for (const file of [...files('panel/web/src', '.tsx'), ...files('panel/web/src', '.ts')]) {
    const code = readFileSync(file, 'utf8')
    for (const call of code.matchAll(/(?<![\w.])(t|count)\(/g)) {
      const inside = parts(code, call.index + call[0].length)
      const text = literal(inside[call[1] === 't' ? 0 : 2] ?? '')
      if (text !== null) add(text, place(file, code, call.index), call[1] === 'count')
    }
  }
  return new Map([...texts].sort(([a], [b]) => (a.toLowerCase() < b.toLowerCase() ? -1 : a.toLowerCase() > b.toLowerCase() ? 1 : a < b ? -1 : 1)))
}

/** Steam cuts what a kicked player reads after about this many bytes, and a Russian letter takes two. */
const mostWhenKicked = 125
const kicks = [
  ["You can't join this server. If you think that's a mistake, ask the staff."],
  ["This server has a whitelist and you aren't on it."],
  ['The last places are kept for staff and supporters.'],
  ['You were kicked. Reason: {0}'],
  // Whoever is banned has to see all of the address. A reason only needs to fit in part.
  ['Banned for good (#{0}).', 'Appeal: {0}.', 'Reason: {0}'],
  ['Banned, {0} left (#{1}).', 'Appeal: {0}.', 'Reason: {0}'],
]

const languages = () => readdirSync(join(root, 'languages')).filter((f) => f.endsWith('.json')).map((f) => f.slice(0, -5)).sort()
const pathOf = (language) => join(root, 'languages', language + '.json')
const read = (path) => { try { return readFileSync(path, 'utf8') } catch { return null } }
const places = (text) => [...new Set(text.match(/\{\d\}/g))].sort().join('')

/** The addon's part, as a script. */
function script(language, file, all) {
  const known = [...all].filter(([text, t]) => t.isInGame && isDone(file.texts[text]))
  const json = JSON.stringify(Object.fromEntries(known.map(([text]) => [text, [file.texts[text]].flat()])))
  const name = language[0].toUpperCase() + language.slice(1)
  return `/// <summary>Written by tools/languages.mjs from languages/${language}.json. Change that file instead.</summary>
public static class BoxkeeperTexts${name}
{
	public const string Json = @"${json.replaceAll('"', '""')}";
}
`
}
const list = (codes) => `/// <summary>Written by tools/languages.mjs. The languages that the game's texts come in.</summary>
public static class BoxkeeperLanguages
{
	public static readonly string[] All = { ${['en', ...codes].map((c) => `"${c}"`).join(', ')} };

	/// <summary>The translations of a language, or null.</summary>
	public static string Of( string language ) => language switch
	{
${codes.map((c) => `		"${c}" => BoxkeeperTexts${c[0].toUpperCase() + c.slice(1)}.Json,`).join('\n')}
		_ => null,
	};
}
`
const isDone = (translation) => (Array.isArray(translation) ? translation.length > 0 && translation.every(Boolean) : !!translation)
const generated = (all) => {
  const codes = languages()
  return [['all', list(codes)], ...codes.map((c) => [c, script(c, JSON.parse(read(pathOf(c))), all)])].map(([name, text]) => [join(root, 'addon/core/languages', name + '.server.csx'), text])
}

const all = collect()
const action = process.argv[2]
if (action === 'list') {
  for (const [text, t] of all) console.log(`${t.isPlural ? '#' : ' '} ${t.isInGame ? 'game' : '    '} ${text}\t${t.places[0]}`)
} else if (action === 'write') {
  for (const language of languages()) {
    const file = JSON.parse(read(pathOf(language)))
    const sorted = {}
    for (const [text, t] of all) sorted[text] = file.texts[text] ?? (t.isPlural ? Array(formsOf(language)).fill('') : '')
    writeFileSync(pathOf(language), JSON.stringify({ ...file, texts: sorted }, null, 2) + '\n')
  }
  for (const [path, text] of generated(all)) writeFileSync(path, text)
} else if (action === 'check') {
  const problems = []
  for (const language of languages()) {
    const file = JSON.parse(read(pathOf(language)))
    const say = (what, text) => problems.push(`languages/${language}.json: ${what}: ${JSON.stringify(text)}`)
    for (const [text, t] of all) {
      const translation = file.texts[text]
      if (!isDone(translation)) { say('missing', text); continue }
      if (Array.isArray(translation) !== t.isPlural) say(t.isPlural ? 'needs a form for each kind of number' : 'needs only one form', text)
      else if (t.isPlural && translation.length !== formsOf(language)) say(`needs ${formsOf(language)} forms`, text)
      for (const [i, form] of [translation].flat().entries()) {
        // Languages in which the first form is only for 1 can leave the number out there.
        const [wanted, has] = [places(text), places(form)]
        if (has !== wanted && !(t.isPlural && i === 0 && language !== 'ru' && has === wanted.replace('{0}', ''))) say('has other places for its parts', text)
      }
    }
    for (const kick of kicks) {
      // An address of 40 letters, a number of a ban of 6, and a length such as "12 months".
      const said = kick.map((text) => (file.texts[text] || text).replace(/\{(\d)\}/g, (_, n) => 'x'.repeat(text.startsWith('Appeal') ? 40 : text.startsWith('Reason') || text.endsWith('Reason: {0}') ? 12 : text.startsWith('Banned,') && n === '0' ? 16 : 6))).join(' ')
      if (Buffer.byteLength(said) > mostWhenKicked) say(`too long for someone who is kicked (${Buffer.byteLength(said)} bytes, at most ${mostWhenKicked})`, kick.join(' '))
      for (const text of kick) if (!all.has(text)) say('is a text for people who are kicked, but not used any more', text)
    }
    for (const text of Object.keys(file.texts)) if (!all.has(text)) say('not used any more', text)
  }
  for (const [path, text] of generated(all)) if (read(path) !== text) problems.push(`${relative(root, path).replaceAll('\\', '/')} isn't up to date. Run: node tools/languages.mjs write`)
  if (problems.length > 0) {
    console.error(problems.slice(0, 60).join('\n') + `\n${problems.length} problems with the translations.`)
    process.exitCode = 1
  } else console.log(`${all.size} texts in ${languages().length} languages.`)
} else {
  console.error('Say what to do: check, write or list.')
  process.exitCode = 1
}
