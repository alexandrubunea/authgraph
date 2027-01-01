namespace AuthGraph.Interfaces;

public interface IAuditableEntity
{
    DateTimeOffset CreatedAt { get; init; }
    DateTimeOffset UpdatedAt { get; set; }
}