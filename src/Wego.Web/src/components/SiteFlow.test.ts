import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Entry, Site, StatusChange } from '../api/types'
import { buildFlow } from './SiteFlow'

const site: Site = {
  id: 1, name: 'Familie Zurück', client: 'Familie Zurück', street: null, houseNumber: null, addressAddition: null, postalCode: null,
  city: null, nameSource: 'Auftraggeber', description: null, plannedStart: null, plannedEnd: null, status: 'Angebot', tasks: [],
  labelProjectNumber: null, clientPhone: null, requestedOn: '2026-10-01', scope: [], responsiblePlannerId: 9,
}

const visit = { id: 5, employeeId: 4, employeeName: 'Stefan', date: '2026-10-08', activity: 'Besichtigung', startTime: '09:00:00' } as unknown as Entry

const history: StatusChange[] = [
  { from: null, to: 'Angebot', changedAt: '2026-10-01T08:00:00Z', changedBy: 'marina' },
  { from: 'Angebot', to: 'Abgelehnt', changedAt: '2026-10-20T08:00:00Z', changedBy: 'marina', note: 'Preis zu hoch' },
  { from: 'Abgelehnt', to: 'Angebot', changedAt: '2026-11-20T08:00:00Z', changedBy: 'marina', note: 'hat sich wieder gemeldet' },
]

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-12-02T09:00:00') })
})

afterEach(() => {
  vi.useRealTimers()
})

describe('buildFlow', () => {
  it('shows a customer taken up again after the steps he had done, with the no and its reason', () => {
    const steps = buildFlow(site, [visit], history, 'Marina', [])
    const keys = steps.map((step) => step.key)
    const again = steps.find((step) => step.title === 'Wieder aufgenommen')!
    expect(keys.indexOf(again.key)).toBe(keys.indexOf('Besichtigung') + 1)
    expect(again.when).toBe(steps.find((step) => step.key === again.key)!.when)
    expect(again.lines).toEqual(['Absage am Di 20.10.2026: Preis zu hoch', 'hat sich wieder gemeldet', 'von marina'])
    // Where the customer stands now: the Objektauswahl, not the end of a declined site.
    expect(steps.find((step) => step.key === 'Objektauswahl')!.state).toBe('now')
    expect(keys).not.toContain('Ende')
  })
})
