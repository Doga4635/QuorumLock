using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Persistence.Configurations;

internal sealed class EventPoolConfiguration : IEntityTypeConfiguration<EventPool>
{
    public void Configure(EntityTypeBuilder<EventPool> builder)
    {
        builder.ToTable("EventPools", table => table.HasCheckConstraint(
            "CK_EventPools_Quota", "[RemainingQuota] >= 0 AND [RemainingQuota] <= [TotalCapacity]"));
        builder.Property(pool => pool.Name).HasMaxLength(200);
        builder.Property(pool => pool.RowVersion).IsRowVersion();
    }
}
