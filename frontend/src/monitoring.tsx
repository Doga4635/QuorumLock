import type { createApi } from './api'
import { date, ErrorCard, ListView, PageHeader, Snapshot, Status, useAction, usePage } from './ui'

export function AuditLogs({ api }: { api: ReturnType<typeof createApi> }) {
  const data = usePage(api.auditLogs)
  return <>
    <PageHeader title="Denetim kayıtları" description="Değişikliklerin önceki ve sonraki durumunu karşılaştırın."
      refresh={data.refresh} disabled={data.loading} />
    <ListView data={data} empty="Henüz denetim kaydı yok.">{rows => <div className="panel records">
      {rows.map(row => <details key={row.id}>
        <summary><strong>{row.action}</strong><span>{row.entityType}</span><span>{row.actorRole ?? 'Sistem'}</span>
          <time dateTime={row.occurredAt}>{date(row.occurredAt)}</time></summary>
        <div className="record-body">
          <p className="muted break-all">Kayıt: {row.entityId}{row.actorUserId && ` · Kullanıcı: ${row.actorUserId}`}</p>
          <div className="snapshot-grid">
            <section><h3>Önce · BeforeState</h3><Snapshot value={row.beforeState} /></section>
            <section><h3>Sonra · AfterState</h3><Snapshot value={row.afterState} /></section>
          </div>
        </div>
      </details>)}
    </div>}</ListView>
  </>
}

export function Webhooks({ api }: { api: ReturnType<typeof createApi> }) {
  const data = usePage(api.webhooks)
  const action = useAction(data.refresh)
  return <>
    <PageHeader title="Webhook teslimatları" description="Gönderim durumlarını ve teslimat denemelerini izleyin."
      refresh={data.refresh} disabled={data.loading || action.busy} />
    <ErrorCard error={action.error} />
    {action.message && <p className="notice success" role="status">{action.message}</p>}
    <ListView data={data} empty="Henüz webhook teslimatı yok.">{rows => <div className="panel table-wrap"><table>
      <thead><tr><th>Olay / Hedef</th><th>Durum</th><th>Deneme</th><th>Son yanıt</th><th>İşlem</th></tr></thead>
      <tbody>{rows.map(row => <tr key={row.id}>
        <td><strong>{row.eventType}</strong><span className="record-id">{row.targetUrl}</span>
          <details><summary>Gönderim ayrıntıları</summary>
            <p className="muted">Oluşturulma: {date(row.createdAt)}</p>
            <Snapshot value={row.payload} />
          </details>
        </td>
        <td><Status value={row.status} /></td><td>{row.attemptCount}</td>
        <td>{row.lastStatusCode ? `HTTP ${row.lastStatusCode}` : '—'}
          <div className="muted">{date(row.lastAttemptAt)}</div>
          {row.lastError && <div className="max-w-xs break-all">{row.lastError}</div>}
        </td>
        <td>{row.status === 'Failed' && <button disabled={action.busy} onClick={() =>
          void action.run(() => api.retry(row.id), 'Yeniden deneme kuyruğa alındı.')}>Yeniden dene</button>}</td>
      </tr>)}</tbody>
    </table></div>}</ListView>
  </>
}
