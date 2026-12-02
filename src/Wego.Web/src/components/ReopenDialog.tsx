import { Alert, Button, Group, Stack, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import { messageOf } from '../api/client'
import { Sheet } from './Sheet'

/**
 * A customer who said no wants to go on after all: the site goes back into the offer phase, the card stands after
 * the last step done; the no stays in the history with its reason. A note is free (e.g. "hat sich nach dem Urlaub
 * gemeldet").
 */
export function ReopenDialog({
  name,
  reason,
  onClose,
  onSave,
}: {
  name: string
  /** Why the customer said no back then, to see what it was about. */
  reason?: string | null
  onClose: () => void
  onSave: (note: string | null) => Promise<void>
}) {
  const [note, setNote] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  return (
    <Sheet title={`Wieder aufnehmen · ${name}`} onClose={onClose} size="sm">
      <Stack gap="sm">
        <Text size="sm">
          Der Kunde möchte doch weitermachen. Die Baustelle kommt zurück in die Angebotsphase, nach dem letzten erledigten
          Schritt. Termine, die bei der Absage noch offen waren, bitte neu planen.
        </Text>
        {reason && (
          <Text size="sm" c="dimmed">
            Grund der Absage: {reason}
          </Text>
        )}
        <TextInput
          label="Bemerkung"
          placeholder="z. B. hat sich nach dem Urlaub wieder gemeldet"
          maxLength={500}
          value={note}
          onChange={(e) => setNote(e.currentTarget.value)}
          data-autofocus
        />
        {error && <Alert color="red" variant="light">{error}</Alert>}
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>
            Abbrechen
          </Button>
          <Button
            loading={busy}
            onClick={() => {
              setBusy(true)
              onSave(note.trim() || null).catch((e) => {
                setError(messageOf(e))
                setBusy(false)
              })
            }}
          >
            Wieder aufnehmen
          </Button>
        </Group>
      </Stack>
    </Sheet>
  )
}
