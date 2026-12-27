namespace AuthGraph.Models
{
    public sealed class User
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public String ExternalId { get; set; } = String.Empty;
        public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    }
}