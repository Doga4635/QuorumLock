using Domain.Entities;
using FluentValidation;

namespace Application.EventPools;

public sealed record CreateEventPoolRequest(string Name, int TotalCapacity, DateTimeOffset SalesEndsAt);
public sealed record UpdateEventPoolRequest(Guid Id, string Name, int TotalCapacity, DateTimeOffset SalesEndsAt);
public sealed record GetEventPoolRequest(Guid Id);

public sealed record EventPoolResponse(
    Guid Id, string Name, int TotalCapacity, int RemainingQuota, DateTimeOffset SalesEndsAt)
{
    internal static EventPoolResponse From(EventPool pool) =>
        new(pool.Id, pool.Name, pool.TotalCapacity, pool.RemainingQuota, pool.SalesEndsAt);
}

public sealed class CreateEventPoolValidator : AbstractValidator<CreateEventPoolRequest>
{
    public CreateEventPoolValidator(DateTimeOffset now)
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(200);
        RuleFor(request => request.TotalCapacity).GreaterThan(0);
        RuleFor(request => request.SalesEndsAt).GreaterThan(now)
            .WithMessage("Sales end must be in the future.");
    }
}

public sealed class UpdateEventPoolValidator : AbstractValidator<UpdateEventPoolRequest>
{
    public UpdateEventPoolValidator()
    {
        RuleFor(request => request.Id).NotEmpty();
        RuleFor(request => request.Name).NotEmpty().MaximumLength(200);
        RuleFor(request => request.TotalCapacity).GreaterThanOrEqualTo(0);
        RuleFor(request => request.SalesEndsAt).NotEmpty();
    }
}

public sealed class GetEventPoolValidator : AbstractValidator<GetEventPoolRequest>
{
    public GetEventPoolValidator() => RuleFor(request => request.Id).NotEmpty();
}
