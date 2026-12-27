namespace AuthGraph.Models
{
    public sealed class Permission
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid ResourceId { get; set; } = Guid.NewGuid();
        public Guid ActionId { get; set; } = Guid.NewGuid();
        public Models.Action? Action { get; set; } = null;
    }
}