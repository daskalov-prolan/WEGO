import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { enqueue, outbox } from '../lib/tabletStore'
import { renderWithProviders } from '../test-utils'
import { OutboxPrompt } from './OutboxPrompt'

const visit = (key: string, siteName: string) => ({
  key, siteId: 7, siteName, kind: 'Besichtigungsprotokoll', fileName: `${key}.pdf`, base64: 'JVBERg==', createdAt: '',
})

afterEach(async () => {
  vi.unstubAllGlobals()
  // What a test left waiting goes, so that the next begins empty.
  vi.stubGlobal('fetch', vi.fn(async () => new Response('{}', { status: 201 })))
  const { flushOutbox } = await import('../lib/tabletStore')
  await flushOutbox()
  vi.unstubAllGlobals()
})

describe('OutboxPrompt', () => {
  it('asks to send the visits finished offline once the tablet is online, and says that they arrived', async () => {
    const user = userEvent.setup()
    const upload = vi.fn(async () => new Response(JSON.stringify({ id: 1 }), { status: 201 }))
    vi.stubGlobal('fetch', upload)
    await enqueue([visit('a', 'Familie Muster'), { ...visit('b', 'Familie Muster'), kind: 'Bestätigung Besichtigung' }])
    renderWithProviders(<OutboxPrompt />)
    const dialog = await screen.findByRole('dialog', { name: 'Besichtigungen übertragen?' })
    // Nothing is sent before the visitor says so.
    expect(upload).not.toHaveBeenCalled()
    expect(dialog).toHaveTextContent('Die Besichtigung bei Familie Muster ist abgeschlossen, aber noch nicht übertragen.')
    await user.click(within(dialog).getByRole('button', { name: 'Jetzt übertragen' }))
    expect(await screen.findByText('Übertragung erfolgreich')).toBeInTheDocument()
    expect(screen.getByText('Die Besichtigung bei Familie Muster ist bei den Planern angekommen.')).toBeInTheDocument()
    expect(upload).toHaveBeenCalledTimes(2)
    expect(await outbox()).toEqual([])
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Besichtigungen übertragen?' })).not.toBeInTheDocument())
  })

  it('says when sending failed, and keeps the visit for the next connection', async () => {
    const user = userEvent.setup()
    vi.stubGlobal('fetch', vi.fn(async () => { throw new TypeError('offline') }))
    await enqueue([visit('c', 'Herr Ruthe')])
    renderWithProviders(<OutboxPrompt />)
    await user.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Jetzt übertragen' }))
    expect(await screen.findByText('Übertragung fehlgeschlagen')).toBeInTheDocument()
    expect(screen.getByText(/Keine Verbindung zum Server\. Noch nicht übertragen: Herr Ruthe\./)).toBeInTheDocument()
    expect((await outbox()).map((item) => item.key)).toEqual(['c'])
  })

  it('asks again at the next connection after "Später"', async () => {
    const user = userEvent.setup()
    vi.stubGlobal('fetch', vi.fn(async () => new Response('{}', { status: 201 })))
    await enqueue([visit('d', 'Frau Spät')])
    renderWithProviders(<OutboxPrompt />)
    await user.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Später' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    window.dispatchEvent(new Event('online'))
    expect(await screen.findByRole('dialog', { name: 'Besichtigungen übertragen?' })).toHaveTextContent('Frau Spät')
  })
})
