import type { Site } from '../api/types'

/** The address of a site in the three fields of the form: street with the house number, postal code, town. */
export interface AddressFields {
  street: string
  postalCode: string
  city: string
}

export const addressFields = (site: Site): AddressFields => ({
  street: [site.street, site.houseNumber].filter(Boolean).join(' '),
  postalCode: site.postalCode ?? '',
  city: site.city ?? '',
})

/** "Hauptstraße 5, 16341 Panketal". */
export const addressLine = (fields: AddressFields) =>
  [fields.street.trim(), [fields.postalCode.trim(), fields.city.trim()].filter(Boolean).join(' ')].filter(Boolean).join(', ')

export const sameAddress = (a: AddressFields, b: AddressFields) =>
  a.street.trim() === b.street.trim() && a.postalCode.trim() === b.postalCode.trim() && a.city.trim() === b.city.trim()

/**
 * The address of a finished protocol to save on the site: only when it was corrected at the customer (a protocol
 * begun before the fields came has none).
 */
export function correctedAddress(protocol: { street?: string; postalCode?: string; city?: string; plannedAddress?: AddressFields }): AddressFields | undefined {
  if (protocol.street === undefined || !protocol.plannedAddress) return undefined
  const fields = { street: protocol.street.trim(), postalCode: (protocol.postalCode ?? '').trim(), city: (protocol.city ?? '').trim() }
  return sameAddress(fields, protocol.plannedAddress) ? undefined : fields
}
