using Application.Common;
using Application.Reservations;
using Domain.Enums;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Background;

public sealed class ExpirationWorker(
    IDbContextFactory<AppDbContext> contexts,
    IServiceScopeFactory scopes,
    IClock clock,
    ILogger<ExpirationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            try
            {
                await ExpireDueAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Reservation expiration sweep failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task ExpireDueAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var candidates = await db.Reservations
            .Where(item => item.Status == ReservationStatus.Pending && item.ExpiresAt <= now)
            .OrderBy(item => item.ExpiresAt).ThenBy(item => item.Id)
            .Select(item => new { item.Id, item.EventPoolId })
            .Take(100)
            .ToListAsync(cancellationToken);

        await using var scope = scopes.CreateAsyncScope();
        var reservations = scope.ServiceProvider.GetRequiredService<ReservationService>();
        foreach (var candidate in candidates)
        {
            try
            {
                await reservations.ExpireAsync(candidate.Id, candidate.EventPoolId, cancellationToken);
            }
            catch (ConcurrentWriteException)
            {
                // The failed session is discarded. A still-pending reservation is picked up next sweep.
                logger.LogDebug("Concurrent write during expiration of {ReservationId}.", candidate.Id);
            }
        }
    }
}
