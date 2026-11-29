import { lazy, type ComponentType } from 'react'

/** When the page was last loaded anew because a part could not be fetched: not again within a minute (no loop). */
const RELOADED_AT = 'wego-chunk-reload'

const wait = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms))

/** A part of the app that could not be fetched (no internet, or an older version still open after an update). */
export const isChunkError = (error: unknown) =>
  error instanceof Error &&
  /dynamically imported module|Importing a module script failed|error loading dynamically imported module|Failed to fetch/i.test(error.message)

function reloadedLately() {
  try {
    return Date.now() - Number(sessionStorage.getItem(RELOADED_AT) ?? 0) < 60_000
  } catch {
    return true
  }
}

/**
 * Loads a part of the app, trying again twice when the connection is weak for a moment (a tablet on Wi-Fi going to
 * sleep). Online and still failing: an older version of the app is open after an update, and the page is loaded
 * anew once. Offline it fails, and the page says so (see ErrorBoundary).
 */
export async function loadPart<T>(load: () => Promise<T>): Promise<T> {
  let last: unknown
  for (const delay of [0, 800, 2000]) {
    if (delay) await wait(delay)
    try {
      return await load()
    } catch (error) {
      last = error
      if (!isChunkError(error)) throw error
    }
  }
  if (navigator.onLine && !reloadedLately()) {
    try {
      sessionStorage.setItem(RELOADED_AT, String(Date.now()))
    } catch {
      // Without it the page is still loaded anew, only not guarded against a loop.
    }
    window.location.reload()
    // The page goes; nothing to show until then.
    return new Promise<T>(() => {})
  }
  throw last
}

const preloaders: (() => Promise<unknown>)[] = []

/** A page loaded when it is opened (see loadPart), with its loader kept to fetch it in advance (see preloadParts). */
export function lazyPage<P extends object>(load: () => Promise<ComponentType<P>>) {
  preloaders.push(load)
  return lazy(() => loadPart(load).then((component) => ({ default: component })))
}

/**
 * Fetches every page in advance, once the app is open and online: kept by the service worker, they open on the
 * tablet without internet as well (at a customer), and after an update nothing old is asked for later.
 */
export function preloadParts() {
  if (!navigator.onLine) return
  const run = () => preloaders.forEach((load) => void load().catch(() => {}))
  if ('requestIdleCallback' in window) window.requestIdleCallback(run, { timeout: 5000 })
  else setTimeout(run, 3000)
}
