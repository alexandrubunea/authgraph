using AuthGraph.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthGraph.Infrastructure.Configurations;

public sealed class IdentityConfiguration : IEntityTypeConfiguration<Identity>
{
    public void Configure(EntityTypeBuilder<Identity> builder)
    {
        builder.ToTable("identities");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.ExternalId)
            .IsRequired()
            .HasMaxLength(256);
        
        builder.HasIndex(x => x.ExternalId)
            .IsUnique()
            .HasFilter("\"DeletedAt\" IS NULL");
        
        builder.HasQueryFilter(x => x.DeletedAt == null);
    }
}