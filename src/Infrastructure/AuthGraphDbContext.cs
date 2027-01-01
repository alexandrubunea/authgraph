using AuthGraph.Models;
using Microsoft.EntityFrameworkCore;

namespace AuthGraph.Infrastructure;

public sealed class AuthGraphDbContext(DbContextOptions<AuthGraphDbContext> options) : DbContext(options)
{
    public DbSet<Identity> Identities => Set<Identity>();
    public DbSet<Resource> Resources => Set<Resource>();
    public DbSet<Group> Groups => Set<Group>();
    public DbSet<GroupEdge> GroupEdges => Set<GroupEdge>();
    public DbSet<GroupMembership> GroupMemberships => Set<GroupMembership>();
    public DbSet<Models.Action> Actions => Set<Models.Action>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<RoleAssignment> RoleAssignments => Set<RoleAssignment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AuthGraphDbContext).Assembly);
    }
}