import { screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { api } from '../api/client'
import { renderWithProviders } from '../test-utils'
import { AbsencesAdmin } from './AbsencesAdmin'

afterEach(() => vi.restoreAllMocks())

describe('AbsencesAdmin', () => {
  it('shows the absences of another year chosen above the list', async () => {
    const user = userEvent.setup()
    const absences = vi.spyOn(api, 'absences').mockImplementation(async (year) =>
      year === 2027 ? [{ employeeId: 1, employeeName: 'Stefan Buder', type: 'Urlaub', from: '2027-01-04', to: '2027-01-08', workDays: 5 }] : [])
    vi.spyOn(api, 'vacationOverview').mockResolvedValue([])
    vi.spyOn(api, 'employees').mockResolvedValue([])
    renderWithProviders(<AbsencesAdmin year={2026} />)

    expect(await screen.findByText('Abwesenheiten 2026')).toBeInTheDocument()
    expect(screen.queryByText('Stefan Buder')).not.toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Nächstes Jahr' }))
    expect(await screen.findByText('Abwesenheiten 2027')).toBeInTheDocument()
    expect(await screen.findByText('Stefan Buder')).toBeInTheDocument()
    expect(absences).toHaveBeenLastCalledWith(2027)
  })
})
