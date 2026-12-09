using Domain.Entities;
using Domain.Enums;
using FluentValidation;

namespace Application.Reservations;

public sealed record CreateReservationRequest(Guid EventPoolId, int Quantity, string IdempotencyKey);
public sealed record ReservationActionRequest(Guid ReservationId);
public sealed record ReservationCreationResult(ReservationResponse Reservation, bool IsReplay);

public sealed record ReservationResponse(
    Guid Id, Guid EventPoolId, int Quantity, ReservationStatus Status,
    DateTimeOffset ExpiresAt, Guid CreatedByUserId, DateTimeOffset CreatedAt)
{
    internal static ReservationResponse From(Reservation reservation) =>
        new(reservation.Id, reservation.EventPoolId, reservation.Quantity, reservation.Status,
            reservation.ExpiresAt, reservation.CreatedByUserId, reservation.CreatedAt);
}

public sealed class CreateReservationValidator : AbstractValidator<CreateReservationRequest>
{
    public CreateReservationValidator()
    {
        RuleFor(request => request.EventPoolId).NotEmpty();
        RuleFor(request => request.Quantity).GreaterThan(0);
        RuleFor(request => request.IdempotencyKey).NotEmpty().MaximumLength(256);
    }
}

public sealed class ReservationActionValidator : AbstractValidator<ReservationActionRequest>
{
    public ReservationActionValidator() => RuleFor(request => request.ReservationId).NotEmpty();
}
