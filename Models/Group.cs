namespace AuthGraph.Models
{
    public sealed class Group
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public String Name { get; set; } = String.Empty;
        public GroupStatus Status { get; set; } = GroupStatus.Active;
        public required DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
        public required DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
        public DateTimeOffset? DeletedAt { get; set; } = null;
    }
}