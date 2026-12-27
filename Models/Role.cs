namespace AuthGraph.Models;

using AuthGraph.Interfaces;

public sealed class Role : IAuditableEntity, ISoftDeletable
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public String Name { get; set; } = String.Empty;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeletedAt { get; set; }
}