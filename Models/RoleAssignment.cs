namespace AuthGraph.Models
{
    public sealed class RoleAssignment
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public required Guid GroupId { get; init; }
        public required Guid RoleId { get; init; }
        public String ResourceScope { get; set; } = String.Empty;
    }
}