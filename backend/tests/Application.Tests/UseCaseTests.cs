using System.Text.Json;
using Application.Common;
using Application.EventPools;
using Application.Reservations;
using Domain.Entities;
using Domain.Enums;
using FluentValidation;
using Xunit;

namespace Application.Tests;

public sealed class UseCaseTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddHours(1);
    private readonly Actor _operator = new(Guid.NewGuid(), UserRole.Operator);
    private readonly Actor _admin = new(Guid.NewGuid(), UserRole.Admin);

    [Fact]
    public async Task CreateHoldsQuotaAndReplayDoesNotWriteAgainEvenAfterSalesEnd()
    {
        var pool = new EventPool("Event", 5, Now.AddMinutes(1));
        var store = new TestSession(pool);
        var clock = new TestClock();
        var service = new ReservationService(new TestFactory(store, store), clock, new TestDispatcher());
        var request = new CreateReservationRequest(pool.Id, 2, "request");

        var created = await service.CreateAsync(request, _operator);
        clock.UtcNow = pool.SalesEndsAt;
        // The key identifies the original reservation, even if a retried request
        // supplies a different pool or quantity.
        var replay = await service.CreateAsync(
            request with { EventPoolId = Guid.NewGuid(), Quantity = 10 }, _operator);

        Assert.Equal(created, replay);
        Assert.Equal(ReservationStatus.Pending, created.Status);
        Assert.Equal(_operator.UserId, created.CreatedByUserId);
        Assert.Equal(_operator.UserId, store.Reservation!.CreatedByUserId);
        Assert.Equal(Now.AddMinutes(5), created.ExpiresAt);
        Assert.Equal(3, pool.RemainingQuota);
        Assert.Equal(1, store.Commits);

        var quota = Assert.Single(store.Logs, log => log.EntityType == nameof(EventPool));
        Assert.Equal("5", Read(quota.BeforeState, "remainingQuota"));
        Assert.Equal("3", Read(quota.AfterState, "remainingQuota"));
        var reservation = Assert.Single(store.Logs, log => log.EntityType == nameof(Reservation));
        Assert.Null(reservation.BeforeState);
        Assert.Equal(_operator.UserId, reservation.ActorUserId);
        Assert.Equal(_operator.Role, reservation.ActorRole);
        Assert.Equal(Now, reservation.OccurredAt);
        var delivery = Assert.Single(store.Deliveries);
        Assert.Equal("reservation.created", delivery.EventType);
        Assert.Equal(reservation.AfterState, delivery.Payload);
        Assert.Equal(WebhookDeliveryStatus.Pending, delivery.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelRestoresQuotaAndAuditsPreviousStatus(bool confirm)
    {
        var pool = new EventPool("Event", 5, Now.AddHours(1));
        var store = new TestSession(pool);
        var service = new ReservationService(new TestFactory(store, store, store, store), new TestClock(), new TestDispatcher());
        var reservation = await service.CreateAsync(new(pool.Id, 2, "request"), _operator);
        var request = new ReservationActionRequest(reservation.Id);

        if (confirm)
        {
            var confirmed = await service.ConfirmAsync(request, _operator);
            Assert.Equal(ReservationStatus.Confirmed, confirmed.Status);
            Assert.Equal(3, pool.RemainingQuota);
            var confirmation = Assert.Single(store.Logs, log => log.Action == "reservation.confirmed");
            Assert.Equal("Pending", Read(confirmation.BeforeState, "status"));
            Assert.Equal("Confirmed", Read(confirmation.AfterState, "status"));
            Assert.Equal(confirmation.AfterState,
                Assert.Single(store.Deliveries, delivery => delivery.EventType == confirmation.Action).Payload);
        }

        var cancelled = await service.CancelAsync(request, _operator);
        await Assert.ThrowsAsync<UseCaseConflictException>(() => service.CancelAsync(request, _operator));

        Assert.Equal(ReservationStatus.Cancelled, cancelled.Status);
        Assert.Equal(5, pool.RemainingQuota);
        var log = Assert.Single(store.Logs, entry => entry.Action == "reservation.cancelled");
        Assert.Equal(confirm ? "Confirmed" : "Pending", Read(log.BeforeState, "status"));
        Assert.Equal("Cancelled", Read(log.AfterState, "status"));
        Assert.Equal(log.AfterState, Assert.Single(store.Deliveries, delivery => delivery.EventType == log.Action).Payload);
        var quotaRestoration = Assert.Single(store.Logs, entry =>
            entry.Action == "eventPool.quotaChanged" && Read(entry.AfterState, "remainingQuota") == "5");
        Assert.Equal("3", Read(quotaRestoration.BeforeState, "remainingQuota"));
        Assert.Equal(confirm ? 3 : 2, store.Commits);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClosedSalesOrInsufficientQuotaDoesNotWrite(bool salesClosed)
    {
        var pool = new EventPool("Event", 1, salesClosed ? Now : Now.AddHours(1));
        var store = new TestSession(pool);
        var service = new ReservationService(new TestFactory(store, store), new TestClock(), new TestDispatcher());

        var exception = await Assert.ThrowsAsync<UseCaseConflictException>(() =>
            service.CreateAsync(new(pool.Id, salesClosed ? 1 : 2, "request"), _operator));

        Assert.Contains(salesClosed ? "ended" : "quota", exception.Message);
        Assert.Equal(1, pool.RemainingQuota);
        Assert.Equal(0, store.Commits);
        Assert.Empty(store.Logs);
        Assert.Empty(store.Deliveries);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherOperatorCannotConfirmOrCancel(bool confirm)
    {
        var pool = new EventPool("Event", 5, Now.AddHours(1));
        var store = new TestSession(pool);
        var service = new ReservationService(new TestFactory(store, store), new TestClock(), new TestDispatcher());
        var created = await service.CreateAsync(new(pool.Id, 2, "request"), _operator);
        var otherOperator = new Actor(Guid.NewGuid(), UserRole.Operator);

        var request = new ReservationActionRequest(created.Id);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => confirm
            ? service.ConfirmAsync(request, otherOperator)
            : service.CancelAsync(request, otherOperator));

        Assert.Equal(ReservationStatus.Pending, store.Reservation!.Status);
        Assert.Equal(3, pool.RemainingQuota);
        Assert.Equal(1, store.Commits);
        Assert.Equal(2, store.Logs.Count);
        Assert.Equal("reservation.created", Assert.Single(store.Deliveries).EventType);
    }

    [Theory]
    [InlineData(true, ReservationStatus.Confirmed, "reservation.confirmed", 3)]
    [InlineData(false, ReservationStatus.Cancelled, "reservation.cancelled", 5)]
    public async Task AdminCanConfirmOrCancelAnotherUsersReservation(
        bool confirm, ReservationStatus expectedStatus, string expectedAction, int expectedQuota)
    {
        var pool = new EventPool("Event", 5, Now.AddHours(1));
        var store = new TestSession(pool);
        var service = new ReservationService(new TestFactory(store, store), new TestClock(), new TestDispatcher());
        var created = await service.CreateAsync(new(pool.Id, 2, "request"), _operator);

        var request = new ReservationActionRequest(created.Id);
        var updated = confirm ? await service.ConfirmAsync(request, _admin) : await service.CancelAsync(request, _admin);

        Assert.Equal(expectedStatus, updated.Status);
        Assert.Equal(_operator.UserId, updated.CreatedByUserId);
        Assert.Equal(_admin.UserId, Assert.Single(store.Logs, log => log.Action == expectedAction).ActorUserId);
        Assert.Equal(expectedQuota, pool.RemainingQuota);
        Assert.Equal(2, store.Commits);
    }

    [Fact]
    public async Task CannotConfirmAtExpiry()
    {
        var pool = new EventPool("Event", 1, Now.AddHours(1));
        var store = new TestSession(pool);
        var clock = new TestClock();
        var service = new ReservationService(new TestFactory(store, store), clock, new TestDispatcher());
        var created = await service.CreateAsync(new(pool.Id, 1, "request"), _operator);
        clock.UtcNow = created.ExpiresAt;

        await Assert.ThrowsAsync<UseCaseConflictException>(() => service.ConfirmAsync(new(created.Id), _operator));

        Assert.Equal(ReservationStatus.Pending, store.Reservation!.Status);
        Assert.Equal(1, store.Commits);
        Assert.Single(store.Deliveries);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RacingCreateUsesCommittedWinnerOrPropagatesConflict(bool winnerExists, bool duplicateKey)
    {
        var pool = new EventPool("Event", 5, Now.AddHours(1));
        var cause = new InvalidOperationException("Simulated persistence error.");
        UseCaseConflictException conflict = duplicateKey
            ? new DuplicateWriteException(cause)
            : new ConcurrentWriteException(cause);
        var losingSession = new TestSession(pool) { CommitFailure = conflict };
        var lookup = new TestSession();
        if (winnerExists)
        {
            var winningPool = new EventPool("Other", 5, Now.AddHours(1));
            lookup.Add(Reservation.Create(winningPool, 2, "request", _operator.UserId, Now));
        }

        var service = new ReservationService(new TestFactory(losingSession, lookup), new TestClock(), new TestDispatcher());
        var request = new CreateReservationRequest(pool.Id, 2, "request");

        if (winnerExists)
            Assert.Equal(lookup.Reservation!.Id, (await service.CreateAsync(request, _operator)).Id);
        else
            Assert.Same(conflict, await Assert.ThrowsAnyAsync<UseCaseConflictException>(() => service.CreateAsync(request, _operator)));

        Assert.True(losingSession.Disposed);
        Assert.Equal(0, losingSession.Commits);
    }

    [Fact]
    public async Task RacingReplayReturnsWinnerWhenNoQuotaRemains()
    {
        var pool = new EventPool("Event", 1, Now.AddHours(1));
        var winner = Reservation.Create(pool, 1, "request", _operator.UserId, Now);
        // The first key lookup missed the winner, but the pool read saw its quota hold.
        var firstSession = new TestSession(pool);
        var secondSession = new TestSession(pool);
        secondSession.Add(winner);
        var service = new ReservationService(
            new TestFactory(firstSession, secondSession), new TestClock(), new TestDispatcher());

        var replay = await service.CreateAsync(new(pool.Id, 1, "request"), _operator);

        Assert.Equal(winner.Id, replay.Id);
        Assert.Equal(0, pool.RemainingQuota);
        Assert.True(firstSession.Disposed);
        Assert.Equal(0, firstSession.Commits);
        Assert.Equal(0, secondSession.Commits);
        Assert.Empty(firstSession.Logs);
        Assert.Empty(firstSession.Deliveries);
    }

    [Fact]
    public async Task AnotherActorsIdempotencyKeyIsRejectedWithoutRetryingOrWriting()
    {
        var pool = new EventPool("Event", 5, Now.AddHours(1));
        var store = new TestSession(pool);
        store.Add(Reservation.Create(pool, 2, "request", _admin.UserId, Now));
        var service = new ReservationService(new TestFactory(store), new TestClock(), new TestDispatcher());

        await Assert.ThrowsAsync<UseCaseConflictException>(() =>
            service.CreateAsync(new(pool.Id, 2, "request"), _operator));

        Assert.Equal(3, pool.RemainingQuota);
        Assert.Equal(0, store.Commits);
        Assert.Empty(store.Logs);
        Assert.Empty(store.Deliveries);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReservationStatusChangePropagatesConcurrentWriteConflict(bool confirm)
    {
        var pool = new EventPool("Event", 5, Now.AddHours(1));
        var reservation = Reservation.Create(pool, 2, "request", _operator.UserId, Now);
        var conflict = new ConcurrentWriteException(new InvalidOperationException("Stale reservation."));
        var store = new TestSession(pool) { CommitFailure = conflict };
        store.Add(reservation);
        var service = new ReservationService(new TestFactory(store), new TestClock(), new TestDispatcher());
        var request = new ReservationActionRequest(reservation.Id);

        var failure = await Assert.ThrowsAsync<ConcurrentWriteException>(() => confirm
            ? service.ConfirmAsync(request, _operator)
            : service.CancelAsync(request, _operator));

        Assert.Same(conflict, failure);
        Assert.Equal(0, store.Commits);
        Assert.True(store.Disposed);
    }

    [Fact]
    public async Task PoolUpdatePropagatesConcurrentWriteConflict()
    {
        var pool = new EventPool("Event", 5, Now.AddHours(1));
        var conflict = new ConcurrentWriteException(new InvalidOperationException("Stale pool."));
        var store = new TestSession(pool) { CommitFailure = conflict };
        var service = new EventPoolService(new TestFactory(store), new TestClock());

        Assert.Same(conflict, await Assert.ThrowsAsync<ConcurrentWriteException>(() =>
            service.UpdateAsync(new(pool.Id, "Renamed", 4, pool.SalesEndsAt), _admin)));
        Assert.Equal(0, store.Commits);
        Assert.True(store.Disposed);
    }

    [Fact]
    public async Task UnauthorizedWritesAreRejectedBeforeOpeningPersistence()
    {
        var sessions = new TestFactory();
        var clock = new TestClock();
        var reservations = new ReservationService(sessions, clock, new TestDispatcher());
        var events = new EventPoolService(sessions, clock);
        var viewer = new Actor(Guid.NewGuid(), UserRole.Viewer);
        var id = Guid.NewGuid();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            reservations.CreateAsync(new(id, 1, "request"), viewer));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reservations.ConfirmAsync(new(id), viewer));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reservations.CancelAsync(new(id), viewer));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => events.UpdateAsync(new(id, "Event", 1, Now), viewer));
    }

    [Theory]
    [InlineData(UserRole.Operator)]
    [InlineData(UserRole.Viewer)]
    public async Task CreatingPoolRequiresAdminBeforeOpeningPersistence(UserRole role)
    {
        var service = new EventPoolService(new TestFactory(), new TestClock());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.CreateAsync(new("Event", 1, Now.AddHours(1)), new Actor(Guid.NewGuid(), role)));
    }

    [Theory]
    [InlineData(UserRole.Operator)]
    [InlineData(UserRole.Viewer)]
    public async Task DeletingPoolRequiresAdminBeforeOpeningPersistence(UserRole role)
    {
        var service = new EventPoolService(new TestFactory(), new TestClock());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.DeleteAsync(Guid.NewGuid(), new Actor(Guid.NewGuid(), role)));
    }

    [Fact]
    public async Task DeletingMissingPoolDoesNotWrite()
    {
        var store = new TestSession();
        var service = new EventPoolService(new TestFactory(store), new TestClock());

        await Assert.ThrowsAsync<ResourceNotFoundException>(() => service.DeleteAsync(Guid.NewGuid(), _admin));

        Assert.Equal(0, store.Commits);
        Assert.Empty(store.Logs);
    }

    [Theory]
    [InlineData(ReservationStatus.Pending)]
    [InlineData(ReservationStatus.Confirmed)]
    [InlineData(ReservationStatus.Cancelled)]
    [InlineData(ReservationStatus.Expired)]
    public async Task DeletingPoolWithAnyLinkedReservationDoesNotWrite(ReservationStatus status)
    {
        var pool = new EventPool("Event", 5, Now.AddHours(1));
        var reservation = Reservation.Create(pool, 1, "existing", _operator.UserId, Now);
        switch (status)
        {
            case ReservationStatus.Confirmed:
                reservation.Confirm(Now);
                break;
            case ReservationStatus.Cancelled:
                reservation.Cancel(pool);
                break;
            case ReservationStatus.Expired:
                reservation.Expire(pool, reservation.ExpiresAt);
                break;
        }
        var store = new TestSession(pool);
        store.Add(reservation);
        var service = new EventPoolService(new TestFactory(store), new TestClock());

        var failure = await Assert.ThrowsAsync<EventPoolHasReservationsException>(() => service.DeleteAsync(pool.Id, _admin));

        Assert.Contains("linked reservations", failure.Message);
        Assert.Same(pool, store.Pool);
        Assert.Equal(status, store.Reservation!.Status);
        Assert.Equal(0, store.Commits);
        Assert.Empty(store.Logs);
    }

    [Fact]
    public async Task DeletingUnreservedPoolCommitsRemovalAndBeforeSnapshotTogether()
    {
        var pool = new EventPool("Event", 5, Now.AddHours(1));
        var store = new TestSession(pool);
        var otherPool = new EventPool("Other", 2, Now.AddHours(1));
        store.Add(Reservation.Create(otherPool, 1, "other-event", _operator.UserId, Now));
        var service = new EventPoolService(new TestFactory(store), new TestClock());

        await service.DeleteAsync(pool.Id, _admin);

        Assert.Null(store.Pool);
        Assert.Equal(otherPool.Id, store.Reservation!.EventPoolId);
        Assert.Equal(1, store.Commits);
        var audit = Assert.Single(store.Logs);
        Assert.Equal("eventPool.deleted", audit.Action);
        Assert.Equal(nameof(EventPool), audit.EntityType);
        Assert.Equal(pool.Id, audit.EntityId);
        Assert.Equal(_admin.UserId, audit.ActorUserId);
        Assert.Equal(UserRole.Admin, audit.ActorRole);
        Assert.Equal(Now, audit.OccurredAt);
        var before = new EventPoolResponse(pool.Id, pool.Name, pool.TotalCapacity, pool.RemainingQuota, pool.SalesEndsAt);
        Assert.Equal(before, JsonSerializer.Deserialize<EventPoolResponse>(audit.BeforeState!,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Null(audit.AfterState);
    }

    [Fact]
    public async Task CreatingPoolCommitsFullQuotaAndAuditTogether()
    {
        var store = new TestSession();
        var service = new EventPoolService(new TestFactory(store), new TestClock());
        var request = new CreateEventPoolRequest(new string('x', 200), 7, Now.AddTicks(1));

        var created = await service.CreateAsync(request, _admin);

        Assert.Equal(new EventPoolResponse(store.Pool!.Id, request.Name, 7, 7, request.SalesEndsAt), created);
        Assert.Equal(7, store.Pool.RemainingQuota);
        Assert.Equal(1, store.Commits);
        var audit = Assert.Single(store.Logs);
        Assert.Equal(_admin.UserId, audit.ActorUserId);
        Assert.Equal(UserRole.Admin, audit.ActorRole);
        Assert.Equal("eventPool.created", audit.Action);
        Assert.Equal(nameof(EventPool), audit.EntityType);
        Assert.Equal(created.Id, audit.EntityId);
        Assert.Equal(Now, audit.OccurredAt);
        Assert.Null(audit.BeforeState);
        Assert.Equal(created, JsonSerializer.Deserialize<EventPoolResponse>(audit.AfterState!,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Theory]
    [InlineData(0, 7, 1, nameof(CreateEventPoolRequest.Name))]
    [InlineData(201, 7, 1, nameof(CreateEventPoolRequest.Name))]
    [InlineData(5, 0, 1, nameof(CreateEventPoolRequest.TotalCapacity))]
    [InlineData(5, -1, 1, nameof(CreateEventPoolRequest.TotalCapacity))]
    [InlineData(5, 7, 0, nameof(CreateEventPoolRequest.SalesEndsAt))]
    [InlineData(5, 7, -1, nameof(CreateEventPoolRequest.SalesEndsAt))]
    public async Task InvalidPoolCreationIsRejectedBeforeOpeningPersistence(
        int nameLength, int capacity, int endOffsetMinutes, string property)
    {
        var service = new EventPoolService(new TestFactory(), new TestClock());
        var request = new CreateEventPoolRequest(new string('x', nameLength), capacity, Now.AddMinutes(endOffsetMinutes));

        var exception = await Assert.ThrowsAsync<ValidationException>(() => service.CreateAsync(request, _admin));

        Assert.Equal(property, Assert.Single(exception.Errors).PropertyName);
    }

    [Fact]
    public async Task EventPoolUpdatePreservesHeldQuotaAndRejectsBelowHeldCapacity()
    {
        var store = new TestSession();
        var service = new EventPoolService(new TestFactory(store, store, store, store), new TestClock());
        var end = Now.AddHours(1);
        var created = await service.CreateAsync(new("Event", 5, end), _admin);
        Reservation.Create(store.Pool!, 3, "existing", _operator.UserId, Now);

        var updated = await service.UpdateAsync(new(created.Id, "Renamed", 4, end), _admin);
        await Assert.ThrowsAsync<UseCaseConflictException>(() =>
            service.UpdateAsync(new(created.Id, "Renamed", 2, end), _admin));

        Assert.Equal(1, updated.RemainingQuota);
        Assert.Equal(updated, await service.GetAsync(new(created.Id)));
        Assert.Equal(2, store.Commits);
        var change = Assert.Single(store.Logs, log => log.Action == "eventPool.updated");
        Assert.Equal("2", Read(change.BeforeState, "remainingQuota"));
        Assert.Equal("1", Read(change.AfterState, "remainingQuota"));
    }

    [Fact]
    public async Task UpdatingPoolWithoutChangesDoesNotWriteAnotherAuditLog()
    {
        var store = new TestSession();
        var service = new EventPoolService(new TestFactory(store, store), new TestClock());
        var created = await service.CreateAsync(new("Event", 5, Now.AddHours(1)), _admin);

        var unchanged = await service.UpdateAsync(
            new(created.Id, created.Name, created.TotalCapacity, created.SalesEndsAt), _admin);

        Assert.Equal(created, unchanged);
        Assert.Equal(1, store.Commits);
        var creation = Assert.Single(store.Logs);
        Assert.Equal("eventPool.created", creation.Action);
        Assert.Null(creation.BeforeState);
        Assert.Equal("5", Read(creation.AfterState, "remainingQuota"));
    }

    [Fact]
    public async Task CreatingReservationForMissingPoolDoesNotWrite()
    {
        var store = new TestSession();
        var service = new ReservationService(new TestFactory(store), new TestClock(), new TestDispatcher());

        await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            service.CreateAsync(new(Guid.NewGuid(), 1, "request"), _operator));

        Assert.Null(store.Reservation);
        Assert.Empty(store.Logs);
        Assert.Empty(store.Deliveries);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task InvalidRequestsAreRejectedBeforeOpeningPersistence()
    {
        var sessions = new TestFactory();
        var clock = new TestClock();
        var reservations = new ReservationService(sessions, clock, new TestDispatcher());
        var events = new EventPoolService(sessions, clock);

        await Assert.ThrowsAsync<ValidationException>(() =>
            reservations.CreateAsync(new(Guid.Empty, 0, new string('x', 257)), _operator));
        await Assert.ThrowsAsync<ValidationException>(() => reservations.ConfirmAsync(new(Guid.Empty), _operator));
        await Assert.ThrowsAsync<ValidationException>(() => events.CreateAsync(new(" ", -1, default), _admin));
        await Assert.ThrowsAsync<ValidationException>(() => events.UpdateAsync(new(Guid.Empty, "Event", 1, Now), _admin));
    }

    private static string Read(string? json, string property)
    {
        using var document = JsonDocument.Parse(json!);
        return document.RootElement.GetProperty(property).ToString();
    }

    private sealed class TestClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = Now;
    }

    private sealed class TestFactory(params TestSession[] sessions) : IUseCaseSessionFactory
    {
        private readonly Queue<TestSession> _sessions = new(sessions);

        public Task<IUseCaseSession> OpenAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IUseCaseSession>(_sessions.Dequeue());
    }

    private sealed class TestDispatcher : IWebhookDispatcher
    {
        public Task EnqueueAsync(IUseCaseSession session, string eventType, string payload,
            DateTimeOffset occurredAt, CancellationToken cancellationToken)
        {
            session.Add(new WebhookDelivery(eventType, "https://example.test", payload, occurredAt));
            return Task.CompletedTask;
        }
    }

    private sealed class TestSession(EventPool? pool = null) : IUseCaseSession
    {
        public EventPool? Pool { get; private set; } = pool;
        public Reservation? Reservation { get; private set; }
        public List<AuditLog> Logs { get; } = [];
        public List<WebhookDelivery> Deliveries { get; } = [];
        public Exception? CommitFailure { get; init; }
        public int Commits { get; private set; }
        public bool Disposed { get; private set; }

        public Task<EventPool?> FindEventPoolAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Pool?.Id == id ? Pool : null);

        public Task<bool> HasReservationsAsync(Guid eventPoolId, CancellationToken cancellationToken) =>
            Task.FromResult(Reservation?.EventPoolId == eventPoolId);

        public Task<Reservation?> FindReservationAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Reservation?.Id == id ? Reservation : null);

        public Task<Reservation?> FindByIdempotencyKeyAsync(string key, CancellationToken cancellationToken) =>
            Task.FromResult(Reservation?.IdempotencyKey == key ? Reservation : null);

        public void Add(EventPool eventPool) => Pool = eventPool;
        public void Add(Reservation reservation) => Reservation = reservation;
        public void Add(AuditLog log) => Logs.Add(log);
        public void Add(WebhookDelivery delivery) => Deliveries.Add(delivery);
        public void Remove(EventPool eventPool)
        {
            Assert.Same(Pool, eventPool);
            Pool = null;
        }

        public Task CommitAsync(CancellationToken cancellationToken)
        {
            if (CommitFailure is not null)
                return Task.FromException(CommitFailure);

            Commits++;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
