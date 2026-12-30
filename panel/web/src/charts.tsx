import { useEffect, useRef, useState, type KeyboardEvent, type PointerEvent } from 'react'
import { useServer } from './commands'
import { fullDate, size } from './format'
import { useData } from './live'
import { t } from './texts'
import { Empty, Loading, Panel, Switch } from './ui'

type Sample = { at: number; players: number | null; cpu: number | null; memory: number | null }
type Samples = { from: number; to: number; step: number; points: Sample[] }
type Period = 'day' | 'week' | 'month' | 'year'
type Measure = { key: 'players' | 'cpu' | 'memory'; name: string; note?: string; /** The points are averages, so the highest of them doesn't say much. */ isAverage?: boolean; format: (value: number) => string; /** The top of the scale is never lower than this. */ least: number; /** Numbers that a scale of this measure can go up in are these, times 1, 10, 100 and so on. */ unit: number }

const measures: Measure[] = [
  { key: 'players', name: t('Players'), format: (v) => String(Math.round(v)), least: 4, unit: 1 },
  { key: 'cpu', name: t('Processor'), note: t('100% is one core'), isAverage: true, format: (v) => `${Math.round(v)}%`, least: 100, unit: 1 },
  { key: 'memory', name: t('Memory'), format: (v) => (v === 0 ? '0' : size(v)), least: 1e9, unit: 1e8 },
]

/** How many minutes this computer's clock is ahead of UTC. */
const ahead = -new Date().getTimezoneOffset()

/** How busy the server was. Processor and memory are only known where the panel can also start the server. */
export function Charts() {
  const { server, path } = useServer()
  const [period, setPeriod] = useState<Period>('day')
  const [at, setAt] = useState<number | null>(null)
  const { data, error } = useData<Samples>(`${path}/samples?period=${period}&offset=${ahead}`, 'samples')

  // Until the next period arrives, the last one stays, so the page doesn't jump.
  const [shown, setShown] = useState(data)
  if (data && data !== shown) setShown(data)
  const isKnown = (key: Measure['key']) => shown?.points.some((p) => p[key] !== null)
  const choose = (next: Period) => {
    setPeriod(next)
    setAt(null)
  }

  return (
    <Panel title={t('Over time')} action={<Switch<Period> label={t('Period')} options={[['day', t('Day')], ['week', t('Week')], ['month', t('Month')], ['year', t('Year')]]} value={period} onChange={choose} />}>
      {!shown ? <Loading error={error} /> : shown.points.length === 0 ? <Empty>{t('Nothing was written down in this time. The panel does that every five minutes while the server is on.')}</Empty> : (
        <div className={data ? 'charts' : 'charts old'}>
          {measures.filter((m) => m.key === 'players' || isKnown(m.key)).map((m) => <Chart key={m.key} measure={m} samples={shown} at={at} onPoint={setAt} />)}
          <Numbers samples={shown} measures={measures.filter((m) => m.key === 'players' || isKnown(m.key))} />
          {!server.canPower && <p className="note">{t("The panel can't see how much of its computer this server uses.")}</p>}
        </div>
      )}
    </Panel>
  )
}

/** The time one point stands for. */
function span(at: number, step: number) {
  if (step >= 86400) return new Date(at * 1000).toLocaleDateString(undefined, { dateStyle: 'medium' })
  if (step <= 300) return fullDate(at)
  return `${fullDate(at)} – ${new Date((at + step) * 1000).toLocaleTimeString(undefined, { timeStyle: 'short' })}`
}

const height = 130
const left = 52
const right = 8
const top = 8
const bottom = 22

function Chart({ measure, samples, at, onPoint }: { measure: Measure; samples: Samples; at: number | null; onPoint: (at: number | null) => void }) {
  const box = useRef<HTMLDivElement>(null)
  const [width, setWidth] = useState(0)
  useEffect(() => {
    const watcher = new ResizeObserver(([entry]) => setWidth(Math.floor(entry.contentRect.width)))
    watcher.observe(box.current!)
    return () => watcher.disconnect()
  }, [])

  const { from, to, step } = samples
  const points = samples.points.flatMap((p) => (p[measure.key] === null ? [] : [{ at: p.at, value: p[measure.key]! }]))
  const most = points.reduce((a, b) => (b.value > a.value ? b : a), points[0])
  const scale = ticks(Math.max(measure.least, most?.value ?? 0), measure.unit)
  const x = (time: number) => left + ((time - from) / Math.max(1, to - from)) * (width - left - right)
  const y = (value: number) => top + (1 - value / scale.at(-1)!) * (height - top - bottom)

  // The line breaks where the server was off.
  const parts: (typeof points)[] = []
  for (const point of points) {
    const last = parts.at(-1)
    if (last && point.at - last.at(-1)!.at <= step) last.push(point)
    else parts.push([point])
  }
  const line = (part: typeof points) => part.map((p, i) => `${i ? 'L' : 'M'}${x(p.at).toFixed(1)} ${y(p.value).toFixed(1)}`).join('')

  const chosen = at === null ? undefined : points.find((p) => p.at === at)
  const nearest = (time: number) => points.reduce((a, b) => (Math.abs(b.at - time) < Math.abs(a.at - time) ? b : a), points[0])?.at ?? null
  const follow = (e: PointerEvent<HTMLDivElement>) => {
    const place = e.clientX - e.currentTarget.getBoundingClientRect().left
    onPoint(nearest(from + ((place - left) / Math.max(1, width - left - right)) * (to - from)))
  }
  const walk = (e: KeyboardEvent) => {
    const now = points.findIndex((p) => p.at === at)
    const next = { ArrowLeft: now < 0 ? points.length - 1 : Math.max(0, now - 1), ArrowRight: now < 0 ? 0 : Math.min(points.length - 1, now + 1), Home: 0, End: points.length - 1 }[e.key]
    if (next === undefined) return
    e.preventDefault()
    onPoint(points[next]?.at ?? null)
  }

  const gist = !most ? t('nothing was written down') : measure.isAverage ? t('{0} on average', measure.format(points.reduce((sum, p) => sum + p.value, 0) / points.length)) : t('at most {0}', measure.format(most.value))
  return (
    <figure className="chart">
      <figcaption><strong>{measure.name}</strong> <span className="note">{gist}{measure.note && ` · ${measure.note}`}</span></figcaption>
      <div ref={box} className="plot" role="img" tabIndex={0} aria-label={t('{0}: {1}. All the numbers are in the table below.', measure.name, gist)}
        onPointerMove={follow} onPointerDown={follow} onPointerLeave={() => onPoint(null)} onKeyDown={walk} onBlur={() => onPoint(null)}>
        {width > 0 && (
          <svg width={width} height={height} aria-hidden="true">
            {scale.map((value) => (
              <g key={value}>
                <line className="grid" x1={left} x2={width - right} y1={y(value)} y2={y(value)} />
                <text x={left - 8} y={y(value)} dy="0.32em" textAnchor="end">{measure.format(value)}</text>
              </g>
            ))}
            {times(from, to, (width - left - right) / 70).map(([time, text]) => <text key={time} x={x(time)} y={height - 5} textAnchor="middle">{text}</text>)}
            {parts.map((part) => part.length === 1 ? <circle key={part[0].at} className="dot" cx={x(part[0].at)} cy={y(part[0].value)} r={2} /> : (
              <g key={part[0].at}>
                <path className="area" d={`${line(part)}L${x(part.at(-1)!.at).toFixed(1)} ${y(0)}L${x(part[0].at).toFixed(1)} ${y(0)}Z`} />
                <path className="line" d={line(part)} />
              </g>
            ))}
            {chosen && (
              <>
                <line className="cursor" x1={x(chosen.at)} x2={x(chosen.at)} y1={top} y2={height - bottom} />
                <circle className="dot ring" cx={x(chosen.at)} cy={y(chosen.value)} r={5} />
              </>
            )}
          </svg>
        )}
        {chosen && <Tip x={x(chosen.at)} width={width} value={measure.format(chosen.value)} text={span(chosen.at, step)} />}
      </div>
    </figure>
  )
}

/** Beside the pointer, on the side where there is room. */
function Tip({ x, width, value, text }: { x: number; width: number; value: string; text: string }) {
  return <div className="tip" style={x < width / 2 ? { left: x + 10 } : { right: width - x + 10 }}><strong>{value}</strong> <span>{text}</span></div>
}

function Numbers({ samples, measures }: { samples: Samples; measures: Measure[] }) {
  const [open, setOpen] = useState(false)
  return (
    <details onToggle={(e) => setOpen(e.currentTarget.open)}>
      <summary>{t('All the numbers')}</summary>
      {open && (
        <div className="numbers">
          <table>
            <thead><tr><th>{t('When')}</th>{measures.map((m) => <th key={m.key} className="number">{m.name}</th>)}</tr></thead>
            <tbody>
              {samples.points.toReversed().map((p) => (
                <tr key={p.at}>
                  <td>{span(p.at, samples.step)}</td>
                  {measures.map((m) => <td key={m.key} className="number" data-label={m.name}>{p[m.key] === null ? '–' : m.format(p[m.key]!)}</td>)}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </details>
  )
}

/** Round numbers from 0 to at least the highest value, three or four steps. */
function ticks(most: number, unit: number) {
  let step = unit
  for (let i = 0; most / step > 4; i++) step = unit * [1, 2, 5][i % 3] * 10 ** Math.floor(i / 3)
  const all = [0]
  while (all.at(-1)! < most) all.push(all.length * step)
  return all
}

/** Where the scale of time gets a label, on round moments of the viewer's own clock. */
function times(from: number, to: number, room: number): [number, string][] {
  const hours = (to - from) / 3600
  const at = new Date(from * 1000)
  const all: [number, string][] = []
  const add = (options: Intl.DateTimeFormatOptions, next: () => void) => {
    for (next(); at.getTime() / 1000 <= to; next()) all.push([at.getTime() / 1000, at.toLocaleString(undefined, options)])
  }
  at.setMinutes(0, 0, 0)
  if (hours <= 25) {
    const every = [2, 3, 4, 6, 12].find((h) => 24 / h <= room) ?? 12
    add({ hour: 'numeric', minute: '2-digit' }, () => at.setHours((Math.floor(at.getHours() / every) + 1) * every))
  } else if (hours <= 24 * 32) {
    const every = [1, 2, 5, 7, 10, 15].find((d) => hours / 24 / d <= room) ?? 15
    at.setHours(0)
    add(every === 1 ? { weekday: 'short' } : { day: 'numeric', month: 'short' }, () => at.setDate(at.getDate() + (all.length ? every : 1)))
  } else {
    const every = [1, 2, 3, 4, 6].find((m) => 12 / m <= room) ?? 6
    at.setHours(0)
    at.setDate(1)
    add({ month: 'short' }, () => at.setMonth(at.getMonth() + (all.length ? every : 1)))
  }
  // One at the very edge would be cut off.
  const margin = (to - from) * 0.025
  return all.filter(([time]) => time > from + margin && time < to - margin)
}
