namespace MomentBee.Api.Data.Entities;

public sealed class LocalCredential
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PhotographerId { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public Photographer Photographer { get; set; } = null!;
}
