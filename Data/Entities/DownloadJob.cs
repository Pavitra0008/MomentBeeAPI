namespace MomentBee.Api.Data.Entities;

public sealed class DownloadJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EventId { get; set; }
    public Guid? RequestedByPhotographerId { get; set; }
    public Guid? RequesterAccessLinkId { get; set; }
    public string Scope { get; set; } = "selected";
    public string Status { get; set; } = "queued";
    public int PhotoCount { get; set; }
    public string? ArchiveObjectKey { get; set; }
    public long? ArchiveSizeBytes { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Event Event { get; set; } = null!;
    public Photographer? RequestedByPhotographer { get; set; }
    public EventAccessLink? RequesterAccessLink { get; set; }
    public ICollection<DownloadJobPhoto> Photos { get; set; } = [];
}
