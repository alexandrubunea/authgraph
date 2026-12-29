using AuthGraph.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthGraph.Infrastructure.Configurations;

public sealed class GroupEdgeConfiguration : IEntityTypeConfiguration<GroupEdge>
{
    public void Configure(EntityTypeBuilder<GroupEdge> builder)
    {
        builder.ToTable("group_edges");

        builder.HasKey(x => x.Id);

        builder.HasIndex(x => new {x.ChildGroupId, x.ParentGroupId})
            .IsUnique();

        builder.HasOne<Group>()
            .WithMany()
            .HasForeignKey(x => x.ChildGroupId)
            .OnDelete(DeleteBehavior.Cascade);
        
        builder.HasOne<Group>()
            .WithMany()
            .HasForeignKey(x => x.ParentGroupId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}