using AuthGraph.Interfaces;
using AuthGraph.Enums;

namespace AuthGraph.Models;

public sealed class Resource : IAuditableEntity, ISoftDeletable
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid? OwnerIdentityId { get; set; }
    public String FriendlyId { get; set; } = String.Empty;
    public String Name { get; set; } = String.Empty;
    public ResourceType ResourceType { get; set; } = ResourceType.Undefined;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeletedAt { get; set; }
}