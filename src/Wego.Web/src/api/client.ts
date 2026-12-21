import type {
  DoneReport,
  OfferRate,
  SiteDocument,
  SitePhoto,
  MyCalendar,
  Meeting,
  MeetingInput,
  MeetingRequest,
  VisitPlan,
  Absence,
  AbsenceInput,
  AbsenceRange,
  Access,
  Activity,
  ActivityDef,
  ActivityInput,
  CalendarNote,
  CalendarNoteInput,
  DayEntryInput,
  Employee,
  EmployeeInput,
  EmployeeOverview,
  EmployeeReport,
  MyVacation,
  EmployeeVacation,
  Entry,
  HolidayKind,
  NamedItem,
  Offers,
  Plan,
  Planner,
  SchoolHoliday,
  Site,
  SiteHourlyRate,
  SiteInput,
  SiteMapLocation,
  SiteMapLocations,
  SiteReport,
  SiteStatus,
  StatusChange,
  StepInput,
  User,
  Vacation,
} from './types'

export const UNAUTHORIZED_EVENT = 'wego:unauthorized'

export class ApiError extends Error {
  status: number

  constructor(status: number, message: string) {
    super(message)
    this.status = status
  }
}

async function request<T>(method: string, url: string, body?: unknown): Promise<T> {
  const response = await fetch(url, {
    method,
    headers: body === undefined ? undefined : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
    credentials: 'same-origin',
  })

  if (!response.ok) {
    if (response.status === 401 && !url.startsWith('/api/auth/')) {
      window.dispatchEvent(new Event(UNAUTHORIZED_EVENT))
    }
    throw new ApiError(response.status, await errorMessage(response))
  }

  if (response.status === 204) return undefined as T
  return (await response.json()) as T
}

async function errorMessage(response: Response): Promise<string> {
  try {
    const data = await response.json()
    if (typeof data?.message === 'string') return data.message
    if (typeof data?.detail === 'string') return data.detail
  } catch {
    // no JSON body
  }
  if (response.status === 403) return 'Dafür fehlt Ihnen die Berechtigung.'
  if (response.status === 429) return 'Zu viele Versuche. Bitte warten Sie einen Moment.'
  return `Die Anfrage ist fehlgeschlagen (${response.status}).`
}

export function messageOf(error: unknown): string {
  return error instanceof Error ? error.message : 'Unbekannter Fehler.'
}

export const api = {
  me: () => request<User>('GET', '/api/auth/me'),
  login: (userName: string, password: string) => request<User>('POST', '/api/auth/login', { userName, password }),
  logout: () => request<void>('POST', '/api/auth/logout'),
  changePassword: (currentPassword: string, newPassword: string) =>
    request<void>('POST', '/api/auth/password', { currentPassword, newPassword }),

  plan: (year: number) => request<Plan>('GET', `/api/plan?year=${year}`),
  saveDay: (employeeId: number, date: string, entries: DayEntryInput[]) =>
    request<Entry[]>('PUT', `/api/plan/${employeeId}/${date}`, entries),
  /** Replaces the entries of several employee days in one transaction. */
  saveDays: (days: { employeeId: number; date: string; entries: DayEntryInput[] }[]) =>
    request<Entry[]>('PUT', '/api/plan/batch', days),
  createNote: (input: CalendarNoteInput) => request<CalendarNote>('POST', '/api/plan/notes', input),
  updateNote: (id: number, input: CalendarNoteInput) => request<CalendarNote>('PUT', `/api/plan/notes/${id}`, input),
  deleteNote: (id: number) => request<void>('DELETE', `/api/plan/notes/${id}`),

  sites: () => request<Site[]>('GET', '/api/sites'),
  /** The places of the sites for the map; a few addresses more are looked up with every call. */
  siteLocations: () => request<SiteMapLocations>('GET', '/api/sites/locations'),
  siteLocation: (id: number) => request<SiteMapLocation>('GET', `/api/sites/${id}/location`),
  planners: () => request<Planner[]>('GET', '/api/sites/planners'),
  /** The town of a postal code, in Berlin with the borough ("Berlin-Pankow"). */
  postalCode: (code: string, street: string | null) =>
    request<{ postalCode: string; city: string }>(
      'GET',
      `/api/postal-codes/${code}${street ? `?street=${encodeURIComponent(street)}` : ''}`,
    ),
  createSite: (input: SiteInput) => request<Site>('POST', '/api/sites', input),
  updateSite: (id: number, input: SiteInput) => request<Site>('PUT', `/api/sites/${id}`, input),
  /** Moves the entries of a duplicate to the remaining site and deletes the duplicate. */
  mergeSite: (id: number, targetId: number) => request<Site>('POST', `/api/sites/${id}/merge`, { targetId }),
  deleteSite: (id: number, withEntries = false) =>
    request<void>('DELETE', `/api/sites/${id}${withEntries ? '?withEntries=true' : ''}`),
  changeSiteStatus: (id: number, status: SiteStatus) => request<Site>('POST', `/api/sites/${id}/status`, { status }),
  /** The customer confirmed the appointment: a service call or a site in the Bauphase. */
  confirmSite: (id: number, asService: boolean) => request<Site>('POST', `/api/sites/${id}/confirm`, { asService }),
  /** Asks the craftsman (again) to confirm a service call, or fixes it without (ask false). */
  askConfirmation: (id: number, ask: boolean) => request<Site>('POST', `/api/sites/${id}/confirmation`, { ask }),
  /** The craftsman answers in Mein Plan: yes, or no with a few words. */
  answerConfirmation: (id: number, accept: boolean, note: string | null) =>
    request<Site>('POST', `/api/me/confirmations/${id}`, { accept, note }),
  updateSiteTask: (id: number, activity: Activity, estimatedDays: number, notNeeded: boolean) =>
    request<Site>('PUT', `/api/sites/${id}/tasks/${activity}`, { estimatedDays, notNeeded }),
  /** The offer phase: the enquiries with their steps, and the sites decided lately. */
  offers: () => request<Offers>('GET', '/api/offers'),
  /** Plans the step (in its order; planned again, it moves) and gives the offers anew. */
  planOfferStep: (siteId: number, input: StepInput) => request<Offers>('POST', `/api/offers/${siteId}/steps`, input),
  /** The customer says yes; without a start it waits among the unscheduled until fixStart. */
  acceptOffer: (siteId: number, plannedStart: string | null, note: string | null) =>
    request<Offers>('POST', `/api/offers/${siteId}/accept`, { plannedStart, note }),
  /** The invoice of the visit written (or, by mistake, not yet). */
  visitInvoice: (siteId: number, done: boolean) => request<Offers>('POST', `/api/offers/${siteId}/visit-invoice`, { done }),
  fixStart: (siteId: number, plannedStart: string) => request<Offers>('POST', `/api/offers/${siteId}/start`, { plannedStart }),
  declineOffer: (siteId: number, reason: string, note: string | null) =>
    request<Offers>('POST', `/api/offers/${siteId}/decline`, { reason, note }),
  /** A customer who said no goes on after all: back into the offer phase. */
  reopenOffer: (siteId: number, note: string | null) => request<Offers>('POST', `/api/offers/${siteId}/reopen`, { note }),
  /** The reasons of saying no at the step where the customer stands. */
  declineReasons: (siteId: number) => request<{ step: string; reasons: string[] }>('GET', `/api/offers/${siteId}/decline-reasons`),
  discardDeclineReport: (siteId: number) => request<Offers>('POST', `/api/offers/${siteId}/decline-report/discard`),
  siteHistory: (id: number) => request<StatusChange[]>('GET', `/api/sites/${id}/history`),
  site: (id: number) => request<Site>('GET', `/api/sites/${id}`),
  /** The documents of a site: planners and the visitor of the site. */
  siteDocuments: (siteId: number) => request<SiteDocument[]>('GET', `/api/sites/${siteId}/documents`),
  /** What was filled in on the tablet for a protocol (the planners only). */
  documentData: (documentId: number) => request<unknown>('GET', `/api/sites/documents/${documentId}/data`),
  offerRates: () => request<OfferRate[]>('GET', '/api/offer-rates'),
  saveOfferRates: (rates: OfferRate[]) => request<OfferRate[]>('PUT', '/api/offer-rates', rates),
  uploadDocument: (siteId: number, input: {
    kind: string; fileName: string; contentBase64: string; clientKey: string; data?: string
    /** Corrected at the customer: saved on the site with the document. */
    address?: { street: string; postalCode: string; city: string }
  }) => request<SiteDocument>('POST', `/api/sites/${siteId}/documents`, input),
  /** The address corrected by who visits (or a planner). */
  correctAddress: (siteId: number, address: { street: string; postalCode: string; city: string }) =>
    request<Site>('POST', `/api/sites/${siteId}/address`, address),
  /** The photos of a service call: the planners and the craftsmen with the call in their plan. */
  sitePhotos: (siteId: number) => request<SitePhoto[]>('GET', `/api/sites/${siteId}/photos`),
  uploadPhoto: (siteId: number, input: { contentBase64: string; contentType: string; clientKey: string; caption?: string }) =>
    request<SitePhoto>('POST', `/api/sites/${siteId}/photos`, input),
  photoCaption: (photoId: number, caption: string) => request<SitePhoto>('PUT', `/api/sites/photos/${photoId}`, { caption }),
  deletePhoto: (photoId: number) => request<void>('DELETE', `/api/sites/photos/${photoId}`),
  /** Sites set to done by a Planer A, not seen by a Planer G yet (Planer G only). */
  doneReports: () => request<DoneReport[]>('GET', '/api/sites/done-reports'),
  doneReportSeen: (siteId: number) => request<void>('POST', `/api/sites/${siteId}/done-report/seen`),

  /** One year, or without it the whole time of the site. */
  siteReport: (id: number, year?: number) =>
    request<SiteReport>('GET', `/api/reports/sites/${id}${year === undefined ? '' : `?year=${year}`}`),
  employeeReport: (id: number, year: number) =>
    request<EmployeeReport>('GET', `/api/reports/employees/${id}?year=${year}`),
  myVacation: (year: number) => request<MyVacation>('GET', `/api/me/vacation?year=${year}`),
  teamVacation: (year: number) => request<EmployeeVacation[]>('GET', `/api/vacation?year=${year}`),
  vacationOverview: (year: number) => request<Vacation[]>('GET', `/api/reports/vacation?year=${year}`),
  /** Whether something changed: the version, the last changes with who made them, and who asks. */
  myCalendar: () => request<MyCalendar>('GET', '/api/me/calendar'),
  /** The link to the own appointments (made anew: the old one no longer works). */
  makeCalendarLink: (renew = false) => request<MyCalendar>('POST', `/api/me/calendar/link${renew ? '?renew=true' : ''}`),
  /** One more own calendar shared with the plan. */
  addOwnCalendar: (url: string) => request<MyCalendar>('POST', '/api/me/calendar/external', { url }),
  /** An own calendar no longer shared. */
  removeOwnCalendar: (id: number) => request<MyCalendar>('DELETE', `/api/me/calendar/external/${id}`),
  /** The own calendars read at once. */
  syncOwnCalendar: () => request<MyCalendar>('POST', '/api/me/calendar/sync'),
  meetings: () => request<Meeting[]>('GET', '/api/meetings'),
  createMeeting: (input: MeetingInput) => request<Meeting>('POST', '/api/meetings', input),
  updateMeeting: (id: number, input: MeetingInput) => request<Meeting>('PUT', `/api/meetings/${id}`, input),
  deleteMeeting: (id: number) => request<void>('DELETE', `/api/meetings/${id}`),
  /** One week otherwise: cancelled, or moved (new day and times). */
  changeMeetingWeek: (id: number, change: { date: string; cancelled: boolean; newDate?: string; newStartTime?: string; newEndTime?: string }) =>
    request<Meeting>('POST', `/api/meetings/${id}/changes`, change),
  restoreMeetingWeek: (id: number, date: string) => request<Meeting>('DELETE', `/api/meetings/${id}/changes?date=${date}`),
  /** A participant cannot come that week: he asks to be let off (a planner of group G decides). */
  askMeetingOff: (id: number, date: string, reason: string | null) => request<Meeting>('POST', `/api/meetings/${id}/absences`, { date, reason }),
  withdrawMeetingOff: (id: number, date: string) => request<Meeting>('DELETE', `/api/meetings/${id}/absences?date=${date}`),
  meetingRequests: () => request<MeetingRequest[]>('GET', '/api/meetings/requests'),
  decideMeetingOff: (id: number, date: string, employeeId: number, approve: boolean) =>
    request<Meeting>('POST', `/api/meetings/${id}/absences/decide`, { date, employeeId, approve }),
  changes: () => request<{ version: number; recent: { version: number; byId: number; by: string | null }[]; you: number }>('GET', '/api/changes'),
  visits: (employeeId?: number) => request<VisitPlan>('GET', `/api/visits${employeeId ? `?employeeId=${employeeId}` : ''}`),
  setVisitDay: (employeeId: number, date: string) => request<VisitPlan>('POST', '/api/visits/days', { employeeId, date }),
  removeVisitDay: (employeeId: number, date: string) => request<VisitPlan>('POST', '/api/visits/days/remove', { employeeId, date }),
  planVisit: (input: { employeeId: number; siteId: number; date: string; start: string }) => request<VisitPlan>('POST', '/api/visits', input),
  /** The customer says no: declined by a planner, reported by who visits (for a planner to confirm). */
  declineVisit: (employeeId: number, siteId: number, reason: string, note: string | null) =>
    request<VisitPlan>('POST', '/api/visits/decline', { employeeId, siteId, reason, note }),
  notReached: (employeeId: number, siteId: number) => request<VisitPlan>('POST', '/api/visits/not-reached', { employeeId, siteId }),
  /** The customer calls off the visit, a new one to be agreed later: back on top of the list. */
  postponeVisit: (employeeId: number, siteId: number) => request<VisitPlan>('POST', '/api/visits/postpone', { employeeId, siteId }),
  absences: (year: number) => request<Absence[]>('GET', `/api/absences?year=${year}`),
  saveAbsence: (input: AbsenceInput) => request<{ days: number; removedSites: number }>('POST', '/api/absences', input),
  removeAbsence: (range: AbsenceRange) => request<{ days: number }>('POST', '/api/absences/remove', range),

  employeeNames: () => request<NamedItem[]>('GET', '/api/employees/names'),
  employees: () => request<Employee[]>('GET', '/api/employees'),
  employeesOverview: () => request<EmployeeOverview[]>('GET', '/api/employees/overview'),
  createEmployee: (input: EmployeeInput) => request<Employee>('POST', '/api/employees', input),
  updateEmployee: (id: number, input: EmployeeInput) => request<Employee>('PUT', `/api/employees/${id}`, input),
  deleteEmployee: (id: number) => request<void>('DELETE', `/api/employees/${id}`),
  deleteEmployeePermanently: (id: number) => request<void>('DELETE', `/api/employees/${id}/permanently`),
  siteHourlyRates: (siteId: number) => request<SiteHourlyRate[]>('GET', `/api/sites/${siteId}/hourly-rates`),
  /** The wage of an employee on this site only; null goes back to the usual one. */
  setSiteHourlyRate: (siteId: number, employeeId: number, hourlyRate: number | null) =>
    request<SiteHourlyRate[]>('PUT', `/api/sites/${siteId}/hourly-rates/${employeeId}`, { hourlyRate }),

  createAccess: (id: number) => request<Access>('POST', `/api/employees/${id}/access`),

  activities: () => request<ActivityDef[]>('GET', '/api/activities'),
  createActivity: (input: ActivityInput) => request<ActivityDef>('POST', '/api/activities', input),
  updateActivity: (key: Activity, input: ActivityInput) => request<ActivityDef>('PUT', `/api/activities/${key}`, input),
  /** All activities as their keys, from first to last. */
  orderActivities: (keys: Activity[]) => request<ActivityDef[]>('PUT', '/api/activities/order', keys),
  activityUsage: (key: Activity) =>
    request<{ entries: number; employees: number; sites: number }>('GET', `/api/activities/${key}/usage`),
  deleteActivity: (key: Activity) => request<void>('DELETE', `/api/activities/${key}`),

  addSchoolHoliday:(name: string, startDate: string, endDate: string, kind: HolidayKind) =>
    request<SchoolHoliday>('POST', '/api/schoolholidays', { name, startDate, endDate, kind }),
  updateSchoolHoliday: (id: number, name: string, startDate: string, endDate: string, kind: HolidayKind) =>
    request<SchoolHoliday>('PUT', `/api/schoolholidays/${id}`, { name, startDate, endDate, kind }),
  deleteSchoolHoliday: (id: number) => request<void>('DELETE', `/api/schoolholidays/${id}`),
  importSchoolHolidays: (year: number) =>
    request<{ imported: number; total: number }>('POST', `/api/schoolholidays/import?year=${year}`),
}
