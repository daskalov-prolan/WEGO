import { Alert, FileButton, Modal, Text, TextInput, Title, UnstyledButton } from '@mantine/core'
import { useCallback, useEffect, useRef, useState } from 'react'
import { api, messageOf } from '../api/client'
import type { SitePhoto } from '../api/types'
import { pendingPhoto, photoUrl, sendPhoto, type PendingPhoto } from '../lib/photos'

const ACCEPT = 'image/jpeg,image/png,image/webp,image/heic,image/heif,image/*'

interface ViewerPhoto {
  src: string
  caption: string
}

/**
 * A photo as large as the screen: to the next one with the arrows, a swipe or the arrow keys; a tap (or click)
 * zooms in, and the zoomed photo is moved with the finger. Pinching works as well (the browser's own zoom).
 */
export function PhotoViewer({ photos, start, onClose }: { photos: ViewerPhoto[]; start: number; onClose: () => void }) {
  const [index, setIndex] = useState(start)
  const [zoomed, setZoomed] = useState(false)
  const touch = useRef<{ x: number; y: number } | null>(null)
  const count = photos.length
  const go = useCallback((step: number) => {
    setZoomed(false)
    setIndex((current) => (current + step + count) % count)
  }, [count])

  useEffect(() => {
    const key = (event: KeyboardEvent) => {
      if (event.key === 'ArrowRight') go(1)
      if (event.key === 'ArrowLeft') go(-1)
    }
    window.addEventListener('keydown', key)
    return () => window.removeEventListener('keydown', key)
  }, [go])

  const photo = photos[index]
  if (!photo) return null
  return (
    <Modal opened onClose={onClose} fullScreen withCloseButton={false} padding={0} classNames={{ content: 'photo-viewer', body: 'photo-viewer-body' }}>
      <div className="photo-viewer-top">
        <span>{count > 1 ? `${index + 1} / ${count}` : ''}</span>
        <UnstyledButton className="photo-viewer-close" aria-label="Schließen" onClick={onClose}>✕</UnstyledButton>
      </div>
      <div
        className={zoomed ? 'photo-viewer-stage zoomed' : 'photo-viewer-stage'}
        onTouchStart={(event) => {
          if (event.touches.length === 1) touch.current = { x: event.touches[0].clientX, y: event.touches[0].clientY }
          else touch.current = null
        }}
        onTouchEnd={(event) => {
          const from = touch.current
          touch.current = null
          if (!from || zoomed || count < 2) return
          const dx = event.changedTouches[0].clientX - from.x
          const dy = event.changedTouches[0].clientY - from.y
          if (Math.abs(dx) > 50 && Math.abs(dx) > Math.abs(dy) * 1.5) go(dx < 0 ? 1 : -1)
        }}
      >
        <img src={photo.src} alt={photo.caption || `Bild ${index + 1}`} onClick={() => setZoomed((z) => !z)} draggable={false} />
        {count > 1 && !zoomed && (
          <>
            <UnstyledButton className="photo-viewer-arrow left" aria-label="Voriges Bild" onClick={() => go(-1)}>‹</UnstyledButton>
            <UnstyledButton className="photo-viewer-arrow right" aria-label="Nächstes Bild" onClick={() => go(1)}>›</UnstyledButton>
          </>
        )}
      </div>
      <div className="photo-viewer-caption">{photo.caption}</div>
      {count > 1 && (
        <div className="photo-viewer-dots">
          {photos.map((p, i) => <i key={p.src} className={i === index ? 'on' : undefined} />)}
        </div>
      )}
    </Modal>
  )
}

function AddTile({ onFiles, busy }: { onFiles: (files: File[]) => void; busy?: boolean }) {
  return (
    <FileButton onChange={(files) => files.length > 0 && onFiles(files)} accept={ACCEPT} multiple>
      {(props) => (
        <UnstyledButton {...props} className="photo-add" disabled={busy}>
          <span className="photo-add-icon">📷</span>
          {busy ? 'Wird hochgeladen …' : 'Bilder hinzufügen'}
        </UnstyledButton>
      )}
    </FileButton>
  )
}

/** The ✕ on a photo; asks once more before it is gone. */
function DeleteButton({ onDelete }: { onDelete: () => void }) {
  const [asking, setAsking] = useState(false)
  if (!asking) {
    return <UnstyledButton className="photo-delete" aria-label="Bild löschen" onClick={() => setAsking(true)}>✕</UnstyledButton>
  }
  return (
    <div className="photo-delete-ask">
      <span>Löschen?</span>
      <UnstyledButton onClick={onDelete}>Ja</UnstyledButton>
      <UnstyledButton onClick={() => setAsking(false)}>Nein</UnstyledButton>
    </div>
  )
}

/**
 * Photos chosen in the window of a new service call, sent once the call is made (see ServiceForm): a preview of
 * each, the words under it, and the ✕ to leave it out again.
 */
export function PendingPhotos({ photos, onChange }: { photos: PendingPhoto[]; onChange: (photos: PendingPhoto[]) => void }) {
  const [viewing, setViewing] = useState<number | null>(null)
  return (
    <div className="site-photos">
      <Text size="sm" fw={500} mb={4}>Bilder für den Handwerker</Text>
      <div className="photo-grid">
        {photos.map((photo, index) => (
          <div key={photo.key} className="photo-tile">
            <UnstyledButton className="photo-thumb" onClick={() => setViewing(index)} aria-label={`Bild ${index + 1} groß`}>
              <img src={photo.preview} alt="" />
            </UnstyledButton>
            <UnstyledButton className="photo-delete" aria-label="Bild entfernen" onClick={() => {
              URL.revokeObjectURL(photo.preview)
              onChange(photos.filter((p) => p.key !== photo.key))
            }}>✕</UnstyledButton>
            <TextInput size="xs" variant="unstyled" className="photo-caption-input" placeholder="Beschriftung" maxLength={200}
              value={photo.caption} aria-label={`Beschriftung Bild ${index + 1}`}
              onChange={(event) => {
                const caption = event.currentTarget.value
                onChange(photos.map((p) => (p.key === photo.key ? { ...p, caption } : p)))
              }} />
          </div>
        ))}
        <AddTile onFiles={(files) => onChange([...photos, ...files.map(pendingPhoto)])} />
      </div>
      <Text size="xs" c="dimmed" mt={4}>Am Handy oder Tablet: Kamera oder Galerie · am PC: Datei wählen · werden verkleinert</Text>
      {viewing !== null && (
        <PhotoViewer photos={photos.map((p) => ({ src: p.preview, caption: p.caption }))} start={viewing} onClose={() => setViewing(null)} />
      )}
    </div>
  )
}

/**
 * The photos of a service call, for the planners (on the page of the call) and for the craftsmen with the call in
 * their plan ("Mein Plan"): both may add photos; a craftsman changes and deletes only his own.
 */
export function SitePhotos({ siteId, title = 'Bilder' }: { siteId: number; title?: string }) {
  const [photos, setPhotos] = useState<SitePhoto[] | null>(null)
  const [viewing, setViewing] = useState<number | null>(null)
  const [uploading, setUploading] = useState(0)
  const [error, setError] = useState('')

  useEffect(() => {
    let cancelled = false
    api.sitePhotos(siteId).then(
      (found) => { if (!cancelled) setPhotos(Array.isArray(found) ? found : []) },
      () => { if (!cancelled) setPhotos([]) },
    )
    return () => {
      cancelled = true
    }
  }, [siteId])

  const add = async (files: File[]) => {
    setError('')
    setUploading(files.length)
    const failed: string[] = []
    for (const file of files) {
      const photo = pendingPhoto(file)
      try {
        const added = await sendPhoto((input) => api.uploadPhoto(siteId, input), photo)
        setPhotos((current) => [...(current ?? []).filter((p) => p.id !== added.id), added])
      } catch (e) {
        failed.push(messageOf(e))
      } finally {
        URL.revokeObjectURL(photo.preview)
      }
      setUploading((n) => n - 1)
    }
    if (failed.length > 0) setError(`${failed.length} Bild${failed.length === 1 ? '' : 'er'} nicht hochgeladen: ${failed[0]}`)
  }

  const saveCaption = async (photo: SitePhoto, caption: string) => {
    if (caption.trim() === photo.caption) return
    try {
      const saved = await api.photoCaption(photo.id, caption)
      setPhotos((current) => (current ?? []).map((p) => (p.id === saved.id ? saved : p)))
    } catch (e) {
      setError(messageOf(e))
    }
  }

  const remove = async (photo: SitePhoto) => {
    try {
      await api.deletePhoto(photo.id)
      setPhotos((current) => (current ?? []).filter((p) => p.id !== photo.id))
    } catch (e) {
      setError(messageOf(e))
    }
  }

  if (photos === null) return null
  return (
    <div className="site-photos">
      <Title order={4} mb="xs" className="section-heading">
        {title}{photos.length > 0 ? ` (${photos.length})` : ''}
      </Title>
      <div className="photo-grid">
        {photos.map((photo, index) => (
          <div key={photo.id} className="photo-tile">
            <UnstyledButton className="photo-thumb" onClick={() => setViewing(index)} aria-label={`Bild ${index + 1} groß`}>
              <img src={photoUrl(photo.id)} alt={photo.caption} loading="lazy" />
            </UnstyledButton>
            {photo.mayChange && <DeleteButton onDelete={() => void remove(photo)} />}
            {photo.mayChange ? (
              <TextInput size="xs" variant="unstyled" className="photo-caption-input" placeholder="Beschriftung" maxLength={200}
                defaultValue={photo.caption} aria-label={`Beschriftung Bild ${index + 1}`}
                onBlur={(event) => void saveCaption(photo, event.currentTarget.value)}
                onKeyDown={(event) => { if (event.key === 'Enter') event.currentTarget.blur() }} />
            ) : (
              <Text size="xs" c="dimmed" className="photo-caption" lineClamp={2}>{photo.caption}</Text>
            )}
            {photo.createdBy && <Text size="10px" c="dimmed" className="photo-by">{photo.createdBy}</Text>}
          </div>
        ))}
        <AddTile onFiles={(files) => void add(files)} busy={uploading > 0} />
      </div>
      {error && <Alert color="red" variant="light" mt="xs">{error}</Alert>}
      {viewing !== null && (
        <PhotoViewer photos={photos.map((p) => ({ src: photoUrl(p.id), caption: p.caption }))} start={viewing} onClose={() => setViewing(null)} />
      )}
    </div>
  )
}
