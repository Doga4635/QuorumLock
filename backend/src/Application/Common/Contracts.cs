using Domain.Entities;
using Domain.Enums;

namespace Application.Common;

public sealed record Actor(Guid UserId, UserRole Role);

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public interface IUseCaseSessionFactory
{
    Task<IUseCaseSession> OpenAsync(CancellationToken cancellationToken);
}

public interface IUseCaseSession : IAsyncDisposable
{
    Task<EventPool?> FindEventPoolAsync(Guid id, CancellationToken cancellationToken);
    Task<bool> HasReservationsAsync(Guid eventPoolId, CancellationToken cancellationToken);
    Task<Reservation?> FindReservationAsync(Guid id, CancellationToken cancellationToken);
    Task<Reservation?> FindByIdempotencyKeyAsync(string key, CancellationToken cancellationToken);
    void Add(EventPool pool);
    void Add(Reservation reservation);
    void Add(AuditLog log);
    void Add(WebhookDelivery delivery);
    void Remove(EventPool pool);

    // Atomically commits all state, audit, and outbox changes in this session.
    // Reports optimistic concurrency and unique-key violations as ConcurrentWriteException
    // and DuplicateWriteException respectively.
    Task CommitAsync(CancellationToken cancellationToken);
}

public interface IWebhookDispatcher
{
    // Stages delivery records in the same session; does not send HTTP requests.
    Task EnqueueAsync(IUseCaseSession session, string eventType, string payload,
        DateTimeOffset occurredAt, CancellationToken cancellationToken);
}
