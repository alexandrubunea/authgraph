namespace AuthGraph.Interfaces;

public interface ISoftDeletable
{
    DateTimeOffset? DeletedAt { get; set; }
}