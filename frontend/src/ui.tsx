import { useEffect, useState, type ReactNode } from 'react'
import { ApiError, pageSize } from './api'

const errors: Record<number, string> = {
  400: 'Girilen bilgileri kontrol edin',
  401: 'Giriş doğrulanamadı',
  403: 'Bu işlem için yetkiniz yok',
  404: 'Kayıt bulunamadı',
  409: 'İşlem çakışması',
}

export function ErrorCard({ error, conflictHint = 'Kota veya kayıt durumu değişmiş olabilir. Güncel durumu kontrol edip yeniden deneyin.' }:
  { error: unknown; conflictHint?: string | null }) {
  if (!error) return null
  if (!(error instanceof ApiError)) {
    return <div className="notice error" role="alert">{error instanceof Error ? error.message : 'Beklenmeyen bir hata oluştu.'}</div>
  }
  const messages = Object.values(error.problem.errors ?? {}).flat()
  return <div className={`notice ${error.status === 409 ? 'conflict' : 'error'}`} role="alert">
    <strong>{errors[error.status] ?? error.problem.title ?? 'İşlem başarısız'} · {error.status}</strong>
    {error.problem.detail && <p>{error.problem.detail}</p>}
    {error.status === 409 && conflictHint && <p>{conflictHint}</p>}
    {messages.length > 0 && <ul className="list-disc pl-5">{messages.map((message, index) => <li key={index}>{message}</li>)}</ul>}
  </div>
}

export function usePage<T>(load: (page: number, signal: AbortSignal) => Promise<T[]>) {
  const [page, setPage] = useState(0)
  const [revision, setRevision] = useState(0)
  const [result, setResult] = useState<{
    page: number; revision: number; rows: T[]; hasNext: boolean; error?: unknown
  }>()
  const current = result?.page === page && result.revision === revision ? result : undefined

  useEffect(() => {
    const controller = new AbortController()
    load(page, controller.signal).then(rows => {
      if (controller.signal.aborted) return
      if (rows.length === 0 && page > 0) {
        setPage(page - 1)
        return
      }
      setResult({ page, revision, rows: rows.slice(0, pageSize), hasNext: rows.length > pageSize })
    }).catch(error => {
      if (!controller.signal.aborted) setResult({ page, revision, rows: [], hasNext: false, error })
    })
    return () => controller.abort()
  }, [load, page, revision])

  return {
    page, setPage, rows: current?.rows ?? [], error: current?.error, hasNext: current?.hasNext ?? false,
    loading: !current, refresh: () => setRevision(value => value + 1),
  }
}

export function ListView<T>({ data, empty, children }: {
  data: ReturnType<typeof usePage<T>>; empty: string; children: (rows: T[]) => ReactNode
}) {
  if (data.loading) return <div className="empty" role="status">Yükleniyor…</div>
  if (data.error) return <ErrorCard error={data.error} />
  return <>
    {data.rows.length ? children(data.rows) : <div className="empty">{empty}</div>}
    {(data.page > 0 || data.hasNext) && <nav className="pagination" aria-label="Sayfalar">
      <button disabled={data.page === 0} onClick={() => data.setPage(data.page - 1)}>Önceki</button>
      <span>Sayfa {data.page + 1}</span>
      <button disabled={!data.hasNext} onClick={() => data.setPage(data.page + 1)}>Sonraki</button>
    </nav>}
  </>
}

export function useAction(refresh: () => void) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<unknown>()
  const [message, setMessage] = useState('')
  async function run(action: () => Promise<void>, success: string) {
    setBusy(true)
    setError(undefined)
    setMessage('')
    try {
      await action()
      setMessage(success)
      refresh()
    } catch (error) {
      setError(error)
      if (error instanceof ApiError && [404, 409].includes(error.status)) refresh()
    } finally {
      setBusy(false)
    }
  }
  return { busy, error, message, run }
}

const formatter = new Intl.DateTimeFormat('tr-TR', { dateStyle: 'medium', timeStyle: 'short' })
export const date = (value: string | null) => value ? formatter.format(new Date(value)) : '—'

const labels: Record<string, string> = {
  Pending: 'Bekliyor', Confirmed: 'Onaylandı', Cancelled: 'İptal edildi', Expired: 'Süresi doldu',
  Delivered: 'Teslim edildi', Retrying: 'Yeniden deneniyor', Failed: 'Başarısız',
}

export function Status({ value }: { value: string }) {
  return <span className={`status ${value.toLowerCase()}`}><i />{labels[value]}</span>
}

export function PageHeader({ title, description, refresh, disabled, children }: {
  title: string; description: string; refresh: () => void; disabled: boolean; children?: ReactNode
}) {
  return <header className="page-heading">
    <div><h1>{title}</h1><p>{description}</p></div>
    <div className="flex flex-wrap gap-2">
      {children}
      <button disabled={disabled} onClick={refresh}>↻ Yenile</button>
    </div>
  </header>
}

export function Snapshot({ value }: { value: string | null }) {
  if (value === null) return <p className="muted">Kayıt yok</p>
  let formatted = value
  try {
    formatted = JSON.stringify(JSON.parse(value), null, 2)
  } catch {
    // Preserve the original snapshot if it isn't valid JSON.
  }
  return <pre>{formatted}</pre>
}
