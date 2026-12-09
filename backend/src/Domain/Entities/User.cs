using Domain.Enums;

namespace Domain.Entities;

public sealed class User(string username, string passwordHash, UserRole role, string? email = null)
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public string Username { get; private set; } = username;
    public string? Email { get; private set; } = email;
    public string PasswordHash { get; private set; } = passwordHash;
    public UserRole Role { get; private set; } = role;
}
