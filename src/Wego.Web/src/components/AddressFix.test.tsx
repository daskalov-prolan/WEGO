import { screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { api } from '../api/client'
import type { Site } from '../api/types'
import { correctedAddress } from '../lib/address'
import { emptySite } from '../lib/sites'
import { renderWithProviders } from '../test-utils'
import { AddressFixDialog } from './AddressFix'

const site = { ...emptySite, id: 5, name: 'Hoffmann', street: 'Hauptstrase', houseNumber: '5', postalCode: '16341', city: 'Panketal', status: 'Angebot', tasks: [] } as Site

afterEach(() => vi.restoreAllMocks())

describe('AddressFixDialog', () => {
  it('saves the address corrected by who visits, only when it changed', async () => {
    const user = userEvent.setup()
    const saved = { ...site, street: 'Hauptstraße 5', houseNumber: null }
    const correct = vi.spyOn(api, 'correctAddress').mockResolvedValue(saved)
    const onSaved = vi.fn()
    renderWithProviders(<AddressFixDialog site={site} onClose={() => {}} onSaved={onSaved} />)
    const street = await screen.findByRole('textbox', { name: 'Straße und Hausnummer' })
    expect(street).toHaveValue('Hauptstrase 5')
    expect(screen.getByRole('button', { name: 'Speichern' })).toBeDisabled()
    await user.clear(street)
    await user.type(street, 'Hauptstraße 5')
    await user.click(screen.getByRole('button', { name: 'Speichern' }))
    await waitFor(() => expect(correct).toHaveBeenCalledWith(5, { street: 'Hauptstraße 5', postalCode: '16341', city: 'Panketal' }))
    expect(onSaved).toHaveBeenCalledWith(saved)
  })

  it('sends the address of a protocol along only when it was corrected', () => {
    const planned = { street: 'Musterweg 1', postalCode: '13125', city: 'Berlin' }
    expect(correctedAddress({ ...planned, plannedAddress: planned })).toBeUndefined()
    expect(correctedAddress({ ...planned, city: 'Berlin ', plannedAddress: planned })).toBeUndefined()
    expect(correctedAddress({ ...planned, street: 'Musterweg 11', plannedAddress: planned })).toEqual({ ...planned, street: 'Musterweg 11' })
    // A protocol begun before the fields came.
    expect(correctedAddress({})).toBeUndefined()
  })
})
