using System.ComponentModel.DataAnnotations;
using Domain.Exceptions;

namespace Domain.Entities;

public sealed class EventPool
{
    public EventPool(string name, int totalCapacity, DateTimeOffset salesEndsAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegative(totalCapacity);

        Id = Guid.NewGuid();
        Name = name;
        TotalCapacity = totalCapacity;
        RemainingQuota = totalCapacity;
        SalesEndsAt = salesEndsAt;
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; }
    public int TotalCapacity { get; private set; }
    public int RemainingQuota { get; private set; }
    public DateTimeOffset SalesEndsAt { get; private set; }

    [Timestamp]
    public byte[] RowVersion { get; private set; } = [];

    public void Update(string name, int totalCapacity, DateTimeOffset salesEndsAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegative(totalCapacity);

        var reservedQuota = TotalCapacity - RemainingQuota;
        if (totalCapacity < reservedQuota)
            throw new DomainRuleException("Capacity cannot be reduced below the reserved quota.");

        Name = name;
        TotalCapacity = totalCapacity;
        RemainingQuota = totalCapacity - reservedQuota;
        SalesEndsAt = salesEndsAt;
    }

    internal void HoldQuota(int quantity, DateTimeOffset now)
    {
        if (now >= SalesEndsAt)
            throw new DomainRuleException("Sales for this event pool have ended.");

        if (quantity > RemainingQuota)
            throw new DomainRuleException("The event pool does not have enough remaining quota.");

        RemainingQuota -= quantity;
    }

    internal void RestoreQuota(int quantity)
    {
        if (quantity > TotalCapacity - RemainingQuota)
            throw new DomainRuleException("Restoring quota would exceed the event pool capacity.");

        RemainingQuota += quantity;
    }
}
