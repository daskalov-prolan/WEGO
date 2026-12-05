import { notifications } from '@mantine/notifications'
import { sendOutbox, visitNames, type Sent } from './tabletStore'

/** Tells the visitor what a sending came to: all there, or why not and what still waits. */
export function tellSent(result: Sent) {
  if (result.left.length === 0) {
    notifications.show({
      color: 'green',
      autoClose: 8000,
      title: 'Übertragung erfolgreich',
      message: `${result.sent.length > 0 ? `Die Besichtigung bei ${visitNames(result.sent)} ist` : 'Alles ist'} bei den Planern angekommen.`,
    })
    return
  }
  notifications.show({
    color: 'red',
    autoClose: 12000,
    title: 'Übertragung fehlgeschlagen',
    message: `${result.error ?? ''} Noch nicht übertragen: ${visitNames(result.left)}. Beim nächsten WLAN wird wieder gefragt.`.trim(),
  })
}

/** Sends the visits that wait and tells how it went. */
export const sendAndTell = () =>
  sendOutbox().then((result) => {
    tellSent(result)
    return result
  })
