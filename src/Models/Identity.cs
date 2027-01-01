using AuthGraph.Interfaces;

namespace AuthGraph.Models;

public sealed class Identity : IAuditableEntity, ISoftDeletable
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public String ExternalId { get; set; } = String.Empty;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeletedAt { get; set; }
}