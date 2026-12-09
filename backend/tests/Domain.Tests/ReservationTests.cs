using Domain.Entities;
using Domain.Enums;
using Domain.Exceptions;
using Xunit;

namespace Domain.Tests;

public sealed class ReservationTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationRestoresQuotaOnlyOnce(bool confirmFirst)
    {
        var pool = new EventPool("Event", 5, Now.AddHours(1));
        var reservation = Reservation.Create(pool, 2, "request", Guid.NewGuid(), Now);

        if (confirmFirst)
            reservation.Confirm(Now);

        Assert.Equal(3, pool.RemainingQuota);

        reservation.Cancel(pool);
        Assert.Throws<DomainRuleException>(() => reservation.Cancel(pool));

        Assert.Equal(ReservationStatus.Cancelled, reservation.Status);
        Assert.Equal(5, pool.RemainingQuota);
    }

    [Fact]
    public void AtExpiryConfirmationFailsAndExpirationRestoresQuota()
    {
        var pool = new EventPool("Event", 5, Now.AddHours(1));
        var reservation = Reservation.Create(pool, 2, "request", Guid.NewGuid(), Now);

        Assert.Equal(Now.AddMinutes(5), reservation.ExpiresAt);
        Assert.Throws<DomainRuleException>(() => reservation.Expire(pool, Now));
        Assert.Throws<DomainRuleException>(() => reservation.Confirm(reservation.ExpiresAt));

        reservation.Expire(pool, reservation.ExpiresAt);
        Assert.Throws<DomainRuleException>(() => reservation.Expire(pool, reservation.ExpiresAt));

        Assert.Equal(ReservationStatus.Expired, reservation.Status);
        Assert.Equal(5, pool.RemainingQuota);
    }
}
