import { useEffect, useRef, useState, type FormEvent } from 'react'
import { ApiError, type createApi, type EventPool, type Reservation, type Role, type Session } from './api'
import { getSessionUserId } from './auth'
import { date, ErrorCard, ListView, PageHeader, Status, useAction, usePage } from './ui'

type Api = ReturnType<typeof createApi>

function ReservationForm({ pool, busy, onReserve, close }: {
  pool: EventPool; busy: boolean; close: () => void
  onReserve: (quantity: number, key: string) => void
}) {
  const [quantity, setQuantity] = useState('1')
  const [customKey, setCustomKey] = useState('')
  const automatic = useRef<{ quantity: number; key: string } | null>(null)
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const amount = Number(quantity)
    if (automatic.current?.quantity !== amount) {
      automatic.current = { quantity: amount, key: crypto.randomUUID() }
    }
    onReserve(amount, customKey.trim() || automatic.current.key)
  }

  return <form className="reservation-form" onSubmit={submit}>
    <label>Adet<input type="number" min="1" max="2147483647" required value={quantity}
      disabled={busy} onChange={event => setQuantity(event.target.value)} /></label>
    <label>Idempotency-Key <span className="muted">(isteğe bağlı)</span>
      <input placeholder="Boş bırakırsanız otomatik üretilir" maxLength={256}
        pattern="[ -~]+" value={customKey} disabled={busy} onChange={event => setCustomKey(event.target.value)} />
    </label>
    <div className="flex flex-wrap gap-2">
      <button className="primary" disabled={busy}>Rezervasyon oluştur</button>
      <button type="button" disabled={busy} onClick={close}>Vazgeç</button>
    </div>
    <span className="muted">Başarısız isteği aynı bilgilerle tekrar gönderirseniz otomatik anahtar korunur.</span>
    <span className="sr-only">Seçili etkinlik: {pool.name}</span>
  </form>
}

export function EventPools({ api, role }: { api: Api; role: Role }) {
  const data = usePage(api.eventPools)
  const action = useAction(data.refresh)
  const [form, setForm] = useState<EventPool | 'create' | null>(null)
  const creating = role === 'Admin' && form === 'create'
  const selected = form === 'create' ? null : form

  function submitPool(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    const salesEndsAt = new Date(String(fields.get('salesEndsAt')))

    void action.run(async () => {
      if (Number.isNaN(salesEndsAt.getTime())) throw new Error('Geçerli bir satış bitiş tarihi ve saati girin.')
      await api.createEventPool({
        name: String(fields.get('name')).trim(),
        totalCapacity: Number(fields.get('totalCapacity')),
        salesEndsAt: salesEndsAt.toISOString(),
      })
      setForm(null)
    }, 'Etkinlik havuzu oluşturuldu.')
  }

  function deletePool(pool: EventPool) {
    if (!window.confirm(`“${pool.name}” etkinlik havuzu silinsin mi?`)) return

    void action.run(async () => {
      await api.deleteEventPool(pool.id)
      setForm(current => current && current !== 'create' && current.id === pool.id ? null : current)
    }, 'Etkinlik havuzu silindi.')
  }

  return <>
    <PageHeader title="Etkinlik havuzları" description="Kalan kotayı ve satış bitiş tarihlerini takip edin."
      refresh={data.refresh} disabled={data.loading || action.busy}>
      {role === 'Admin' && <button type="button" className="primary" disabled={action.busy || creating}
        onClick={() => setForm('create')}>Yeni Etkinlik Ekle</button>}
    </PageHeader>
    <ErrorCard error={action.error} />
    {action.message && <p className="notice success" role="status">{action.message}</p>}
    {creating && <section className="panel form-panel" aria-labelledby="create-event-heading">
      <h2 id="create-event-heading">Yeni etkinlik havuzu</h2>
      <form onSubmit={submitPool}>
        <fieldset className="mt-4 grid max-w-xl gap-4" disabled={action.busy}>
          <label>Etkinlik adı<input name="name" required maxLength={200} /></label>
          <label>Toplam kapasite<input name="totalCapacity" type="number" required min="1" max="2147483647" step="1" /></label>
          <label>Satış bitiş tarihi ve saati<input name="salesEndsAt" type="datetime-local" required /></label>
          <div className="flex flex-wrap gap-2">
            <button className="primary">Etkinlik oluştur</button>
            <button type="button" onClick={() => setForm(null)}>Vazgeç</button>
          </div>
        </fieldset>
      </form>
    </section>}
    {selected && <section className="panel form-panel" aria-label="Yeni rezervasyon">
      <h2>{selected.name} için rezervasyon</h2>
      <ReservationForm key={selected.id} pool={selected} busy={action.busy} close={() => setForm(null)}
        onReserve={(quantity, key) => void action.run(async () => {
          await api.reserve(selected.id, quantity, key)
          setForm(null)
        }, 'Rezervasyon kaydı alındı. Güncel durumu Rezervasyonlar ekranında görebilirsiniz.')} />
    </section>}
    <ListView data={data} empty="Henüz etkinlik havuzu yok.">{rows => <div className="pool-grid">
      {rows.map(pool => {
        const open = Date.parse(pool.salesEndsAt) > Date.now()
        return <article className="panel pool-card" key={pool.id}>
          <div className="card-top"><span className="pool-icon" aria-hidden="true">▦</span>
            <span className={`status ${open ? 'confirmed' : 'expired'}`}><i />{open ? 'Satış açık' : 'Satış sona erdi'}</span></div>
          <h2>{pool.name}</h2>
          <div className="quota"><strong>{pool.remainingQuota}</strong> <span>/ {pool.totalCapacity} kalan kota</span></div>
          <progress value={pool.remainingQuota} max={pool.totalCapacity || 1} aria-label="Kalan kota" />
          <div className="pool-footer">
            <div><span className="muted">Satış bitişi</span><br />{date(pool.salesEndsAt)}</div>
            {role !== 'Viewer' && <div className="flex flex-wrap gap-2">
              <button disabled={action.busy || !open || pool.remainingQuota === 0}
                onClick={() => setForm(pool)}>Yer ayır</button>
              {role === 'Admin' && <button type="button" disabled={action.busy}
                aria-label={`${pool.name} etkinlik havuzunu sil`} onClick={() => deletePool(pool)}>Sil</button>}
            </div>}
          </div>
        </article>
      })}
    </div>}</ListView>
  </>
}

function ReservationTable({ rows, api, session, busy, transition }: {
  rows: Reservation[]
  api: Api; session: Session; busy: boolean
  transition: (id: string, operation: 'confirm' | 'cancel') => void
}) {
  const { role } = session
  const canWrite = role === 'Admin' || role === 'Operator'
  const operatorId = role === 'Operator' ? getSessionUserId(session) : null
  const [names, setNames] = useState<Record<string, string>>({})
  useEffect(() => {
    const controller = new AbortController()
    const ids = [...new Set(rows.map(row => row.eventPoolId))]
    void Promise.all(ids.map(async id => {
      try {
        const pool = await api.eventPool(id, controller.signal)
        if (!controller.signal.aborted) setNames(current => ({ ...current, [id]: pool.name }))
      } catch (error) {
        // If the related pool cannot be resolved, its ID remains visible.
        if (error instanceof ApiError && error.status === 404 && !controller.signal.aborted) {
          setNames(current => ({ ...current, [id]: 'Etkinlik bulunamadı' }))
        }
      }
    }))
    return () => controller.abort()
  }, [api, rows])

  return <div className="panel table-wrap"><table>
    <thead><tr><th>Etkinlik / Rezervasyon</th><th>Adet</th><th>Durum</th><th>Oluşturulma</th>
      <th>Bekleme sonu</th>{canWrite && <th>İşlem</th>}</tr></thead>
    <tbody>{rows.map(row => {
      const pending = row.status === 'Pending'
      const canCancel = pending || row.status === 'Confirmed'
      const canManage = role === 'Admin' || (operatorId !== null && row.createdByUserId === operatorId)

      return <tr key={row.id}>
        <td><strong>{names[row.eventPoolId] ?? row.eventPoolId}</strong><code className="record-id">{row.id}</code></td>
        <td>{row.quantity}</td><td><Status value={row.status} /></td><td>{date(row.createdAt)}</td><td>{date(row.expiresAt)}</td>
        {canWrite && <td>
          {canCancel && (canManage
            ? <div className="flex flex-wrap items-center gap-2">
              {pending && <button className="primary" disabled={busy || Date.parse(row.expiresAt) <= Date.now()}
                onClick={() => transition(row.id, 'confirm')}>Onayla</button>}
              <button disabled={busy} onClick={() => transition(row.id, 'cancel')}>İptal et</button>
            </div>
            : <span className="muted">İşlem yetkiniz yok</span>)}
        </td>}
      </tr>
    })}</tbody>
  </table></div>
}

export function Reservations({ api, session }: { api: Api; session: Session }) {
  const data = usePage(api.reservations)
  const action = useAction(data.refresh)

  return <>
    <PageHeader title="Rezervasyonlar" description="Ayrılan kotaları ve rezervasyon durumlarını inceleyin."
      refresh={data.refresh} disabled={data.loading || action.busy} />
    <ErrorCard error={action.error} />
    {action.message && <p className="notice success" role="status">{action.message}</p>}
    <ListView data={data} empty="Henüz rezervasyon yok.">{rows =>
      <ReservationTable rows={rows} api={api} session={session} busy={action.busy}
        transition={(id, operation) => void action.run(async () => {
          await api.transition(id, operation)
        }, operation === 'confirm' ? 'Rezervasyon onaylandı.' : 'Rezervasyon iptal edildi.')} />
    }</ListView>
  </>
}
