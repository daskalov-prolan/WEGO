import { Badge, Button, Group, Modal, Stack, Text } from '@mantine/core'
import { useMediaQuery } from '@mantine/hooks'
import { useEffect, useState } from 'react'
import type { Entry, Plan, Site } from '../api/types'
import { SiteName } from './Chip'
import { activityLabel, entryStyle } from '../lib/activities'
import { formatDate, formatDateLong, formatDayTime } from '../lib/dates'
import { clientName, clientPhones, formatAddress } from '../lib/sites'
import { CallButton, SiteWayButtons } from './SiteActions'
import { SiteDocuments } from './SiteDocuments'
import { SitePhotos } from './SitePhotos'
import { VisitProtocol } from './VisitProtocol'
import { AddressFixDialog } from './AddressFix'
import { loadDraft } from '../lib/tabletStore'
import { protocolKey } from '../lib/visitProtocol'

interface Props {
  /** The entry tapped: its day, time and note. */
  entry: Entry
  site: Site
  plan: Plan
  /** The craftsman looking at it. */
  employeeId: number
  /** Who else is there that day, as shown on the tile. */
  colleagues: string[]
  onClose: () => void
  /** A visit, for who visits: the customer called to move or call off the appointment. */
  onChangeVisit?: () => void
  /** A visit, for who visits: the address corrected (typed wrong with the enquiry). */
  onSiteChanged?: (site: Site) => void
}

function Row({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <div className="my-site-row">
      <Text size="xs" fw={700} c="dimmed" tt="uppercase">
        {label}
      </Text>
      {children}
    </div>
  )
}

/**
 * Everything a craftsman needs about a site, from a tap on it in "Mein Plan": where it is (with the way there),
 * whom to call, what is to do, who else is there and on which days he works there.
 */
export function MySiteDetails({ entry, site, plan, employeeId, colleagues, onClose, onChangeVisit, onSiteChanged }: Props) {
  const small = useMediaQuery('(max-width: 600px)')
  const address = formatAddress(site)
  const planner = [...(plan.planners ?? []), ...plan.employees].find((p) => p.id === site.responsiblePlannerId)
  // A visit: its protocol made here on the tablet (started, finished or not yet).
  const isVisit = entry.activity === 'Besichtigung'
  const [protocolOpen, setProtocolOpen] = useState(false)
  const [fixingAddress, setFixingAddress] = useState(false)
  const canFixAddress = isVisit && !!onSiteChanged
  const [protocolState, setProtocolState] = useState<'none' | 'started' | 'finished'>('none')
  useEffect(() => {
    if (!isVisit || protocolOpen) return
    let cancelled = false
    void loadDraft(protocolKey(site.id, entry.date)).then((draft) => {
      if (!cancelled) setProtocolState(!draft ? 'none' : draft.finishedAt ? 'finished' : 'started')
    })
    return () => {
      cancelled = true
    }
  }, [isVisit, protocolOpen, site.id, entry.date])
  const visitor = [...plan.employees, ...(plan.planners ?? [])].find((p) => p.id === employeeId)?.name ?? ''
  const myDays = plan.entries
    .filter((e) => e.employeeId === employeeId && e.siteId === site.id)
    .sort((a, b) => a.date.localeCompare(b.date) || (a.startTime ?? '').localeCompare(b.startTime ?? ''))

  return (
    <Modal opened onClose={onClose} fullScreen={small} size="lg" title={
        <Text fw={800} size="lg" className="my-site-title">
          <SiteName name={site.name} activity={entry.activity} />
        </Text>
      }>
      <Stack gap="md">
        {isVisit && (
          <Button size="lg" fullWidth color={protocolState === 'finished' ? 'green' : undefined} variant={protocolState === 'finished' ? 'light' : 'filled'}
            onClick={() => setProtocolOpen(true)}>
            {protocolState === 'finished' ? '✓ Besichtigung abgeschlossen – ansehen' : protocolState === 'started' ? '📝 Besichtigung fortsetzen' : '📝 Besichtigung starten'}
          </Button>
        )}
        {isVisit && onChangeVisit && protocolState !== 'finished' && (
          <Button variant="default" fullWidth onClick={onChangeVisit}>
            📞 Termin verschieben / absagen
          </Button>
        )}
        <div className="my-entry" style={entryStyle(entry)}>
          <span className="when">
            {formatDateLong(entry.date)} · {formatDayTime(entry)}
          </span>
          {entry.activity && <span className="what">{activityLabel(entry.activity)}</span>}
          {entry.note && (
            <span className={entry.noteImportant ? 'detail important' : 'detail'}>
              {entry.noteImportant && <strong className="important-mark">! </strong>}
              {entry.note}
            </span>
          )}
          <span className="detail">{colleagues.length > 0 ? `mit ${colleagues.join(', ')}` : 'allein'}</span>
        </div>

        {(address || canFixAddress) && (
          <Row label="Adresse">
            <Text fw={600}>{address ?? 'Keine Adresse eingetragen'}</Text>
            <Group mt={6}>
              {address && <SiteWayButtons site={site} />}
              {canFixAddress && (
                <Button variant="default" onClick={() => setFixingAddress(true)}>✎ Adresse korrigieren</Button>
              )}
            </Group>
          </Row>
        )}
        {fixingAddress && onSiteChanged && (
          <AddressFixDialog site={site} onClose={() => setFixingAddress(false)}
            onSaved={(saved) => { setFixingAddress(false); onSiteChanged(saved) }} />
        )}

        {(site.client || clientPhones(site).length > 0) && (
          <Row label="Kunde">
            {site.client && <Text fw={600}>{clientName(site)}</Text>}
            {clientPhones(site).length > 0 && (
              <Stack gap={6} mt={6}>
                {clientPhones(site).map((phone) => (
                  <CallButton key={phone} phone={phone} />
                ))}
              </Stack>
            )}
          </Row>
        )}

        {site.description && (
          <Row label="Was ist zu tun">
            <Text className="site-description" style={{ whiteSpace: 'pre-line' }}>
              {site.description}
            </Text>
          </Row>
        )}

        {/* A service call: the photos from the office, and his own (of the damage, or after the work). */}
        {site.isService && <SitePhotos siteId={site.id} />}

        <Group gap="xl" align="flex-start">
          {/* No end is planned, only the start. */}
          {site.plannedStart && (
            <Row label="Baubeginn">
              <Text>{formatDate(site.plannedStart)}</Text>
            </Row>
          )}
          {site.labelProjectNumber && (
            <Row label="Projekt-Nr.">
              <Text>{site.labelProjectNumber}</Text>
            </Row>
          )}
          {planner && (
            <Row label="Zuständiger Planer">
              <Text>{planner.name}</Text>
            </Row>
          )}
        </Group>

        <Row label={`Meine Tage hier (${new Set(myDays.map((d) => d.date)).size})`}>
          <Stack gap={4} mt={4}>
            {myDays.map((day) => (
              <Group key={day.id} gap="xs" wrap="nowrap" className={day.id === entry.id ? 'my-site-day current' : 'my-site-day'}>
                <Text size="sm" fw={day.id === entry.id ? 800 : 500} style={{ minWidth: 150 }}>
                  {formatDateLong(day.date)}
                </Text>
                <Text size="sm">{formatDayTime(day)}</Text>
                {day.activity && (
                  <Badge size="sm" variant="light" color="gray">
                    {activityLabel(day.activity)}
                  </Badge>
                )}
              </Group>
            ))}
          </Stack>
        </Row>
        {isVisit && <SiteDocuments siteId={site.id} />}
      </Stack>
      {protocolOpen && <VisitProtocol site={site} entry={entry} visitor={visitor} onClose={() => setProtocolOpen(false)} />}
    </Modal>
  )
}
