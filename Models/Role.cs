namespace AuthGraph.Models
{
    public sealed class Role
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public String Name { get; set; } = String.Empty;
    }
}