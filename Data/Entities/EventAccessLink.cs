namespace MomentBee.Api.Data.Entities;

public sealed class EventAccessLink
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EventId { get; set; }
    // Null denotes an entire-event link. A folder link never becomes an event link.
    public Guid? FolderId { get; set; }
    public required string TokenHash { get; set; }
    public string? PinHash { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Event Event { get; set; } = null!;
    public ICollection<DownloadJob> DownloadJobs { get; set; } = [];
}
