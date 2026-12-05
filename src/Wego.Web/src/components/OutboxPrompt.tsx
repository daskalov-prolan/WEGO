import { Button, Group, Stack, Text } from '@mantine/core'
import { useCallback, useEffect, useRef, useState } from 'react'
import { sendAndTell } from '../lib/sendVisits'
import { outbox, OUTBOX_EVENT, visitNames, type OutboxItem } from '../lib/tabletStore'
import { Sheet } from './Sheet'

/** After "Später": asked again at the next connection, or when the app is opened again after this long. */
const ASK_AGAIN_MS = 30 * 60_000

/**
 * On the tablet: visits finished without internet are not sent by themselves. Once the tablet is online again (a
 * new connection, the app opened again) the visitor is asked to send them, so that he does not forget; afterwards
 * he is told whether it worked. Nothing shows while nothing waits.
 */
export function OutboxPrompt() {
  const [waiting, setWaiting] = useState<OutboxItem[]>([])
  const [open, setOpen] = useState(false)
  const [busy, setBusy] = useState(false)
  const laterAt = useRef(0)

  // force: a new connection asks again even after "Später".
  const check = useCallback((force: boolean) => {
    if (!navigator.onLine) return
    if (!force && Date.now() - laterAt.current < ASK_AGAIN_MS) return
    void outbox().then((items) => {
      setWaiting(items)
      if (items.length > 0) setOpen(true)
    })
  }, [])

  useEffect(() => {
    check(true)
    const online = () => check(true)
    const visible = () => document.visibilityState === 'visible' && check(false)
    // What waits changed (sent from Mein Plan, or a visit just finished): the list in the dialog follows.
    const changed = () => void outbox().then((items) => {
      setWaiting(items)
      if (items.length === 0) setOpen(false)
    })
    window.addEventListener('online', online)
    document.addEventListener('visibilitychange', visible)
    window.addEventListener(OUTBOX_EVENT, changed)
    return () => {
      window.removeEventListener('online', online)
      document.removeEventListener('visibilitychange', visible)
      window.removeEventListener(OUTBOX_EVENT, changed)
    }
  }, [check])

  if (!open || waiting.length === 0) return null
  const visits = new Set(waiting.map((item) => item.siteName)).size
  const later = () => {
    laterAt.current = Date.now()
    setOpen(false)
  }
  return (
    <Sheet title="Besichtigungen übertragen?" onClose={later} size="md">
      <Stack gap="md">
        <Text>
          Das Tablet hat wieder Internet. {visits === 1 ? 'Die Besichtigung' : `${visits} Besichtigungen`} bei <b>{visitNames(waiting)}</b>{' '}
          {visits === 1 ? 'ist' : 'sind'} abgeschlossen, aber noch nicht übertragen.
        </Text>
        <Text>Jetzt an die Planer übertragen?</Text>
        <Group justify="flex-end">
          <Button size="md" variant="default" onClick={later}>
            Später
          </Button>
          <Button
            size="md"
            loading={busy}
            onClick={() => {
              setBusy(true)
              void sendAndTell().finally(() => {
                setBusy(false)
                setOpen(false)
                // Failed: asked again at the next connection.
                laterAt.current = Date.now()
              })
            }}
          >
            Jetzt übertragen
          </Button>
        </Group>
      </Stack>
    </Sheet>
  )
}
