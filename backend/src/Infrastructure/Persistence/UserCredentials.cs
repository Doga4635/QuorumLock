using Application.Common;
using Application.Users;
using Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Persistence;

internal sealed class UserCredentials(AppDbContext db) : IUserCredentials, IUserRegistrationStore
{
    private static readonly PasswordHasher<string> Hasher = new();
    private static readonly string DummyHash = Hasher.HashPassword("", Guid.NewGuid().ToString());

    public async Task<UserResponse?> AuthenticateAsync(string username, string password, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Username == username, ct);
        var result = Hasher.VerifyHashedPassword(username, user?.PasswordHash ?? DummyHash, password);
        return user is not null && result != PasswordVerificationResult.Failed
            ? new UserResponse(user.Id, user.Username, user.Email, user.Role)
            : null;
    }

    public Task<bool> ExistsAsync(string username, string email, CancellationToken ct) =>
        db.Users.AnyAsync(user => user.Username == username || user.Email == email, ct);

    public string HashPassword(string username, string password) => Hasher.HashPassword(username, password);

    public Task SaveAsync(User user, AuditLog audit, CancellationToken ct)
    {
        db.Users.Add(user);
        db.AuditLogs.Add(audit);
        return ((IUseCaseSession)db).CommitAsync(ct);
    }

    public Task<UserResponse?> FindAsync(Guid id, CancellationToken ct) =>
        db.Users.AsNoTracking().Where(user => user.Id == id)
            .Select(user => new UserResponse(user.Id, user.Username, user.Email, user.Role))
            .SingleOrDefaultAsync(ct);
}
