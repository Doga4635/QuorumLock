using Application.Common;
using Domain.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options), IUseCaseSession
{
    public DbSet<EventPool> EventPools => Set<EventPool>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<User> Users => Set<User>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    internal DbSet<WebhookSettings> WebhookSettings => Set<WebhookSettings>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();

    Task<EventPool?> IUseCaseSession.FindEventPoolAsync(Guid id, CancellationToken cancellationToken) =>
        EventPools.SingleOrDefaultAsync(pool => pool.Id == id, cancellationToken);

    Task<bool> IUseCaseSession.HasReservationsAsync(Guid eventPoolId, CancellationToken cancellationToken) =>
        Reservations.AnyAsync(reservation => reservation.EventPoolId == eventPoolId, cancellationToken);

    Task<Reservation?> IUseCaseSession.FindReservationAsync(Guid id, CancellationToken cancellationToken) =>
        Reservations.SingleOrDefaultAsync(reservation => reservation.Id == id, cancellationToken);

    Task<Reservation?> IUseCaseSession.FindByIdempotencyKeyAsync(string key, CancellationToken cancellationToken) =>
        Reservations.AsNoTracking().SingleOrDefaultAsync(reservation => reservation.IdempotencyKey == key, cancellationToken);

    void IUseCaseSession.Add(EventPool pool) => EventPools.Add(pool);
    void IUseCaseSession.Add(Reservation reservation) => Reservations.Add(reservation);
    void IUseCaseSession.Add(AuditLog log) => AuditLogs.Add(log);
    void IUseCaseSession.Add(WebhookDelivery delivery) => WebhookDeliveries.Add(delivery);
    void IUseCaseSession.Remove(EventPool pool) => EventPools.Remove(pool);

    async Task IUseCaseSession.CommitAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new ConcurrentWriteException(exception);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
        {
            throw new DuplicateWriteException(exception);
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is SqlException { Number: 547 } sqlException &&
            sqlException.Message.Contains("FK_Reservations_EventPools_EventPoolId", StringComparison.Ordinal))
        {
            if (ChangeTracker.Entries<EventPool>().Any(entry => entry.State == EntityState.Deleted))
                throw new EventPoolHasReservationsException(exception);

            // The pool may have been deleted before a concurrent reservation insert reached the database.
            throw new ConcurrentWriteException(exception);
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        var settings = modelBuilder.Entity<WebhookSettings>();
        settings.ToTable("WebhookSettings");
        settings.Property(x => x.Id).ValueGeneratedNever();
        settings.Property(x => x.HasOverride).IsConcurrencyToken();
        settings.Property(x => x.TargetUrl).HasMaxLength(2048).IsConcurrencyToken();
        settings.HasData(new WebhookSettings());
    }
}
