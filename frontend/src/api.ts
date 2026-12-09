export type Role = 'Admin' | 'Operator' | 'Viewer'
export type Session = { accessToken: string; expiresAt: string; role: Role; username: string }
export type EventPool = {
  id: string; name: string; totalCapacity: number; remainingQuota: number; salesEndsAt: string
}
export type CreateEventPoolRequest = Pick<EventPool, 'name' | 'totalCapacity' | 'salesEndsAt'>
export type Reservation = {
  id: string; eventPoolId: string; quantity: number; expiresAt: string
  status: 'Pending' | 'Confirmed' | 'Cancelled' | 'Expired'
  createdByUserId: string; createdAt: string
}
export type AuditLog = {
  id: string; actorUserId: string | null; actorRole: Role | null
  action: string; entityType: string; entityId: string; occurredAt: string
  beforeState: string | null; afterState: string | null
}
export type WebhookDelivery = {
  id: string; eventType: string; targetUrl: string; payload: string
  status: 'Pending' | 'Delivered' | 'Retrying' | 'Failed'
  attemptCount: number; lastStatusCode: number | null; lastError: string | null
  createdAt: string; lastAttemptAt: string | null
}
type ProblemDetails = {
  title?: string; detail?: string; errors?: Record<string, string[]>
}

export class ApiError extends Error {
  constructor(public status: number, public problem: ProblemDetails) {
    super(problem.detail || problem.title || `HTTP ${status}`)
  }
}

const baseUrl = (import.meta.env.VITE_API_URL || 'http://localhost:5000').replace(/\/+$/, '')
export const pageSize = 25

async function request<T>(path: string, options: RequestInit = {}, token?: string): Promise<T> {
  const headers = new Headers(options.headers)
  if (token) headers.set('Authorization', `Bearer ${token}`)
  if (options.body) headers.set('Content-Type', 'application/json')

  let response: Response
  try {
    response = await fetch(`${baseUrl}/api/${path}`, { ...options, headers })
  } catch (error) {
    if (options.signal?.aborted) throw error
    throw new Error('API’ye ulaşılamadı. Bağlantınızı ve API adresini kontrol edip yeniden deneyin.')
  }
  if (!response.ok) {
    const problem: ProblemDetails | null = await response.json().catch(() => null)
    throw new ApiError(response.status, problem ?? {})
  }
  // Some successful operations return no response body.
  return await response.text().then(body => body ? JSON.parse(body) : undefined) as T
}

export const login = (username: string, password: string) =>
  request<Session>('auth/login', { method: 'POST', body: JSON.stringify({ username, password }) })

export const register = (username: string, email: string, password: string) =>
  request<Session>('auth/register', { method: 'POST', body: JSON.stringify({ username, email, password }) })

export function createApi(token: string, onUnauthorized: () => void) {
  async function send<T>(path: string, options?: RequestInit) {
    try {
      return await request<T>(path, options, token)
    } catch (error) {
      if (error instanceof ApiError && error.status === 401 && !options?.signal?.aborted) onUnauthorized()
      throw error
    }
  }

  const list = <T>(path: string, page: number, signal: AbortSignal) =>
    send<T[]>(`${path}?offset=${page * pageSize}&limit=${pageSize + 1}`, { signal })

  return {
    eventPools: (page: number, signal: AbortSignal) => list<EventPool>('event-pools', page, signal),
    createEventPool: (pool: CreateEventPoolRequest) => send<EventPool>('event-pools', {
      method: 'POST', body: JSON.stringify(pool),
    }),
    deleteEventPool: (id: string) => send<void>(`event-pools/${id}`, { method: 'DELETE' }),
    reservations: (page: number, signal: AbortSignal) => list<Reservation>('reservations', page, signal),
    auditLogs: (page: number, signal: AbortSignal) => list<AuditLog>('audit-logs', page, signal),
    webhooks: (page: number, signal: AbortSignal) => list<WebhookDelivery>('webhooks', page, signal),
    eventPool: (id: string, signal: AbortSignal) => send<EventPool>(`event-pools/${id}`, { signal }),
    reserve: (eventPoolId: string, quantity: number, key: string) => send<Reservation>('reservations', {
      method: 'POST', body: JSON.stringify({ eventPoolId, quantity }), headers: { 'Idempotency-Key': key },
    }),
    transition: (id: string, action: 'confirm' | 'cancel') =>
      send<Reservation>(`reservations/${id}/${action}`, { method: 'POST' }),
    retry: (id: string) => send<void>(`webhooks/${id}/retry`, { method: 'POST' }),
  }
}
