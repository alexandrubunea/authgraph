using AuthGraph.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthGraph.Infrastructure.Configurations;

public sealed class RolePermissionConfiguration : IEntityTypeConfiguration<RolePermission>
{
    public void Configure(EntityTypeBuilder<RolePermission> builder)
    {
        builder.ToTable("role_permissions");

        builder.HasKey(x => x.Id);

        builder.HasIndex(x => new {x.RoleId, x.PermissionId, x.ResourceScope})
            .AreNullsDistinct(false)
            .IsUnique();
        
        builder.Property(x => x.Effect)
            .HasConversion<String>()
            .IsRequired()
            .HasMaxLength(128);
        
        builder.Property(x => x.ResourceScope)
            .HasMaxLength(1024);

        builder.HasOne<Role>()
            .WithMany()
            .HasForeignKey(x => x.RoleId)
            .OnDelete(DeleteBehavior.Cascade);
        
        builder.HasOne<Permission>()
            .WithMany()
            .HasForeignKey(x => x.PermissionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}