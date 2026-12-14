namespace MomentBee.Api.Data.Entities;

public sealed class ExternalIdentity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PhotographerId { get; set; }
    public required string Provider { get; set; }
    public required string ProviderSubject { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Photographer Photographer { get; set; } = null!;
}
