namespace AuthGraph.Models
{
    public sealed class GroupEdge
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public required Guid ChildGroupId { get; init; }
        public required Guid ParentGroupId { get; init; }
        public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    }
}