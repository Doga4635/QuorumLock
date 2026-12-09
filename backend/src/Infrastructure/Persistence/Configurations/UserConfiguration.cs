using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.Property(user => user.Username).HasMaxLength(100);
        builder.HasIndex(user => user.Username).IsUnique();
        builder.Property(user => user.Email).HasMaxLength(254);
        builder.HasIndex(user => user.Email).IsUnique().HasFilter("[Email] IS NOT NULL");
        builder.Property(user => user.PasswordHash).HasMaxLength(512);
        builder.Property(user => user.Role).HasConversion<string>().HasMaxLength(32);
    }
}
