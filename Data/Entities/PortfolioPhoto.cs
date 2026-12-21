namespace MomentBee.Api.Data.Entities;

public sealed class PortfolioPhoto
{
    public Guid PhotographerId { get; set; }
    public Guid PhotoId { get; set; }
    public int Position { get; set; }
    public Photo Photo { get; set; } = null!;
}