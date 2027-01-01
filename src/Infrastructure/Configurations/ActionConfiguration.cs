using AuthGraph.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthGraph.Infrastructure.Configurations;

public sealed class ActionConfiguration : IEntityTypeConfiguration<Models.Action>
{
    public void Configure(EntityTypeBuilder<Models.Action> builder)
    {
        builder.ToTable("actions");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Name)
            .IsRequired()
            .HasMaxLength(256);
        
        builder.Property(x => x.Description)
            .IsRequired()
            .HasMaxLength(1024);
    }
}