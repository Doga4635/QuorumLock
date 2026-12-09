using Application.Common;
using Domain.Entities;
using Domain.Enums;
using Domain.Exceptions;
using FluentValidation;

namespace Application.EventPools;

public sealed class EventPoolService(IUseCaseSessionFactory sessions, IClock clock)
{
    public async Task<EventPoolResponse> GetAsync(GetEventPoolRequest request, CancellationToken cancellationToken = default)
    {
        await new GetEventPoolValidator().ValidateAndThrowAsync(request, cancellationToken);
        await using var session = await sessions.OpenAsync(cancellationToken);
        var pool = await session.FindEventPoolAsync(request.Id, cancellationToken)
            ?? throw new ResourceNotFoundException(nameof(EventPool), request.Id);
        return EventPoolResponse.From(pool);
    }

    public async Task<EventPoolResponse> CreateAsync(
        CreateEventPoolRequest request, Actor actor, CancellationToken cancellationToken = default)
    {
        RequireAdmin(actor);
        var now = clock.UtcNow;
        await new CreateEventPoolValidator(now).ValidateAndThrowAsync(request, cancellationToken);
        await using var session = await sessions.OpenAsync(cancellationToken);
        var pool = new EventPool(request.Name, request.TotalCapacity, request.SalesEndsAt);
        var after = EventPoolResponse.From(pool);

        session.Add(pool);
        session.Add(new AuditLog(actor.UserId, actor.Role, "eventPool.created", nameof(EventPool),
            pool.Id, null, Snapshots.Serialize(after), now));
        await session.CommitAsync(cancellationToken);
        return after;
    }

    public async Task<EventPoolResponse> UpdateAsync(
        UpdateEventPoolRequest request, Actor actor, CancellationToken cancellationToken = default)
    {
        RequireAdmin(actor);
        await new UpdateEventPoolValidator().ValidateAndThrowAsync(request, cancellationToken);
        await using var session = await sessions.OpenAsync(cancellationToken);
        var pool = await session.FindEventPoolAsync(request.Id, cancellationToken)
            ?? throw new ResourceNotFoundException(nameof(EventPool), request.Id);

        var before = EventPoolResponse.From(pool);
        try
        {
            pool.Update(request.Name, request.TotalCapacity, request.SalesEndsAt);
        }
        catch (DomainRuleException exception)
        {
            throw new UseCaseConflictException(exception.Message, exception);
        }

        var after = EventPoolResponse.From(pool);
        if (before == after)
            return after;

        session.Add(new AuditLog(actor.UserId, actor.Role, "eventPool.updated", nameof(EventPool),
            pool.Id, Snapshots.Serialize(before), Snapshots.Serialize(after), clock.UtcNow));
        await session.CommitAsync(cancellationToken);
        return after;
    }

    public async Task DeleteAsync(Guid id, Actor actor, CancellationToken cancellationToken = default)
    {
        RequireAdmin(actor);
        await using var session = await sessions.OpenAsync(cancellationToken);
        var pool = await session.FindEventPoolAsync(id, cancellationToken)
            ?? throw new ResourceNotFoundException(nameof(EventPool), id);
        if (await session.HasReservationsAsync(id, cancellationToken))
            throw new EventPoolHasReservationsException();

        var before = EventPoolResponse.From(pool);
        session.Remove(pool);
        session.Add(new AuditLog(actor.UserId, actor.Role, "eventPool.deleted", nameof(EventPool),
            id, Snapshots.Serialize(before), null, clock.UtcNow));
        try
        {
            await session.CommitAsync(cancellationToken);
        }
        catch (ConcurrentWriteException exception)
        {
            // A reservation created after the check also changes the pool's row version.
            if (await session.HasReservationsAsync(id, cancellationToken))
                throw new EventPoolHasReservationsException(exception);

            throw;
        }
    }

    private static void RequireAdmin(Actor actor)
    {
        if (actor.Role != UserRole.Admin)
            throw new UnauthorizedAccessException("Only administrators can manage event pools.");
    }
}
