import {
  ActionIcon,
  Alert,
  Anchor,
  Button,
  ColorSwatch,
  Group,
  Menu,
  Select,
  Table,
  Tabs,
  Text,
  Title,
} from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { useEffect, useState, type ReactNode } from 'react'
import { api, ApiError, messageOf } from '../api/client'
import type { Planner, Site, SiteDocument, SiteReport, SiteStatus, StatusChange } from '../api/types'
import { SiteForm } from '../components/SiteForm'
import { SiteMiniPlan } from '../components/SiteMiniPlan'
import { ACTION, StatusBadge, StatusHistory } from '../components/SiteStatus'
import { Sheet } from '../components/Sheet'
import { SiteCosting } from '../components/SiteCosting'
import { SiteDocuments } from '../components/SiteDocuments'
import { SitePhotos } from '../components/SitePhotos'
import { buildFlow, hasFlow, SiteFlow } from '../components/SiteFlow'
import { CallButton, SiteWayButtons } from '../components/SiteActions'
import { ACTIVITIES, activityLabel, nextStatuses } from '../lib/activities'
import { formatDate, formatTimeRange } from '../lib/dates'
import { clientName, clientPhones, formatAddress, toSiteInput } from '../lib/sites'
import { finishSite } from '../lib/siteDone'
import { StandardFlowDialog } from '../components/StandardFlowDialog'
import { ReopenDialog } from '../components/ReopenDialog'
import { handOverUndo } from '../lib/undoHandoff'

interface Props {
  /** The year chosen above; the page itself counts over the whole time of the site. */
  year?: number
  siteId: number
  /** Planer G open the pages of the employees from here. */
  canSeeEmployees?: boolean
}

/** One fact of the line under the head, with its label; what is missing is a link to enter it. */
function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="site-fact">
      <span className="summary-fact-label">{label}</span>
      <div className="site-fact-value">{children}</div>
    </div>
  )
}

/** "1,5" hours: the sum of the plan in one line. */
const hoursText = (hours: number) => hours.toLocaleString('de-DE', { maximumFractionDigits: 1 })

/**
 * Planner-only: the record of one construction site. At the top its name and phase with one action that counts
 * (Bearbeiten), everything else under "Mehr"; the facts in one line; the way from the enquiry on; below, in tabs,
 * the planning, the days and costs, and the documents and photos.
 */
export function SitePage({ siteId, canSeeEmployees = false }: Props) {
  const [sites, setSites] = useState<Site[]>([])
  // A Baubeginn just entered: asked whether the standard flow goes into the plan; drawn anew after it.
  const [flowSite, setFlowSite] = useState<Site | null>(null)
  const [planVersion, setPlanVersion] = useState(0)
  const [report, setReport] = useState<SiteReport | null>(null)
  const [history, setHistory] = useState<StatusChange[]>([])
  const [documents, setDocuments] = useState<SiteDocument[]>([])
  const [showHistory, setShowHistory] = useState(false)
  const [error, setError] = useState('')
  const [editing, setEditing] = useState(false)
  const [mergeTarget, setMergeTarget] = useState<string | null>(null)
  const [merging, setMerging] = useState(false)
  const [tab, setTab] = useState<string | null>('planung')
  const [reopening, setReopening] = useState(false)

  // The planners, for the name of the one in charge (Bearbeiter).
  const [planners, setPlanners] = useState<Planner[]>([])
  useEffect(() => {
    api.planners().then(setPlanners, () => {})
  }, [])

  useEffect(() => {
    api.sites().then(setSites, (e) => setError(messageOf(e)))
  }, [])

  useEffect(() => {
    // Over the whole time of the site: its days and costs do not stop at the end of a year.
    api.siteReport(siteId).then(setReport, (e) => setError(messageOf(e)))
    api.siteDocuments(siteId).then((found) => setDocuments(Array.isArray(found) ? found : []), () => {})
  }, [siteId, planVersion])

  const site = sites.find((candidate) => candidate.id === siteId)
  useEffect(() => {
    api.siteHistory(siteId).then((found) => setHistory(Array.isArray(found) ? found : []), () => {})
  }, [siteId, site?.status])

  const current = report && report.siteId === siteId ? report : null
  // A declined customer: nothing to plan any more, but why he said no.
  const declined = site?.status === 'Abgelehnt'
  const planner = site ? (planners.find((p) => p.id === site.responsiblePlannerId)?.name ?? null) : null
  const replace = (saved: Site) => setSites((list) => list.map((candidate) => (candidate.id === saved.id ? saved : candidate)))

  // How far the job has come: employee days per activity, in the order of the job.
  const byActivity = ACTIVITIES.map((activity) => ({
    ...activity,
    days: current?.entries.filter((entry) => entry.activity === activity.value).length ?? 0,
    last: current?.entries.filter((entry) => entry.activity === activity.value).at(-1)?.date,
  })).filter((row) => row.days > 0)

  // The next steps of the status (in the construction phase: done; done: back), under "Mehr".
  const statusActions: { status: SiteStatus; label: string }[] = !site
    ? []
    : site.status === 'Bauphase'
      ? [{ status: 'Abgeschlossen', label: '✓ Als erledigt markieren' }]
      : site.status === 'Abgeschlossen'
        ? [{ status: 'Bauphase', label: 'Zurück in die Bauphase' }]
        : nextStatuses(site.status).map((status) => ({ status, label: ACTION[status] }))

  const changeStatus = async (status: SiteStatus) => {
    if (!site) return
    try {
      if (status === 'Abgeschlossen') {
        const saved = await finishSite(site, canSeeEmployees)
        if (saved) replace(saved)
        return
      }
      if (!window.confirm(`„${site.name}“: ${status === 'Bauphase' && site.status === 'Abgeschlossen' ? 'Zurück in die Bauphase' : ACTION[status]}?`)) return
      replace(await api.changeSiteStatus(site.id, status))
    } catch (e) {
      setError(messageOf(e))
    }
  }

  const merge = async () => {
    if (!site || !mergeTarget) return
    const target = sites.find((candidate) => String(candidate.id) === mergeTarget)
    if (!target || !window.confirm(`„${site.name}“ mit „${target.name}“ zusammenführen? Alle Einsätze wandern dorthin, „${site.name}“ wird gelöscht.`)) return
    try {
      await api.mergeSite(site.id, target.id)
      notifications.show({ message: `Zusammengeführt in „${target.name}“.`, color: 'green' })
      window.location.hash = `#/baustellen/${target.id}`
      setSites((list) => list.filter((candidate) => candidate.id !== site.id))
      setMergeTarget(null)
      setMerging(false)
    } catch (e) {
      setError(messageOf(e))
    }
  }

  // Deleting asks once; a site with entries in the plan asks again, since they go with it.
  const remove = async () => {
    if (!site || !window.confirm(`Baustelle „${site.name}“ löschen?`)) return
    try {
      try {
        await api.deleteSite(site.id)
      } catch (e) {
        if (!(e instanceof ApiError) || e.status !== 409) throw e
        if (!window.confirm(`${e.message} Diese Einträge werden mit gelöscht. Wirklich löschen?`)) return
        await api.deleteSite(site.id, true)
      }
      notifications.show({ message: 'Baustelle gelöscht.' })
      window.location.hash = '#/baustellen'
    } catch (e) {
      setError(messageOf(e))
    }
  }

  const address = site ? formatAddress(site) : null
  const phones = site ? clientPhones(site) : []
  const missing = (what: string) => (
    <Anchor component="button" type="button" c="red" size="sm" className="site-fact-missing" onClick={() => setEditing(true)}
      aria-label={`${what} eintragen`}>
      + eintragen
    </Anchor>
  )
  const steps = site && current && hasFlow(site, current.entries, history) ? buildFlow(site, current.entries, history, planner, documents) : null

  return (
    <div className="page">
      {/* The head stays at the top while the page is scrolled: back, the name, the phase, Bearbeiten and Mehr. */}
      <div className="site-page-head">
        <ActionIcon
          variant="default"
          radius="xl"
          className="site-page-head-back"
          aria-label="Zurück"
          title="Zurück"
          onClick={() => window.history.back()}
        >
          ‹
        </ActionIcon>
        <div className="site-page-head-title">
          <Title order={3} className="site-page-head-name" title={site?.name}>
            {site?.name ?? report?.siteName ?? 'Baustelle'}
          </Title>
        </div>
        {site && (
          <>
            <div className="site-page-head-status">
              <StatusBadge status={site.status} />
            </div>
            <Group gap={8} wrap="nowrap" className="site-page-head-actions">
              <Button radius="xl" className="site-edit-button" onClick={() => setEditing(true)}>
                ✏️ Bearbeiten
              </Button>
              <Menu position="bottom-end" withinPortal>
                <Menu.Target>
                  <Button radius="xl" variant="default" aria-label="Weitere Aktionen" rightSection="▾">
                    Mehr
                  </Button>
                </Menu.Target>
                <Menu.Dropdown>
                  {/* The customer who said no wants to go on after all. */}
                  {declined && <Menu.Item onClick={() => setReopening(true)}>↩ Wieder aufnehmen …</Menu.Item>}
                  {statusActions.map((action) => (
                    <Menu.Item key={action.status} onClick={() => void changeStatus(action.status)}>
                      {action.label}
                    </Menu.Item>
                  ))}
                  {/* The standard flow also later, e.g. when the Baubeginn was entered without the question. */}
                  {site.plannedStart && !site.isService && (
                    <Menu.Item onClick={() => setFlowSite(site)}>▶ Standardablauf eintragen</Menu.Item>
                  )}
                  {history.length > 0 && <Menu.Item onClick={() => setShowHistory(true)}>🕘 Verlauf</Menu.Item>}
                  <Menu.Divider />
                  <Menu.Item component="a" href="#/baustellen">
                    Alle Baustellen
                  </Menu.Item>
                  <Menu.Item onClick={() => setMerging(true)}>Zusammenführen …</Menu.Item>
                  <Menu.Item color="red" onClick={remove}>
                    Baustelle löschen …
                  </Menu.Item>
                </Menu.Dropdown>
              </Menu>
            </Group>
          </>
        )}
      </div>

      {site && (
        <section className="site-facts" aria-label="Angaben">
          <Fact label="Kunde">{clientName(site) ?? missing('Kunde')}</Fact>
          <Fact label="Telefon">
            {phones.length > 0 ? phones.map((phone) => <CallButton key={phone} phone={phone} size="xs" />) : missing('Telefon')}
          </Fact>
          <Fact label="Adresse">
            {address ? (
              <>
                <Text size="sm">{address}</Text>
                <SiteWayButtons site={site} size="xs" />
              </>
            ) : (
              missing('Adresse')
            )}
          </Fact>
          <Fact label="Baubeginn">{site.plannedStart ? formatDate(site.plannedStart) : '–'}</Fact>
          <Fact label="Bearbeiter">{planner ?? '–'}</Fact>
          {site.description && (
            // The description speaks for itself, without a label.
            <Text size="sm" className="site-description site-facts-description" style={{ whiteSpace: 'pre-wrap' }}>
              {site.description}
            </Text>
          )}
        </section>
      )}

      {steps && <SiteFlow steps={steps} />}

      {declined && (
        <Alert color="gray" variant="light" my="sm" title="Abgelehnt" className="site-declined">
          {site.declineReason ?? 'Ohne Grund eingetragen.'}
          {site.declineNote ? ` – ${site.declineNote}` : ''}
          <div>
            <Button size="compact-sm" variant="light" mt="xs" onClick={() => setReopening(true)}>
              ↩ Wieder aufnehmen
            </Button>
          </div>
        </Alert>
      )}
      {reopening && site && (
        <ReopenDialog
          name={site.name}
          reason={[site.declineReason, site.declineNote].filter(Boolean).join(' – ')}
          onClose={() => setReopening(false)}
          onSave={async (note) => {
            await api.reopenOffer(site.id, note)
            replace(await api.site(site.id))
            setPlanVersion((version) => version + 1)
            setTab('planung')
            setReopening(false)
            notifications.show({ message: `${site.name}: wieder in der Angebotsphase.`, color: 'green' })
          }}
        />
      )}

      {error && (
        <Alert color="red" variant="light" my="sm">
          {error}
        </Alert>
      )}

      {showHistory && (
        <Sheet title="Verlauf" onClose={() => setShowHistory(false)} size="md">
          <StatusHistory history={history} />
        </Sheet>
      )}

      {merging && site && (
        <Sheet title="Doppelt angelegt? Zusammenführen" onClose={() => setMerging(false)} size="md">
          <Text size="sm" mb="sm">
            Alle Einsätze von „{site.name}“ wandern zur gewählten Baustelle, „{site.name}“ wird danach gelöscht.
          </Text>
          <Group gap="xs" align="flex-end">
            <Select
              label="Zusammenführen mit"
              placeholder="Baustelle wählen"
              searchable
              clearable
              limit={30}
              style={{ flex: 1 }}
              value={mergeTarget}
              onChange={setMergeTarget}
              data={sites
                .filter((candidate) => candidate.id !== site.id)
                .map((candidate) => ({ value: String(candidate.id), label: candidate.name }))}
              comboboxProps={{ withinPortal: false }}
              data-autofocus
            />
            <Button disabled={!mergeTarget} onClick={merge}>
              Zusammenführen
            </Button>
          </Group>
        </Sheet>
      )}

      {editing && site && (
        <SiteForm
          title="Baustelle bearbeiten"
          initial={toSiteInput(site)}
          photosOf={site.id}
          onClose={() => setEditing(false)}
          onSave={async (input) => {
            const saved = await api.updateSite(site.id, input)
            replace(saved)
            setEditing(false)
            notifications.show({ message: 'Baustelle gespeichert.', color: 'green' })
            if (saved.plannedStart && !site.plannedStart && !saved.isService) setFlowSite(saved)
          }}
        />
      )}

      {flowSite && (
        <StandardFlowDialog
          site={flowSite}
          onClose={() => setFlowSite(null)}
          onEntered={(step) => {
            // Taken back with the undo arrow of the plan.
            handOverUndo(step)
            setPlanVersion((version) => version + 1)
          }}
        />
      )}

      {/* A service call: its photos for the craftsman at once, not behind a tab (e.g. on the phone). Loaded again
          after the form was open, where photos may have been added. */}
      {site?.isService && !editing && (
        <div className="site-page-photos">
          <SitePhotos siteId={siteId} title="Bilder für den Handwerker" />
        </div>
      )}

      {site && (
        <Tabs value={declined && tab === 'planung' ? 'kosten' : tab} onChange={setTab} className="site-tabs" keepMounted={false}>
          <Tabs.List>
            {!declined && <Tabs.Tab value="planung">Planung</Tabs.Tab>}
            <Tabs.Tab value="kosten">Arbeitstage &amp; Kosten</Tabs.Tab>
            <Tabs.Tab value="dokumente">
              Dokumente
              {documents.length > 0 ? ` (${documents.length})` : ''}
            </Tabs.Tab>
          </Tabs.List>

          {!declined && (
            <Tabs.Panel value="planung" pt="md">
              <SiteMiniPlan key={planVersion} site={site} canEdit />
              {current && (
                <Text size="sm" c="dimmed" mt="xs" className="site-plan-sum">
                  Zusammen: <b>{current.totalDays} Arbeitstage</b> · <b>{current.employees.length} Handwerker</b>
                  {' · '}<b>{hoursText(current.totalHours)} Std.</b>
                </Text>
              )}
            </Tabs.Panel>
          )}

          <Tabs.Panel value="kosten" pt="md">
            {current && !declined ? (
              <>
                <SiteCosting report={current} canCost={canSeeEmployees} />

                {byActivity.length > 0 && (
                  <>
                    <Title order={4} mb="xs" className="section-heading">
                      Nach Tätigkeit
                    </Title>
                    <Table.ScrollContainer minWidth={380} mb="lg">
                      <Table withTableBorder className="brand-table">
                        <Table.Thead>
                          <Table.Tr>
                            <Table.Th>Tätigkeit</Table.Th>
                            <Table.Th ta="right">Einsatztage</Table.Th>
                            <Table.Th>Zuletzt</Table.Th>
                          </Table.Tr>
                        </Table.Thead>
                        <Table.Tbody>
                          {byActivity.map((row) => (
                            <Table.Tr key={row.value}>
                              <Table.Td>
                                <Group gap="xs" wrap="nowrap">
                                  <ColorSwatch color={row.background} size={12} withShadow={false} />
                                  {row.label}
                                </Group>
                              </Table.Td>
                              <Table.Td ta="right">{row.days}</Table.Td>
                              <Table.Td>{row.last && formatDate(row.last)}</Table.Td>
                            </Table.Tr>
                          ))}
                        </Table.Tbody>
                      </Table>
                    </Table.ScrollContainer>
                  </>
                )}

                <Title order={4} mb="xs" className="section-heading">
                  Alle Einsätze
                </Title>
                <Table.ScrollContainer minWidth={380}>
                  <Table striped withTableBorder className="brand-table">
                    <Table.Thead>
                      <Table.Tr>
                        <Table.Th>Tag</Table.Th>
                        <Table.Th>Mitarbeiter</Table.Th>
                        <Table.Th>Tätigkeit</Table.Th>
                        <Table.Th>Zeitfenster</Table.Th>
                      </Table.Tr>
                    </Table.Thead>
                    <Table.Tbody>
                      {current.entries.map((entry) => (
                        <Table.Tr key={entry.id}>
                          <Table.Td>{formatDate(entry.date)}</Table.Td>
                          <Table.Td>{entry.employeeName}</Table.Td>
                          <Table.Td>{activityLabel(entry.activity)}</Table.Td>
                          <Table.Td>{formatTimeRange(entry) || 'ganztägig'}</Table.Td>
                        </Table.Tr>
                      ))}
                    </Table.Tbody>
                  </Table>
                </Table.ScrollContainer>
              </>
            ) : (
              <Text size="sm" c="dimmed">Keine Arbeitstage.</Text>
            )}
          </Tabs.Panel>

          <Tabs.Panel value="dokumente" pt="md">
            {/* The protocol of the visit and the confirmation signed by the customer, sent from the tablet. */}
            <SiteDocuments siteId={siteId} prices />
            {documents.length === 0 && <Text size="sm" c="dimmed">Noch keine Dokumente.</Text>}
          </Tabs.Panel>
        </Tabs>
      )}
    </div>
  )
}
