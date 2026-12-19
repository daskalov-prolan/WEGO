import { Alert, Button, Group, SimpleGrid, Stack, TextInput } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { useState } from 'react'
import { api, messageOf } from '../api/client'
import type { Site } from '../api/types'
import { addressFields, sameAddress, type AddressFields } from '../lib/address'
import { Sheet } from './Sheet'

/** The three fields of an address, side by side on a tablet. */
export function AddressInputs({ value, onChange, disabled }: { value: AddressFields; onChange: (next: AddressFields) => void; disabled?: boolean }) {
  return (
    <SimpleGrid cols={{ base: 1, sm: 3 }} spacing="xs">
      <TextInput label="Straße und Hausnummer" value={value.street} disabled={disabled} maxLength={200}
        onChange={(e) => onChange({ ...value, street: e.currentTarget.value })} />
      <TextInput label="PLZ" value={value.postalCode} disabled={disabled} maxLength={10} inputMode="numeric"
        onChange={(e) => onChange({ ...value, postalCode: e.currentTarget.value })} />
      <TextInput label="Ort" value={value.city} disabled={disabled} maxLength={100}
        onChange={(e) => onChange({ ...value, city: e.currentTarget.value })} />
    </SimpleGrid>
  )
}

/**
 * Who visits corrects the address of the customer (e.g. typed wrong when the enquiry was taken): saved on the site,
 * the card of the enquiry and the plans show it at once.
 */
export function AddressFixDialog({ site, onClose, onSaved }: { site: Site; onClose: () => void; onSaved: (site: Site) => void }) {
  const [value, setValue] = useState(() => addressFields(site))
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const save = async () => {
    setBusy(true)
    setError('')
    try {
      const saved = await api.correctAddress(site.id, value)
      notifications.show({ color: 'green', message: `Adresse von ${site.name} korrigiert.` })
      onSaved(saved)
    } catch (e) {
      setError(messageOf(e))
      setBusy(false)
    }
  }
  return (
    <Sheet title={`Adresse korrigieren · ${site.name}`} onClose={onClose} size="lg">
      <Stack gap="sm">
        <AddressInputs value={value} onChange={setValue} />
        {error && <Alert color="red" variant="light">{error}</Alert>}
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>Abbrechen</Button>
          <Button loading={busy} disabled={sameAddress(value, addressFields(site))} onClick={() => void save()}>Speichern</Button>
        </Group>
      </Stack>
    </Sheet>
  )
}
