import type { createApi } from './api'
import { date, ListView, PageHeader, Snapshot, usePage } from './ui'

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

