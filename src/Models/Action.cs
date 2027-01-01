using AuthGraph.Interfaces;

namespace AuthGraph.Models;

public sealed class Action : IAuditableEntity
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public String Name { get; set; } = String.Empty;
    public String Description { get; set; } = String.Empty;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}