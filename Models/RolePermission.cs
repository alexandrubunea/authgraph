namespace AuthGraph.Models
{
    public sealed class RolePermission
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public required Guid RoleId { get; init; }
        public required Guid PermissionId { get; init; }
        public PolicyEffect Effect { get; set; }
        public string? ResourceScope;
    }
}