namespace MomentBee.Api.Data.Entities;

public sealed class DownloadJobPhoto
{
    public Guid DownloadJobId { get; set; }
    public Guid PhotoId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DownloadJob DownloadJob { get; set; } = null!;
    public Photo Photo { get; set; } = null!;
}
