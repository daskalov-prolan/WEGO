import { Alert, Anchor, Button, Group, SegmentedControl, Stack, Text } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { useState } from 'react'
import { api, messageOf } from '../api/client'
import type { Offers, Planner, VisitInvoice } from '../api/types'
import { formatDate, todayIso } from '../lib/dates'
import { formatAddress } from '../lib/sites'
import { Sheet } from './Sheet'

const DAY = 86_400_000
/** From so many days after the visit, "seit … Tagen" in red: high time for the invoice. */
const LATE_DAYS = 14

const daysSince = (day: string) => Math.max(0, Math.round((Date.parse(todayIso()) - Date.parse(day)) / DAY))
const since = (days: number) => (days === 0 ? 'heute' : days === 1 ? 'seit 1 Tag' : `seit ${days} Tagen`)

/**
 * The visits done whose invoice is still to be written, the oldest first: who, when, who visited, the planner, and
 * the confirmation signed by the customer. "Rechnung geschrieben" takes the customer out of the list; written here
 * by mistake, it is undone while the list is open.
 */
export function VisitInvoicesSheet({ offers, planners, onClose, onChanged }: {
  offers: Offers
  planners: Planner[]
  onClose: () => void
  /** Saved: the offers as they are now. */
  onChanged: (offers: Offers) => void
}) {
  const [mine, setMine] = useState('alle')
  // Written while the list is open: still shown, to undo a click by mistake.
  const [written, setWritten] = useState<VisitInvoice[]>([])
  const [busy, setBusy] = useState<number | null>(null)
  const [error, setError] = useState('')
  const me = planners.find((planner) => planner.isMe)
  const plannerName = (id: number | null | undefined) => planners.find((planner) => planner.id === id)?.name

  const writtenIds = new Set(written.map((item) => item.site.id))
  const items = [...(offers.visitInvoices ?? []).filter((item) => !item.doneAt).filter((item) => !writtenIds.has(item.site.id)), ...written]
    .filter((item) => mine === 'alle' || item.site.responsiblePlannerId === me?.id)
    .sort((a, b) => a.visitDate.localeCompare(b.visitDate) || a.site.name.localeCompare(b.site.name))

  const mark = async (item: VisitInvoice, done: boolean) => {
    setBusy(item.site.id)
    setError('')
    try {
      const next = await api.visitInvoice(item.site.id, done)
      setWritten((list) => (done ? [...list, item] : list.filter((other) => other.site.id !== item.site.id)))
      onChanged(next)
      if (!done) notifications.show({ message: `${item.site.name}: Rechnung wieder offen.`, color: 'blue' })
    } catch (e) {
      setError(messageOf(e))
    } finally {
      setBusy(null)
    }
  }

  return (
    <Sheet title="Rechnungen Besichtigung schreiben" onClose={onClose} size="lg">
      <Stack gap="xs">
        {me && (
          <SegmentedControl value={mine} onChange={setMine} w="fit-content"
            data={[{ value: 'alle', label: 'Alle' }, { value: 'meine', label: 'Nur meine' }]} />
        )}
        {error && <Alert color="red" variant="light">{error}</Alert>}
        {items.length === 0 && (
          <Text size="sm" c="dimmed">
            {mine === 'alle' ? 'Für alle Besichtigungen ist die Rechnung geschrieben.' : 'Bei deinen Kunden ist keine Rechnung offen.'}
          </Text>
        )}
        {items.map((item) => {
          const { site } = item
          const done = writtenIds.has(site.id)
          const days = daysSince(item.visitDate)
          const planner = plannerName(site.responsiblePlannerId)
          return (
            <article key={site.id} className={`offer-card visit-invoice${done ? ' done' : ''}`}>
              <Anchor href={`#/baustellen/${site.id}`} className="offer-card-name" title="Baustelle öffnen">{site.name}</Anchor>
              {formatAddress(site) && <div className="offer-meta"><span>{formatAddress(site)}</span></div>}
              <div className="offer-meta">
                <span>
                  Besichtigung {formatDate(item.visitDate)}
                  {item.visitors.length > 0 && ` · ${item.visitors.join(', ')}`}
                  {' · '}<b className={days >= LATE_DAYS ? 'visit-invoice-late' : undefined}>{since(days)}</b>
                </span>
              </div>
              {(planner || site.status === 'Abgelehnt') && (
                <div className="offer-meta">
                  <span>
                    {planner && <>Planer: <b>{planner}</b></>}
                    {site.status === 'Abgelehnt' && `${planner ? ' · ' : ''}Kunde hat abgesagt`}
                  </span>
                </div>
              )}
              <Group gap={6} justify="space-between">
                {item.confirmationId ? (
                  <Button size="compact-sm" variant="outline" component="a" href={`/api/sites/documents/${item.confirmationId}`} target="_blank" rel="noreferrer">
                    📄 Bestätigung
                  </Button>
                ) : <span />}
                {done ? (
                  <Group gap={6}>
                    <Text size="sm" fw={700} className="visit-invoice-written">✓ Rechnung geschrieben</Text>
                    <Button size="compact-sm" variant="default" loading={busy === site.id} onClick={() => void mark(item, false)}>
                      Rückgängig
                    </Button>
                  </Group>
                ) : (
                  <Button size="compact-sm" loading={busy === site.id} disabled={busy !== null && busy !== site.id}
                    onClick={() => void mark(item, true)}>
                    ✓ Rechnung geschrieben
                  </Button>
                )}
              </Group>
            </article>
          )
        })}
      </Stack>
    </Sheet>
  )
}
