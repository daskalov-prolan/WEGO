import { Alert, Button, Code, Group, Stack } from '@mantine/core'
import { Component, type ErrorInfo, type ReactNode } from 'react'
import { isChunkError } from '../lib/lazyPage'

interface State {
  error: Error | null
}

/** Shows what went wrong instead of an empty page, with a way back. */
export class ErrorBoundary extends Component<{ children: ReactNode }, State> {
  state: State = { error: null }

  static getDerivedStateFromError(error: Error): State {
    return { error }
  }

  componentDidCatch(error: Error, info: ErrorInfo) {
    console.error(error, info.componentStack)
  }

  // Another page chosen (e.g. back to Mein Plan): tried afresh, not the message kept until the app is closed.
  private readonly onHashChange = () => {
    if (this.state.error) this.setState({ error: null })
  }

  componentDidMount() {
    window.addEventListener('hashchange', this.onHashChange)
  }

  componentWillUnmount() {
    window.removeEventListener('hashchange', this.onHashChange)
  }

  render() {
    if (!this.state.error) return this.props.children
    // A part of the app not fetched: mostly no internet just then; said plainly, the way back first.
    if (isChunkError(this.state.error)) {
      return (
        <div className="page">
          <Alert color="red" title="Diese Seite konnte nicht geladen werden">
            <Stack gap="sm">
              <span>
                {navigator.onLine
                  ? 'Die Verbindung war kurz unterbrochen. Bitte die Seite neu laden.'
                  : 'Das Gerät ist gerade ohne Internet. Diese Seite war hier noch nie geöffnet und ist deshalb nicht gespeichert. Mein Plan geht auch ohne Internet.'}
              </span>
              <Group gap="xs">
                <Button onClick={() => window.location.reload()}>Seite neu laden</Button>
                <Button variant="default" onClick={() => { window.location.hash = '#/mein-plan'; window.location.reload() }}>
                  Zu Mein Plan
                </Button>
              </Group>
              <Code block>{this.state.error.message}</Code>
            </Stack>
          </Alert>
        </div>
      )
    }
    return (
      <div className="page">
        <Alert color="red" title="Diese Seite konnte nicht angezeigt werden">
          <Stack gap="sm">
            <span>Bitte laden Sie die Seite neu. Tritt der Fehler wieder auf, schicken Sie uns diese Meldung:</span>
            <Code block>{this.state.error.message}</Code>
            <Button w="fit-content" onClick={() => window.location.reload()}>
              Seite neu laden
            </Button>
          </Stack>
        </Alert>
      </div>
    )
  }
}
