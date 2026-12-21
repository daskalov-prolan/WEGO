import { cleanup, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import { emptySite } from '../lib/sites'
import { renderWithProviders } from '../test-utils'
import { SiteForm } from './SiteForm'

// Text fields only: "Auftraggeber" and "Straße" are also the labels of the radio buttons.
const input = (label: RegExp) =>
  screen.getAllByLabelText(label).find((element) => element.tagName === 'INPUT' && element.getAttribute('type') !== 'radio')!

// A site needs its planner in charge before it is saved.
const withPlanner = { ...emptySite, responsiblePlannerId: 7 }

describe('SiteForm', () => {
  it('takes what is typed and shows the name the plan will use', async () => {
    const user = userEvent.setup()
    const onSave = vi.fn(async () => {})
    renderWithProviders(<SiteForm title="Neue Baustelle" initial={emptySite} onClose={() => {}} onSave={onSave} />)

    await screen.findAllByLabelText(/^Auftraggeber/)
    await user.type(input(/^Auftraggeber/), 'Hausverwaltung Nord')
    // Not without the planner in charge.
    await user.click(screen.getByRole('button', { name: 'Speichern' }))
    expect(screen.getByText('Bitte den zuständigen Planer wählen.')).toBeInTheDocument()
    expect(onSave).not.toHaveBeenCalled()
    cleanup()
    renderWithProviders(<SiteForm title="Neue Baustelle" initial={withPlanner} onClose={() => {}} onSave={onSave} />)
    await screen.findAllByLabelText(/^Auftraggeber/)
    await user.type(input(/^Auftraggeber/), 'Hausverwaltung Nord')
    await user.type(input(/^Straße und Hausnummer/), 'Hauptstraße 12')
    await user.type(input(/^Telefon Kunde/), '030 1234567')
    // Many customers give the mobile as well.
    await user.type(input(/^Telefon 2/), '0171 7654321')
    expect(screen.getByText('Hausverwaltung Nord', { selector: 'strong' })).toBeInTheDocument()
    // Neither the number in Label nor a planned end, nor an address addition; the Anrede of the customer.
    expect(screen.queryByLabelText(/Projektnummer/)).not.toBeInTheDocument()
    expect(screen.queryByLabelText(/Geplantes Ende/)).not.toBeInTheDocument()
    expect(screen.queryByText('Kunde oder Hausverwaltung')).not.toBeInTheDocument()
    expect(screen.queryByLabelText(/Adresszusatz/)).not.toBeInTheDocument()
    await user.click(screen.getByRole('radio', { name: 'Frau' }))

    await user.click(screen.getByRole('button', { name: 'nach Straße benennen' }))
    expect(screen.getByText('Hauptstraße 12', { selector: 'strong' })).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Speichern' }))
    expect(onSave).toHaveBeenCalledWith(
      expect.objectContaining({
        client: 'Hausverwaltung Nord',
        street: 'Hauptstraße 12',
        houseNumber: null,
        clientPhone: '030 1234567',
        clientPhone2: '0171 7654321',
        salutation: 'Frau',
        nameSource: 'Strasse',
        status: 'Angebot',
      }),
    )
  })
})

describe('SiteForm with a site kept before', () => {
  it('takes a new enquiry only when the customer agreed to the costs of the visit; a company as customer', async () => {
    const user = userEvent.setup()
    const onSave = vi.fn(async () => {})
    renderWithProviders(<SiteForm title="Neue Anfrage" enquiry isNew initial={{ ...withPlanner, status: 'Angebot' }} onClose={() => {}} onSave={onSave} />)
    await screen.findAllByLabelText(/^Auftraggeber/)
    await user.type(input(/^Auftraggeber/), 'Bau GmbH')
    await user.click(screen.getByRole('radio', { name: 'Firma' }))
    const fee = screen.getByRole('checkbox', { name: /Kosten der Besichtigung \(89,00 €\) informiert und einverstanden/ })
    expect(fee).not.toBeChecked()
    await user.click(screen.getByRole('button', { name: 'Speichern' }))
    expect(screen.getByText('Eine Anfrage wird nur aufgenommen, wenn der Kunde über die Kosten der Besichtigung (89,00 €) aufgeklärt wurde.')).toBeInTheDocument()
    expect(onSave).not.toHaveBeenCalled()
    await user.click(fee)
    await user.click(screen.getByRole('button', { name: 'Speichern' }))
    expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ salutation: 'Firma', visitFeeConsent: 'Zugestimmt' }))
    cleanup()
    // An enquiry taken before: noted later, not needed to save it.
    const later = vi.fn(async () => {})
    renderWithProviders(<SiteForm title="Anfrage" enquiry initial={{ ...withPlanner, client: 'Alt', status: 'Angebot' }} onClose={() => {}} onSave={later} />)
    await screen.findAllByLabelText(/^Auftraggeber/)
    await user.click(screen.getByRole('button', { name: 'Speichern' }))
    expect(later).toHaveBeenCalled()
    cleanup()
    // Not for a site of the Bauphase.
    renderWithProviders(<SiteForm title="Neue Baustelle" isNew initial={{ ...withPlanner, status: 'Bauphase' }} onClose={() => {}} onSave={onSave} />)
    await screen.findAllByLabelText(/^Auftraggeber/)
    expect(screen.queryByText(/Kosten der Besichtigung/)).not.toBeInTheDocument()
  })

  it('joins a separate house number into the street', async () => {
    const onSave = vi.fn(async () => {})
    renderWithProviders(
      <SiteForm title="Baustelle bearbeiten" initial={{ ...withPlanner, client: 'Meier', street: 'Musterweg', houseNumber: '3' }} onClose={() => {}} onSave={onSave} />,
    )
    expect(await screen.findByDisplayValue('Musterweg 3')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Speichern' }))
    expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ street: 'Musterweg 3', houseNumber: null }))
  })
})

describe('SiteForm without a client', () => {
  it('names the site by its street, so a first visit with only an address can be saved', async () => {
    const user = userEvent.setup()
    const onSave = vi.fn(async () => {})
    renderWithProviders(<SiteForm title="Neue Baustelle" initial={withPlanner} onClose={() => {}} onSave={onSave} />)
    await screen.findAllByLabelText(/^Auftraggeber/)
    expect(screen.getByRole('button', { name: 'Speichern' })).toBeDisabled()
    await user.type(input(/^Straße und Hausnummer/), 'Lindenweg 4')
    expect(screen.getByText('Lindenweg 4', { selector: 'strong' })).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Speichern' }))
    expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ street: 'Lindenweg 4', nameSource: 'Strasse' }))
  })

  it('fills in the town with its borough from the postal code, but keeps a town typed in by hand', async () => {
    const user = userEvent.setup()
    const fetchMock = vi.fn(async (url: string) =>
      url.startsWith('/api/postal-codes/13507')
        ? new Response(JSON.stringify({ postalCode: '13507', city: 'Berlin-Reinickendorf' }), { status: 200 })
        : new Response('[]', { status: 200 }),
    )
    vi.stubGlobal('fetch', fetchMock)
    try {
      renderWithProviders(<SiteForm title="Neue Baustelle" initial={emptySite} onClose={() => {}} onSave={async () => {}} />)
      await user.type(input(/^Straße und Hausnummer/), 'Stockumer Straße 23')
      await user.type(input(/^PLZ/), '13507')
      await vi.waitFor(() => expect(input(/^Ort/)).toHaveValue('Berlin-Reinickendorf'))
      expect(fetchMock).toHaveBeenCalledWith('/api/postal-codes/13507?street=Stockumer%20Stra%C3%9Fe%2023', expect.anything())

      await user.clear(input(/^Ort/))
      await user.type(input(/^Ort/), 'Tegel')
      await user.clear(input(/^PLZ/))
      await user.type(input(/^PLZ/), '13507')
      await new Promise((resolve) => setTimeout(resolve, 20))
      expect(input(/^Ort/)).toHaveValue('Tegel')
    } finally {
      vi.unstubAllGlobals()
    }
  })
})
