namespace MomentBee.Api.Data.Entities;

public sealed class Photo
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EventId { get; set; }
    public Guid? FolderId { get; set; }
    public string? ContentHash { get; set; }
    public Guid UploadedByPhotographerId { get; set; }
    public required string ObjectKey { get; set; }
    public string? UploadObjectKey { get; set; }
    public string? OriginalObjectKey { get; set; }
    public string? GalleryObjectKey { get; set; }
    public string? ThumbnailObjectKey { get; set; }
    public string? OriginalFilename { get; set; }
    public required string ContentType { get; set; }
    public long SizeBytes { get; set; }
    public long? GallerySizeBytes { get; set; }
    public long? ThumbnailSizeBytes { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public DateTimeOffset? CapturedAt { get; set; }
    public string Status { get; set; } = "uploading";
    public int ProcessingAttempts { get; set; }
    public DateTimeOffset? ProcessingStartedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Event Event { get; set; } = null!;
    public Photographer UploadedByPhotographer { get; set; } = null!;
    public ICollection<DownloadJobPhoto> DownloadJobs { get; set; } = [];
}
