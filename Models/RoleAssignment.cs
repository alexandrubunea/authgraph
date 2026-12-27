namespace AuthGraph.Models;

using AuthGraph.Interfaces;

public sealed class RoleAssignment : IAuditableEntity, ISoftDeletable
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid GroupId { get; init; }
    public required Guid RoleId { get; init; }
    public String ResourceScope { get; set; } = String.Empty;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeletedAt { get; set; }
}