using AuthGraph.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthGraph.Infrastructure.Configurations;

public sealed class ResourceConfiguration : IEntityTypeConfiguration<Resource>
{
    public void Configure(EntityTypeBuilder<Resource> builder)
    {
        builder.ToTable("resources");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.FriendlyId)
            .IsRequired()
            .HasMaxLength(512);

        builder.Property(x => x.Name)
            .IsRequired()
            .HasMaxLength(256);

        builder.Property(x => x.ResourceType)
            .HasConversion<String>()
            .HasMaxLength(128);

        builder.HasIndex(x => x.FriendlyId)
            .IsUnique()
            .HasFilter("\"DeletedAt\" IS NULL");

        builder.HasOne<Identity>()
            .WithMany()
            .HasForeignKey(x => x.OwnerIdentityId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasQueryFilter(x => x.DeletedAt == null);
    }
}