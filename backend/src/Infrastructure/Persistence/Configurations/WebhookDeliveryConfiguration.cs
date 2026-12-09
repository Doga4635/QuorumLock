using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Persistence.Configurations;

internal sealed class WebhookDeliveryConfiguration : IEntityTypeConfiguration<WebhookDelivery>
{
    public void Configure(EntityTypeBuilder<WebhookDelivery> builder)
    {
        builder.Property(delivery => delivery.EventType).HasMaxLength(100);
        builder.Property(delivery => delivery.TargetUrl).HasMaxLength(2048);
        builder.Property(delivery => delivery.Status).HasConversion<string>().HasMaxLength(32).IsConcurrencyToken();
        builder.Property(delivery => delivery.AttemptCount).IsConcurrencyToken();
    }
}
