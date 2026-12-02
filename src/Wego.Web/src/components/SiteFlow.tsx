import type { Entry, Site, SiteDocument, StatusChange } from '../api/types'
import { ACTIVITIES } from '../lib/activities'
import { formatDate, todayIso } from '../lib/dates'

type StepState = 'done' | 'now' | 'planned' | 'open' | 'declined'

interface Step {
  key: string
  title: string
  state: StepState
  when?: string
  lines: string[]
  /** The protocol of the visit, to open. */
  link?: { href: string; label: string }
}

/** "2026-11-14T09:12:00Z" -> "2026-11-14" (local day). */
const dayOf = (iso: string) => {
  const d = new Date(iso)
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
}

const time = (entry: Entry) => (entry.startTime ? ` · ${entry.startTime.slice(0, 5)}` : '')

/**
 * The way of a site from the enquiry on: when each step of the offer phase was (or is planned) and by whom, the
 * order (or the no), the construction phase and done. From what the plan and the status log know already.
 */
export function buildFlow(site: Site, entries: Entry[], history: StatusChange[], planner: string | null, documents: SiteDocument[]): Step[] {
  const today = todayIso()
  const steps: Step[] = []
  const created = history.find((h) => h.from === null)
  const requested = site.requestedOn ?? (created ? dayOf(created.changedAt) : null)
  steps.push({
    key: 'Anfrage',
    title: 'Anfrage',
    state: requested ? 'done' : 'open',
    when: requested ? formatDate(requested) : undefined,
    lines: [planner ? `Planer: ${planner}` : '', (site.scope ?? []).join(', ')].filter(Boolean),
  })

  // The steps of the offer phase after the enquiry, as kept under Verwaltung.
  const protocol = documents.find((d) => d.kind.startsWith('Besichtigung'))
  for (const activity of ACTIVITIES.filter((a) => a.phase === 'Angebot' && a.value !== 'Anfrage')) {
    const own = entries.filter((e) => e.activity === activity.value).sort((a, b) => a.date.localeCompare(b.date) || (a.startTime ?? '').localeCompare(b.startTime ?? ''))
    const first = own[0]
    const who = [...new Set(own.map((e) => e.employeeName).filter(Boolean))]
    steps.push({
      key: activity.value,
      title: activity.label,
      state: !first ? 'open' : own.every((e) => e.date > today) ? 'planned' : 'done',
      when: first ? `${formatDate(first.date)}${time(first)}${own.length > 1 ? ` (${own.length} Termine)` : ''}` : undefined,
      lines: [...who, first && own.every((e) => e.date > today) ? 'geplant' : ''].filter(Boolean),
      link: activity.value === 'Besichtigung' && protocol ? { href: `/api/sites/documents/${protocol.id}`, label: '📄 Protokoll' } : undefined,
    })
  }

  const to = (status: StatusChange['to']) => [...history].reverse().find((h) => h.to === status)

  // A customer who said no and came back: each time, when he said no and why, and who took him up again.
  history.forEach((change, index) => {
    if (change.from !== 'Abgelehnt' || change.to !== 'Angebot') return
    const no = history.slice(0, index).reverse().find((h) => h.to === 'Abgelehnt')
    // After the steps done (where the customer left off), before those still to come.
    const at = steps.findLastIndex((step) => step.state === 'done') + 1
    steps.splice(at, 0, {
      key: `Wieder-${index}`,
      title: 'Wieder aufgenommen',
      state: 'done',
      when: formatDate(dayOf(change.changedAt)),
      lines: [
        no ? `Absage am ${formatDate(dayOf(no.changedAt))}${no.note ? `: ${no.note}` : ''}` : '',
        change.note ?? '',
        change.changedBy ? `von ${change.changedBy}` : '',
      ].filter(Boolean),
    })
  })

  if (site.status === 'Abgelehnt' || site.status === 'Storniert') {
    const change = to(site.status)
    steps.push({
      key: 'Ende',
      title: site.status === 'Abgelehnt' ? 'Abgelehnt' : 'Storniert',
      state: 'declined',
      when: change ? formatDate(dayOf(change.changedAt)) : undefined,
      lines: [site.declineReason ?? '', site.declineNote ?? '', change?.changedBy ? `eingetragen von ${change.changedBy}` : ''].filter(Boolean),
    })
    return markCurrent(steps)
  }

  const order = history.find((h) => h.from === 'Angebot' && h.to === 'Bauphase')
  const inWork = site.status === 'Bauphase' || site.status === 'Abgeschlossen'
  steps.push({
    key: 'Auftrag',
    title: 'Auftrag erteilt',
    state: order || inWork ? 'done' : 'open',
    when: order ? formatDate(dayOf(order.changedAt)) : undefined,
    lines: order?.changedBy ? [`eingetragen von ${order.changedBy}`] : [],
  })
  steps.push({
    key: 'Bauphase',
    title: 'Bauphase',
    state: site.status === 'Bauphase' ? 'now' : site.status === 'Abgeschlossen' ? 'done' : 'open',
    when: site.plannedStart ? `${site.status === 'Bauphase' && site.plannedStart <= today ? 'seit ' : 'ab '}${formatDate(site.plannedStart)}` : undefined,
    // How many work there; the names are in the planning below.
    lines: ((n) => (n > 0 ? [n === 1 ? '1 Handwerker' : `${n} Handwerker`] : []))(
      new Set(entries.filter((e) => ACTIVITIES.find((a) => a.value === e.activity)?.phase === 'Bauphase').map((e) => e.employeeId)).size,
    ),
  })
  const done = to('Abgeschlossen')
  steps.push({
    key: 'Erledigt',
    title: 'Erledigt',
    state: site.status === 'Abgeschlossen' ? 'done' : 'open',
    when: site.status === 'Abgeschlossen' && done ? formatDate(dayOf(done.changedAt)) : undefined,
    lines: site.status === 'Abgeschlossen' && done?.changedBy ? [done.changedBy] : [],
  })
  return markCurrent(steps)
}

/** In the offer phase the first step not done yet is where the customer stands. */
function markCurrent(steps: Step[]): Step[] {
  if (steps.some((s) => s.state === 'now' || s.state === 'declined')) return steps
  const index = steps.findIndex((s) => s.state !== 'done')
  return index < 0 ? steps : steps.map((s, i) => (i === index ? { ...s, state: s.state === 'planned' ? 'planned' : 'now' } : s))
}

/** Whether a site went through the offer phase at all (a service call or a site entered as built has no flow). */
export const hasFlow = (site: Site, entries: Entry[], history: StatusChange[]) =>
  !site.isService &&
  (Boolean(site.requestedOn) || history.some((h) => h.to === 'Angebot') ||
    entries.some((e) => ACTIVITIES.find((a) => a.value === e.activity)?.phase === 'Angebot'))

/** "Ablauf": the steps from left to right (on a phone from top to bottom), done in petrol, where it stands in red. */
export function SiteFlow({ steps }: { steps: Step[] }) {
  return (
    <section className="site-flow" aria-label="Ablauf">
      {steps.map((step) => (
        <div key={step.key} className={`site-flow-step ${step.state}`}>
          <span className="site-flow-dot" />
          <b>{step.title}</b>
          <span className="site-flow-when">{step.when ?? '–'}</span>
          {step.lines.map((line) => (
            <span key={line} className="site-flow-line">{line}</span>
          ))}
          {step.link && (
            <a className="site-flow-link" href={step.link.href} target="_blank" rel="noreferrer">{step.link.label}</a>
          )}
        </div>
      ))}
    </section>
  )
}

