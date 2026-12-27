namespace AuthGraph.Models
{
    public sealed class Action
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public String Name { get; set; } = String.Empty;
        public String Description { get; set; } = String.Empty;
    }
}