using System.Linq.Expressions;
using Application.Common;
using Application.EventPools;
using Application.Reservations;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Persistence;

internal sealed class ApiQueries(AppDbContext db) : IApiQueries
{
    public async Task<IReadOnlyList<EventPoolResponse>> ListEventPoolsAsync(int offset, int limit, CancellationToken ct) =>
        await db.EventPools.AsNoTracking().OrderBy(x => x.Name).ThenBy(x => x.Id).Skip(offset).Take(limit)
            .Select(x => new EventPoolResponse(x.Id, x.Name, x.TotalCapacity, x.RemainingQuota, x.SalesEndsAt))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ReservationResponse>> ListReservationsAsync(int offset, int limit, CancellationToken ct) =>
        await db.Reservations.AsNoTracking().OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id)
            .Skip(offset).Take(limit).Select(ReservationProjection).ToListAsync(ct);

    public async Task<ReservationResponse> GetReservationAsync(Guid id, CancellationToken ct) =>
        await db.Reservations.AsNoTracking().Where(x => x.Id == id).Select(ReservationProjection).SingleOrDefaultAsync(ct)
        ?? throw new ResourceNotFoundException(nameof(Reservation), id);

    public async Task<IReadOnlyList<AuditLogResponse>> ListAuditLogsAsync(int offset, int limit, CancellationToken ct) =>
        await db.AuditLogs.AsNoTracking().OrderByDescending(x => x.OccurredAt).ThenBy(x => x.Id).Skip(offset).Take(limit)
            .Select(x => new AuditLogResponse(x.Id, x.ActorUserId, x.ActorRole, x.Action, x.EntityType,
                x.EntityId, x.BeforeState, x.AfterState, x.OccurredAt)).ToListAsync(ct);

    public async Task<IReadOnlyList<WebhookDeliveryResponse>> ListWebhooksAsync(int offset, int limit, CancellationToken ct) =>
        await db.WebhookDeliveries.AsNoTracking().OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id)
            .Skip(offset).Take(limit).Select(WebhookProjection).ToListAsync(ct);

    public async Task<WebhookDeliveryResponse> GetWebhookAsync(Guid id, CancellationToken ct) =>
        await db.WebhookDeliveries.AsNoTracking().Where(x => x.Id == id).Select(WebhookProjection).SingleOrDefaultAsync(ct)
        ?? throw new ResourceNotFoundException(nameof(WebhookDelivery), id);

    private static readonly Expression<Func<Reservation, ReservationResponse>> ReservationProjection =
        x => new(x.Id, x.EventPoolId, x.Quantity, x.Status, x.ExpiresAt, x.CreatedByUserId, x.CreatedAt);

    private static readonly Expression<Func<WebhookDelivery, WebhookDeliveryResponse>> WebhookProjection =
        x => new(x.Id, x.EventType, x.TargetUrl, x.Payload, x.Status, x.AttemptCount, x.LastStatusCode,
            x.LastError, x.CreatedAt, x.LastAttemptAt);
}
