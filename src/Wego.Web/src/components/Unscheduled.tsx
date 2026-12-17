import { Alert, Anchor, Button, Group, Loader, Stack, Text } from '@mantine/core'
import { DateInput } from '@mantine/dates'
import { notifications } from '@mantine/notifications'
import { useEffect, useState } from 'react'
import { api, messageOf } from '../api/client'
import type { Offers, Planner, Site, Unscheduled } from '../api/types'
import { formatDate, todayIso } from '../lib/dates'
import { clientPhones, formatAddress } from '../lib/sites'
import { Sheet } from './Sheet'

const DAY = 86_400_000

/** "seit heute", "seit 1 Tag", "seit 12 Tagen": how long the customer waits for a start. */
function waitingFor(day: string): string {
  const days = Math.max(0, Math.round((Date.parse(todayIso()) - Date.parse(day)) / DAY))
  return days === 0 ? 'seit heute' : days === 1 ? 'seit 1 Tag' : `seit ${days} Tagen`
}

/** "2026-12-17T09:00:00Z" -> "2026-12-17" (the local day). */
function localDay(iso: string): string {
  const d = new Date(iso)
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
}

/** A site ordered without a Baubeginn, as a card: since when, what the customer wishes, and the button to fix it. */
export function UnscheduledCard({ item, planner, onFix }: { item: Unscheduled; planner?: string; onFix: (site: Site) => void }) {
  const { site, acceptedAt, note } = item
  const address = formatAddress(site)
  const day = acceptedAt && localDay(acceptedAt)
  return (
    <article className="offer-card unscheduled-card">
      <Anchor href={`#/baustellen/${site.id}`} className="offer-card-name" title="Baustelle öffnen">{site.name}</Anchor>
      {(address || clientPhones(site).length > 0) && (
        <div className="offer-meta">
          {address && <span>{address}</span>}
          {clientPhones(site).map((phone) => (
            <a key={phone} href={`tel:${phone.replace(/[^\d+]/g, '')}`} className="offer-phone">☎ {phone}</a>
          ))}
        </div>
      )}
      {(site.scope?.length ?? 0) > 0 && <div className="offer-scope">{site.scope?.map((scope) => <span key={scope}>{scope}</span>)}</div>}
      {day && <div className="offer-meta"><span>Beauftragt {formatDate(day)} · <b>{waitingFor(day)}</b></span></div>}
      {note && <div className="unscheduled-wish">Wunsch: {note}</div>}
      {planner && <div className="offer-meta"><span>Planer: <b>{planner}</b></span></div>}
      <Group gap={6}>
        <Button size="compact-sm" onClick={() => onFix(site)}>Baubeginn festlegen</Button>
      </Group>
    </article>
  )
}

/** Asks for the Baubeginn of a site ordered without one. */
export function FixStartDialog({ site, onClose, onFixed }: {
  site: Site
  onClose: () => void
  /** Saved: the offers as they are now, and the site with its start (for the standard flow). */
  onFixed: (offers: Offers, site: Site) => void
}) {
  const [start, setStart] = useState<string | null>(null)
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const save = async () => {
    setBusy(true)
    try {
      const offers = await api.fixStart(site.id, start!)
      notifications.show({ message: `${site.name}: Baubeginn ${formatDate(start!)}.`, color: 'green' })
      onFixed(offers, { ...site, plannedStart: start })
    } catch (e) {
      setError(messageOf(e))
      setBusy(false)
    }
  }
  return (
    <Sheet title={`Baubeginn festlegen · ${site.name}`} onClose={onClose} size="sm">
      <Stack gap="sm">
        <DateInput label="Baubeginn" valueFormat="DD.MM.YYYY" required value={start} onChange={setStart} />
        {error && <Alert color="red" variant="light">{error}</Alert>}
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>Abbrechen</Button>
          <Button loading={busy} disabled={!start} onClick={() => void save()}>Festlegen</Button>
        </Group>
      </Stack>
    </Sheet>
  )
}

/** The sites ordered that still wait for a Baubeginn: from the overview of the offers and the calendar of the Bauphase. */
export function UnscheduledSheet({ onClose, onFix }: { onClose: () => void; onFix: (site: Site) => void }) {
  const [items, setItems] = useState<Unscheduled[] | null>(null)
  const [planners, setPlanners] = useState<Planner[]>([])
  const [error, setError] = useState('')
  useEffect(() => {
    api.offers().then((offers) => setItems(offers.unscheduled ?? []), (e) => setError(messageOf(e)))
    api.planners().then(setPlanners, () => {})
  }, [])
  return (
    <Sheet title="Beauftragt, Termin offen" onClose={onClose} size="lg">
      <Stack gap="xs">
        {error && <Alert color="red" variant="light">{error}</Alert>}
        {!items && !error && <Loader size="sm" />}
        {items?.length === 0 && <Text size="sm" c="dimmed">Alle beauftragten Baustellen haben einen Baubeginn.</Text>}
        {items?.map((item) => (
          <UnscheduledCard key={item.site.id} item={item} planner={planners.find((p) => p.id === item.site.responsiblePlannerId)?.name} onFix={onFix} />
        ))}
      </Stack>
    </Sheet>
  )
}
