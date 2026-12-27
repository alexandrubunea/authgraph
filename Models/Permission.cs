namespace AuthGraph.Models;

using AuthGraph.Interfaces;

public sealed class Permission : IAuditableEntity
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid ResourceId { get; init; }
    public required Guid ActionId { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}