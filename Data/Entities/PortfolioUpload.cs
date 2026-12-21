namespace MomentBee.Api.Data.Entities;

public sealed class PortfolioUpload
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PhotographerId { get; set; }
    public required string ObjectKey { get; set; }
    public required string ThumbnailKey { get; set; }
    public string? Name { get; set; }
    public int? Position { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
