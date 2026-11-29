/** The longer side of a photo as it is kept: sharp enough to zoom on a phone, a few 100 KB as a JPEG. */
export const PHOTO_MAX_SIDE = 1600
const QUALITY = 0.8

/** The address of a photo kept on the server, for an <img>. */
export const photoUrl = (photoId: number) => `/api/sites/photos/${photoId}`

/** A photo chosen but not sent yet: a preview from the file itself, and the words under it. */
export interface PendingPhoto {
  key: string
  file: File
  preview: string
  caption: string
}

export const newKey = () =>
  typeof crypto !== 'undefined' && 'randomUUID' in crypto ? crypto.randomUUID() : `${Date.now()}-${Math.random().toString(36).slice(2)}`

export const pendingPhoto = (file: File): PendingPhoto => ({ key: newKey(), file, preview: URL.createObjectURL(file), caption: '' })

function blobToBase64(blob: Blob): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader()
    reader.onload = () => resolve(String(reader.result).replace(/^data:[^,]*,/, ''))
    reader.onerror = () => reject(reader.error ?? new Error('Das Bild konnte nicht gelesen werden.'))
    reader.readAsDataURL(blob)
  })
}

/**
 * A photo from the camera (often 4–10 MB) made smaller before it is sent: the longer side at most PHOTO_MAX_SIDE,
 * as a JPEG, turned the right way up. Where the browser cannot (an old one), the file as it is.
 */
export async function shrinkPhoto(file: File): Promise<{ contentBase64: string; contentType: string }> {
  try {
    const bitmap = await createImageBitmap(file, { imageOrientation: 'from-image' })
    const scale = Math.min(1, PHOTO_MAX_SIDE / Math.max(bitmap.width, bitmap.height))
    const canvas = document.createElement('canvas')
    canvas.width = Math.max(1, Math.round(bitmap.width * scale))
    canvas.height = Math.max(1, Math.round(bitmap.height * scale))
    const context = canvas.getContext('2d')
    if (!context) throw new Error('no canvas')
    // A PNG with transparent parts gets a white ground, not a black one.
    context.fillStyle = '#fff'
    context.fillRect(0, 0, canvas.width, canvas.height)
    context.drawImage(bitmap, 0, 0, canvas.width, canvas.height)
    bitmap.close()
    const blob = await new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, 'image/jpeg', QUALITY))
    if (!blob) throw new Error('no blob')
    return { contentBase64: await blobToBase64(blob), contentType: 'image/jpeg' }
  } catch {
    return { contentBase64: await blobToBase64(file), contentType: file.type || 'image/jpeg' }
  }
}

/** Sends one photo to a service call, made smaller first. */
export async function sendPhoto<T>(
  upload: (input: { contentBase64: string; contentType: string; clientKey: string; caption?: string }) => Promise<T>,
  photo: PendingPhoto,
): Promise<T> {
  const shrunk = await shrinkPhoto(photo.file)
  return upload({ ...shrunk, clientKey: photo.key, caption: photo.caption.trim() || undefined })
}
