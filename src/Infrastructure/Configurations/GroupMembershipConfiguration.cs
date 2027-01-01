using AuthGraph.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthGraph.Infrastructure.Configurations;

public sealed class GroupMembershipConfiguration : IEntityTypeConfiguration<GroupMembership>
{
    public void Configure(EntityTypeBuilder<GroupMembership> builder)
    {
        builder.ToTable("group_memberships");

        builder.HasKey(x => x.Id);

        builder.HasIndex(x => new {x.IdentityId, x.GroupId})
            .IsUnique();

        builder.HasOne<Identity>()
            .WithMany()
            .HasForeignKey(x => x.IdentityId)
            .OnDelete(DeleteBehavior.Cascade);
        
        builder.HasOne<Group>()
            .WithMany()
            .HasForeignKey(x => x.GroupId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}