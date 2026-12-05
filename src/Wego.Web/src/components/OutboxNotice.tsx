import { Alert, Button, Group, Text } from '@mantine/core'
import { useEffect, useState } from 'react'
import { sendAndTell } from '../lib/sendVisits'
import { outbox, OUTBOX_EVENT } from '../lib/tabletStore'

/**
 * On the tablet: how many PDFs of finished visits still wait to be sent (no internet at the customer). Once it is
 * online the visitor is asked (see OutboxPrompt); "Jetzt übertragen" sends at once. Nothing shows while nothing waits.
 */
export function OutboxNotice() {
  const [waiting, setWaiting] = useState(0)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    let alive = true
    const count = () => void outbox().then((items) => { if (alive) setWaiting(items.length) })
    count()
    window.addEventListener(OUTBOX_EVENT, count)
    window.addEventListener('online', count)
    return () => {
      alive = false
      window.removeEventListener(OUTBOX_EVENT, count)
      window.removeEventListener('online', count)
    }
  }, [])

  if (waiting === 0) return null
  return (
    <Alert color="orange" variant="light" mt="xs" p="xs" className="outbox-notice">
      <Group justify="space-between" gap="xs" wrap="wrap">
        <Text size="sm">
          {waiting === 1 ? '1 Dokument einer Besichtigung ist' : `${waiting} Dokumente von Besichtigungen sind`} noch nicht übertragen.
          Mit Internet wird gefragt, ob {waiting === 1 ? 'es' : 'sie'} übertragen werden {waiting === 1 ? 'soll' : 'sollen'}.
        </Text>
        <Button size="compact-sm" variant="light" color="orange" loading={busy}
          onClick={() => { setBusy(true); void sendAndTell().then((result) => setWaiting(result.left.length)).finally(() => setBusy(false)) }}>
          Jetzt übertragen
        </Button>
      </Group>
    </Alert>
  )
}
