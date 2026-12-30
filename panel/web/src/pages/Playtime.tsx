import { useState } from 'react'
import { post, remove, type Actor } from '../api'
import { useServer } from '../commands'
import { actorName, ago, fullDate } from '../format'
import { useAct, useFrame } from '../frame'
import { useData } from '../live'
import { count, t } from '../texts'
import { Ask, Empty, Field, Loading, Panel } from '../ui'
import { useNow } from '../useNow'
import { PlayerLink } from './Players'

type Rule = { id: string; rank: string; rankName: string; hours: number; where: string; whereName: string; problem: string | null; people: number | null; canChange: boolean }
type Place = { id: string; name: string; ranks: { id: string; name: string }[] }
type Excluded = { steamId: string; name: string; by: Actor | null; at: number; isEverywhere: boolean; canChange: boolean }
type Playtime = { isKnown: boolean | null; rules: Rule[]; places: Place[]; excluded: Excluded[] }

/** Ranks that people get by themselves once they have played long enough. */
export function PlaytimeRanks() {
  const { path } = useServer()
  const { open } = useFrame()
  const { act, busy } = useAct()
  const now = useNow()
  const { data, error, reload } = useData<Playtime>(path + '/playtime', 'shared', 'ranks', 'activity', 'server')
  if (data && data.rules.length + data.places.length + data.excluded.length === 0) return null

  const edit = (rule?: Rule) => open((close) => <RuleForm path={path} rule={rule} places={data!.places} onDone={reload} onClose={close} />)
  const erase = (rule: Rule) => open((close) => (
    <Ask title={t('Stop giving out {0} for playing?', rule.rankName)} action={t('Stop')} danger onClose={close} run={async () => {
      await remove(`${path}/playtime/${rule.id}`)
      reload()
    }}>
      <p>{t('Everyone who only has this rank for the time they played loses it.')}</p>
    </Ask>
  ))
  const allow = (person: Excluded) => void act(async () => {
    await post(`${path}/players/${person.steamId}/playtime`, { isExcluded: false, everywhere: person.isEverywhere })
    reload()
  }, t('{0} can get ranks for playing again.', person.name))

  return (
    <Panel title={t('Ranks by playtime')} action={data && data.places.length > 0 && <button onClick={() => edit()}>{t('Add a rank')}</button>}
      note={t('People get these ranks by themselves once they have played long enough. All the time that the panel knows about counts. Someone with a stronger rank keeps it.')}>
      {data?.isKnown === false && <p className="notice">{t('The addon on this server is too old for this. Update it first.')}</p>}
      {!data ? <Loading error={error} /> : data.rules.length === 0 ? <Empty>{t('Nobody gets a rank for playing yet.')}</Empty> : (
        <table>
          <thead><tr><th>{t('Rank')}</th><th>{t('Time needed')}</th><th>{t('Where the time counts')}</th><th className="number">{t('People')}</th><th><span className="hidden">{t('Actions')}</span></th></tr></thead>
          <tbody>
            {data.rules.map((r) => (
              <tr key={r.id}>
                <td className="wrap"><strong>{r.rankName}</strong>{r.problem && <small className="warn">{r.problem}</small>}</td>
                <td data-label={t('Time needed')}>{count(r.hours, '1 hour', '{0} hours')}</td>
                <td data-label={t('Where the time counts')}>{r.whereName}</td>
                <td className="number" data-label={t('People')}>{r.people ?? '–'}</td>
                <td className="actions">
                  {r.canChange && <button onClick={() => edit(r)} aria-label={t('Change the time needed for {0}', r.rankName)}>{t('Change')}</button>}
                  {r.canChange && <button className="danger" onClick={() => erase(r)} aria-label={t('Stop giving out {0} for playing', r.rankName)}>{t('Remove')}</button>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {data && data.excluded.length > 0 && (
        <>
          <h3>{t('Never get one')}</h3>
          <table>
            <thead><tr><th>{t('Name')}</th><th>{t('Decided by')}</th><th><span className="hidden">{t('Actions')}</span></th></tr></thead>
            <tbody>
              {data.excluded.map((e) => (
                <tr key={e.steamId + e.isEverywhere}>
                  <td><PlayerLink {...e} />{e.isEverywhere && <small>{t('on all servers')}</small>}</td>
                  <td data-label={t('Decided by')}>{actorName(e.by)} <small title={fullDate(e.at)}>{ago(e.at, now)}</small></td>
                  <td className="actions">{e.canChange && <button disabled={busy} onClick={() => allow(e)} aria-label={t('Let {0} get ranks for playing again', e.name)}>{t('Allow again')}</button>}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </>
      )}
    </Panel>
  )
}

function RuleForm({ path, rule, places, onDone, onClose }: { path: string; rule?: Rule; places: Place[]; onDone: () => void; onClose: () => void }) {
  const usable = places.filter((p) => p.ranks.length > 0)
  const [where, setWhere] = useState(rule?.where ?? usable[0]?.id ?? places[0].id)
  const [chosen, setChosen] = useState(rule?.rank ?? '')
  const [hours, setHours] = useState(String(rule?.hours ?? 20))
  const ranks = places.find((p) => p.id === where)?.ranks ?? []
  const rank = ranks.some((r) => r.id === chosen) ? chosen : (ranks[0]?.id ?? '')
  const number = Number(hours)
  const isRight = Number.isInteger(number) && number >= 1 && number <= 10000
  const { data } = useData<{ people: number }>(isRight ? `${path}/playtime/count?hours=${number}&where=${where}` : null)
  return (
    <Ask title={rule ? t('Change the time needed for {0}', rule.rankName) : t('Give out a rank for playing')} action={t('Save')} valid={rank !== '' && isRight} onClose={onClose} run={async () => {
      await post(path + '/playtime', { id: rule?.id ?? null, rank, hours: number, where })
      onDone()
    }}>
      {places.length > 1 && (
        <Field label={t('Where the time counts')} help={t('Time on all of these servers is added up, and the rank counts on all of them. For several servers it has to be a shared rank.')}>
          <select value={where} onChange={(e) => setWhere(e.target.value)}>{places.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}</select>
        </Field>
      )}
      {ranks.length > 0
        ? <Field label={t('Rank')} help={t('Only ranks without permissions for staff, and weaker than all ranks that have them.')}><select value={rank} onChange={(e) => setChosen(e.target.value)}>{ranks.map((r) => <option key={r.id} value={r.id}>{r.name}</option>)}</select></Field>
        : <p className="notice">{t('There is no rank for this yet. It must not have permissions for staff, and has to be weaker than all ranks that have them.')}</p>}
      <Field label={t('Hours')} help={isRight && data ? count(data.people, '1 person who was on this server has played that long.', '{0} people who were on this server have played that long.') : t('A number from 1 to {0}.', '10000')}>
        <input type="number" min={1} max={10000} value={hours} onChange={(e) => setHours(e.target.value)} required />
      </Field>
    </Ask>
  )
}
