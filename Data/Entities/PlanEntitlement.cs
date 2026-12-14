namespace MomentBee.Api.Data.Entities;

public sealed class PlanEntitlement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PhotographerId { get; set; }
    public required string PlanCode { get; set; }
    public string Status { get; set; } = "active";
    public bool CanDownloadAllEventPhotos { get; set; }
    public DateTimeOffset StartsAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Photographer Photographer { get; set; } = null!;
}
