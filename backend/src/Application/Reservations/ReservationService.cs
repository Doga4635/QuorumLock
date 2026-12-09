using Application.Common;
using Application.EventPools;
using Domain.Entities;
using Domain.Enums;
using Domain.Exceptions;
using FluentValidation;

namespace Application.Reservations;

public sealed class ReservationService(
    IUseCaseSessionFactory sessions, IClock clock, IWebhookDispatcher webhooks)
{
    public async Task<ReservationResponse> CreateAsync(
        CreateReservationRequest request, Actor actor, CancellationToken cancellationToken = default) =>
        (await CreateWithOutcomeAsync(request, actor, cancellationToken)).Reservation;

    public async Task<ReservationCreationResult> CreateWithOutcomeAsync(
        CreateReservationRequest request, Actor actor, CancellationToken cancellationToken = default)
    {
        RequireReservationWriter(actor);
        await new CreateReservationValidator().ValidateAndThrowAsync(request, cancellationToken);

        try
        {
            await using var session = await sessions.OpenAsync(cancellationToken);
            var existing = await session.FindByIdempotencyKeyAsync(request.IdempotencyKey, cancellationToken);
            if (existing is not null)
                return Replay(existing, actor);

            var pool = await FindPoolAsync(session, request.EventPoolId, cancellationToken);
            var before = EventPoolResponse.From(pool);
            var now = clock.UtcNow;
            var reservation = Reservation.Create(pool, request.Quantity, request.IdempotencyKey, actor.UserId, now);

            session.Add(reservation);
            RecordQuotaChange(session, actor, before, pool, now);
            var response = await RecordReservationChangeAsync(session, actor, "reservation.created", null, reservation, now, cancellationToken);
            await session.CommitAsync(cancellationToken);
            return new(response, IsReplay: false);
        }
        catch (Exception exception) when (exception is ConcurrentWriteException or DuplicateWriteException or DomainRuleException)
        {
            // A concurrent create can win either the row-version check or the unique-key check.
            // Query a fresh session so none of the losing write's entities can be returned.
            await using var lookup = await sessions.OpenAsync(cancellationToken);
            var winner = await lookup.FindByIdempotencyKeyAsync(request.IdempotencyKey, cancellationToken);
            if (winner is not null)
                return Replay(winner, actor);

            if (exception is DomainRuleException)
                throw new UseCaseConflictException(exception.Message, exception);

            throw;
        }
    }

    public Task<ReservationResponse> ConfirmAsync(
        ReservationActionRequest request, Actor actor, CancellationToken cancellationToken = default) =>
        ChangeStatusAsync(request, actor, ReservationStatus.Confirmed, cancellationToken);

    public Task<ReservationResponse> CancelAsync(
        ReservationActionRequest request, Actor actor, CancellationToken cancellationToken = default) =>
        ChangeStatusAsync(request, actor, ReservationStatus.Cancelled, cancellationToken);

    public async Task ExpireAsync(Guid reservationId, Guid eventPoolId, CancellationToken cancellationToken = default)
    {
        await using var session = await sessions.OpenAsync(cancellationToken);
        var pool = await FindPoolAsync(session, eventPoolId, cancellationToken);
        var reservation = await session.FindReservationAsync(reservationId, cancellationToken);
        var now = clock.UtcNow;
        if (reservation is null || reservation.Status != ReservationStatus.Pending || reservation.ExpiresAt > now)
            return;

        var poolBefore = EventPoolResponse.From(pool);
        var before = ReservationResponse.From(reservation);
        reservation.Expire(pool, now);
        RecordQuotaChange(session, null, poolBefore, pool, now);
        await RecordReservationChangeAsync(session, null, "reservation.expired", before, reservation, now, cancellationToken);
        await session.CommitAsync(cancellationToken);
    }

    private async Task<ReservationResponse> ChangeStatusAsync(
        ReservationActionRequest request, Actor actor, ReservationStatus status, CancellationToken cancellationToken)
    {
        RequireReservationWriter(actor);
        await new ReservationActionValidator().ValidateAndThrowAsync(request, cancellationToken);
        await using var session = await sessions.OpenAsync(cancellationToken);
        var reservation = await session.FindReservationAsync(request.ReservationId, cancellationToken)
            ?? throw new ResourceNotFoundException(nameof(Reservation), request.ReservationId);

        if (actor.Role == UserRole.Operator && reservation.CreatedByUserId != actor.UserId)
            throw new UnauthorizedAccessException("Operators can only confirm or cancel reservations they created.");

        var before = ReservationResponse.From(reservation);
        var now = clock.UtcNow;
        string eventType;
        try
        {
            if (status == ReservationStatus.Confirmed)
            {
                reservation.Confirm(now);
                eventType = "reservation.confirmed";
            }
            else
            {
                var pool = await FindPoolAsync(session, reservation.EventPoolId, cancellationToken);
                var poolBefore = EventPoolResponse.From(pool);
                reservation.Cancel(pool);
                RecordQuotaChange(session, actor, poolBefore, pool, now);
                eventType = "reservation.cancelled";
            }
        }
        catch (DomainRuleException exception)
        {
            throw new UseCaseConflictException(exception.Message, exception);
        }

        var response = await RecordReservationChangeAsync(session, actor, eventType, before, reservation, now, cancellationToken);
        await session.CommitAsync(cancellationToken);
        return response;
    }

    private static async Task<EventPool> FindPoolAsync(
        IUseCaseSession session, Guid id, CancellationToken cancellationToken) =>
        await session.FindEventPoolAsync(id, cancellationToken)
        ?? throw new ResourceNotFoundException(nameof(EventPool), id);

    private static ReservationCreationResult Replay(Reservation existing, Actor actor)
    {
        if (existing.CreatedByUserId != actor.UserId)
            throw new UseCaseConflictException("The idempotency key is already in use.");

        return new(ReservationResponse.From(existing), IsReplay: true);
    }

    private static void RecordQuotaChange(
        IUseCaseSession session, Actor? actor, EventPoolResponse before, EventPool pool, DateTimeOffset now)
    {
        session.Add(new AuditLog(actor?.UserId, actor?.Role, "eventPool.quotaChanged", nameof(EventPool), pool.Id,
            Snapshots.Serialize(before), Snapshots.Serialize(EventPoolResponse.From(pool)), now));
    }

    private async Task<ReservationResponse> RecordReservationChangeAsync(
        IUseCaseSession session, Actor? actor, string eventType, ReservationResponse? before,
        Reservation reservation, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var response = ReservationResponse.From(reservation);
        var after = Snapshots.Serialize(response);
        session.Add(new AuditLog(actor?.UserId, actor?.Role, eventType, nameof(Reservation), reservation.Id,
            before is null ? null : Snapshots.Serialize(before), after, now));
        await webhooks.EnqueueAsync(session, eventType, after, now, cancellationToken);
        return response;
    }

    private static void RequireReservationWriter(Actor actor)
    {
        if (actor.Role is not (UserRole.Operator or UserRole.Admin))
            throw new UnauthorizedAccessException("Only operators and administrators can change reservations.");
    }
}
