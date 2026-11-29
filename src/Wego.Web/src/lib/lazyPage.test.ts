import { afterEach, describe, expect, it, vi } from 'vitest'
import { isChunkError, loadPart } from './lazyPage'

const chunkError = () => new TypeError('Failed to fetch dynamically imported module: https://planer.wego-badcenter.de/assets/EmployeesPage-BBp.js')

describe('loadPart', () => {
  afterEach(() => {
    vi.useRealTimers()
    vi.restoreAllMocks()
  })

  it('tries again when a part could not be fetched for a moment', async () => {
    vi.useFakeTimers()
    const load = vi.fn<() => Promise<string>>().mockRejectedValueOnce(chunkError()).mockResolvedValueOnce('page')
    const loaded = loadPart(load)
    await vi.advanceTimersByTimeAsync(1000)
    await expect(loaded).resolves.toBe('page')
    expect(load).toHaveBeenCalledTimes(2)
  })

  it('gives up offline after three tries, and other errors at once', async () => {
    vi.useFakeTimers()
    vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
    const load = vi.fn<() => Promise<string>>().mockRejectedValue(chunkError())
    const loaded = loadPart(load)
    const caught = loaded.catch((error: unknown) => error)
    await vi.advanceTimersByTimeAsync(3000)
    expect(isChunkError(await caught)).toBe(true)
    expect(load).toHaveBeenCalledTimes(3)

    const broken = vi.fn<() => Promise<string>>().mockRejectedValue(new Error('kaputt'))
    await expect(loadPart(broken)).rejects.toThrow('kaputt')
    expect(broken).toHaveBeenCalledTimes(1)
  })
})
