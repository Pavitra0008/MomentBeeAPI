namespace MomentBee.Api.Data.Entities;

public sealed class Photo
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EventId { get; set; }
    public Guid UploadedByPhotographerId { get; set; }
    public required string ObjectKey { get; set; }
    public string? OriginalFilename { get; set; }
    public required string ContentType { get; set; }
    public long SizeBytes { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public DateTimeOffset? CapturedAt { get; set; }
    public string Status { get; set; } = "processing";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Event Event { get; set; } = null!;
    public Photographer UploadedByPhotographer { get; set; } = null!;
    public ICollection<DownloadJobPhoto> DownloadJobs { get; set; } = [];
}
