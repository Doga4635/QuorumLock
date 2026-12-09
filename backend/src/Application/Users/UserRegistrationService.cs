using Application.Common;
using Domain.Entities;
using Domain.Enums;
using FluentValidation;

namespace Application.Users;

/// <summary>Credentials and contact address for a new self-service account.</summary>
public sealed record RegisterUserRequest
{
    public string? Username { get; init; }
    public string? Email { get; init; }
    public string? Password { get; init; }

    public override string ToString() => nameof(RegisterUserRequest);
}

/// <summary>The authenticated user's account details, without credentials.</summary>
public sealed record UserResponse(Guid Id, string Username, string? Email, UserRole Role);

public interface IUserRegistrationStore
{
    Task<bool> ExistsAsync(string username, string email, CancellationToken ct);
    string HashPassword(string username, string password);
    Task SaveAsync(User user, AuditLog audit, CancellationToken ct);
    Task<UserResponse?> FindAsync(Guid id, CancellationToken ct);
}

public interface IUserRegistrationService
{
    Task<UserResponse> RegisterAsync(RegisterUserRequest request, CancellationToken ct);
    Task<UserResponse> GetAsync(Guid id, CancellationToken ct);
}

public sealed class UserRegistrationService(IUserRegistrationStore store, IClock clock) : IUserRegistrationService
{
    private static readonly RegisterUserValidator Validator = new();
    private const string DuplicateMessage = "The username or email is already registered.";

    public async Task<UserResponse> RegisterAsync(RegisterUserRequest request, CancellationToken ct)
    {
        request = request with { Username = request.Username?.Trim(), Email = request.Email?.Trim() };
        await Validator.ValidateAndThrowAsync(request, ct);

        var username = request.Username!.ToLowerInvariant();
        var email = request.Email!.ToLowerInvariant();
        if (await store.ExistsAsync(username, email, ct))
            throw new UseCaseConflictException(DuplicateMessage);

        var user = new User(username, store.HashPassword(username, request.Password!), UserRole.Operator, email);
        // Self-registration has no authenticated actor. Keep the contact address out of shared audit logs.
        var audit = new AuditLog(null, null, "user.created", nameof(User), user.Id, null,
            Snapshots.Serialize(new { user.Id, user.Username, user.Role }), clock.UtcNow);

        try
        {
            await store.SaveAsync(user, audit, ct);
        }
        catch (DuplicateWriteException)
        {
            // Another request may have registered the same identity after our lookup.
            throw new UseCaseConflictException(DuplicateMessage);
        }

        return new UserResponse(user.Id, user.Username, user.Email, user.Role);
    }

    public async Task<UserResponse> GetAsync(Guid id, CancellationToken ct) =>
        await store.FindAsync(id, ct) ?? throw new ResourceNotFoundException(nameof(User), id);

    private sealed class RegisterUserValidator : AbstractValidator<RegisterUserRequest>
    {
        public RegisterUserValidator()
        {
            RuleFor(request => request.Username).NotEmpty().MaximumLength(100)
                .Matches(@"\A[A-Za-z0-9._-]+\z")
                .WithMessage("Username can contain only letters A–Z, digits, dots, underscores and hyphens.");
            RuleFor(request => request.Email).NotEmpty().MaximumLength(254).EmailAddress();
            RuleFor(request => request.Password).NotEmpty().Length(12, 1024);
        }
    }
}
