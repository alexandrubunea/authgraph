namespace AuthGraph.Models;

public sealed class GroupMembership
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid IdentityId { get; init; }
    public required Guid GroupId { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}