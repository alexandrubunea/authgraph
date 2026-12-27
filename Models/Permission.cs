namespace AuthGraph.Models
{
    public sealed class Permission
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public required Guid ResourceId { get; init; }
        public required Guid ActionId { get; init; }
    }
}