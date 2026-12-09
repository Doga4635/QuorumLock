using Domain.Enums;
using Domain.Exceptions;

namespace Domain.Entities;

public sealed class Reservation
{
    private static readonly TimeSpan HoldDuration = TimeSpan.FromMinutes(5);

    private Reservation() { }

    public Guid Id { get; private set; }
    public Guid EventPoolId { get; private set; }
    public int Quantity { get; private set; }
    public ReservationStatus Status { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public string IdempotencyKey { get; private set; } = null!;
    public Guid CreatedByUserId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static Reservation Create(
        EventPool eventPool, int quantity, string idempotencyKey, Guid createdByUserId, DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);

        var reservation = new Reservation
        {
            Id = Guid.NewGuid(),
            EventPoolId = eventPool.Id,
            Quantity = quantity,
            Status = ReservationStatus.Pending,
            ExpiresAt = now.Add(HoldDuration),
            IdempotencyKey = idempotencyKey,
            CreatedByUserId = createdByUserId,
            CreatedAt = now
        };

        eventPool.HoldQuota(quantity, now);
        return reservation;
    }

    public void Confirm(DateTimeOffset now)
    {
        if (Status != ReservationStatus.Pending || now >= ExpiresAt)
            throw new DomainRuleException("Only a pending reservation can be confirmed before it expires.");

        Status = ReservationStatus.Confirmed;
    }

    public void Cancel(EventPool eventPool)
    {
        if (Status is not (ReservationStatus.Pending or ReservationStatus.Confirmed))
            throw new DomainRuleException("Only a pending or confirmed reservation can be cancelled.");

        ReleaseQuota(eventPool);
        Status = ReservationStatus.Cancelled;
    }

    public void Expire(EventPool eventPool, DateTimeOffset now)
    {
        if (Status != ReservationStatus.Pending || now < ExpiresAt)
            throw new DomainRuleException("Only a pending reservation can be expired once its hold ends.");

        ReleaseQuota(eventPool);
        Status = ReservationStatus.Expired;
    }

    private void ReleaseQuota(EventPool eventPool)
    {
        if (eventPool.Id != EventPoolId)
            throw new DomainRuleException("The reservation belongs to a different event pool.");

        eventPool.RestoreQuota(Quantity);
    }
}
