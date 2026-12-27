namespace AuthGraph.Models;

using AuthGraph.Enums;
using AuthGraph.Interfaces;

public sealed class RolePermission : IAuditableEntity
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid RoleId { get; init; }
    public required Guid PermissionId { get; init; }
    public PolicyEffect Effect { get; set; }
    public String? ResourceScope { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}