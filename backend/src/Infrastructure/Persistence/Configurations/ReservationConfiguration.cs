using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Persistence.Configurations;

internal sealed class ReservationConfiguration : IEntityTypeConfiguration<Reservation>
{
    public void Configure(EntityTypeBuilder<Reservation> builder)
    {
        builder.ToTable("Reservations", table => table.HasCheckConstraint(
            "CK_Reservations_Quantity", "[Quantity] > 0"));
        builder.Property(reservation => reservation.IdempotencyKey)
            .HasMaxLength(256)
            .UseCollation("Latin1_General_100_BIN2");
        builder.HasIndex(reservation => reservation.IdempotencyKey).IsUnique();
        builder.Property(reservation => reservation.Status).HasConversion<string>()
            .HasMaxLength(32).IsConcurrencyToken();
        builder.HasIndex(reservation => new { reservation.Status, reservation.ExpiresAt });

        builder.HasOne<EventPool>().WithMany().HasForeignKey(reservation => reservation.EventPoolId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(reservation => reservation.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
