namespace MomentBee.Api.Data.Entities;

public sealed class Event
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PhotographerId { get; set; }
    public required string Name { get; set; }
    public string? Location { get; set; }
    public string? EventType { get; set; }
    public DateOnly? EventDate { get; set; }
    public string Timezone { get; set; } = "Asia/Kolkata";
    public string Status { get; set; } = "draft";
    public bool GuestGalleryEnabled { get; set; }
    public string GuestLayout { get; set; } = "justified";
    public Guid? CoverPhotoId { get; set; }
    public DateTimeOffset? RetentionUntil { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Photographer Photographer { get; set; } = null!;
    public ICollection<EventAccessLink> AccessLinks { get; set; } = [];
    public ICollection<Photo> Photos { get; set; } = [];
    public ICollection<DownloadJob> DownloadJobs { get; set; } = [];
}
