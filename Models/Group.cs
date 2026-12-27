namespace AuthGraph.Models
{
    public sealed class Group
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public String Name { get; set; } = String.Empty;
        public GroupStatus Status { get; set; } = GroupStatus.Active;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? DeletedAt { get; set; } = null;
    }
}