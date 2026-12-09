using System.Data;
using Domain.Entities;
using Domain.Enums;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Persistence;

public static class DemoDatabaseSeeder
{
    public static async Task SeedAsync(
        AppDbContext db, string password, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);

        await AddUsersAsync(db, password, cancellationToken);
        await AddEventPoolsAsync(db, now, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task AddUsersAsync(
        AppDbContext db, string password, CancellationToken cancellationToken)
    {
        (string Username, UserRole Role)[] users =
        [
            ("admin", UserRole.Admin),
            ("operator", UserRole.Operator),
            ("viewer", UserRole.Viewer)
        ];

        var hasher = new PasswordHasher<string>();
        foreach (var (username, role) in users)
        {
            if (!await db.Users.AnyAsync(user => user.Username == username, cancellationToken))
                db.Users.Add(new User(username, hasher.HashPassword(username, password), role));
        }
    }

    private static async Task AddEventPoolsAsync(
        AppDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        (string Name, int Capacity, DateTimeOffset SalesEnd)[] pools =
        [
            ("Demo: Developer Conference", 100, now.AddDays(30)),
            ("Demo: Workshop", 20, now.AddDays(14))
        ];

        foreach (var (name, capacity, salesEnd) in pools)
        {
            if (!await db.EventPools.AnyAsync(pool => pool.Name == name, cancellationToken))
                db.EventPools.Add(new EventPool(name, capacity, salesEnd));
        }
    }
}
