namespace MomentBee.Api.Data.Entities;

public sealed class Photographer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string DisplayName { get; set; }
    public string? Email { get; set; }
    public string? StudioName { get; set; }
    public string? StudioContactEmail { get; set; }
    public string? StudioWebsite { get; set; }
    public byte[]? StudioLogo { get; set; }
    public string? PortfolioName { get; set; }
    public string? PortfolioBio { get; set; }
    public string? PortfolioContactEmail { get; set; }
    public string? PortfolioWhatsAppNumber { get; set; }
    public string? PortfolioLocation { get; set; }
    public string? PortfolioDetailsJson { get; set; }
    public string PortfolioLayout { get; set; } = "justified";
    public int PortfolioCoverX { get; set; } = 50;
    public int PortfolioCoverY { get; set; } = 50;
    public bool PortfolioPublished { get; set; }
    public bool WatermarkEnabled { get; set; }
    public string? WatermarkText { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public ICollection<ExternalIdentity> ExternalIdentities { get; set; } = [];
    public ICollection<Event> Events { get; set; } = [];
    public ICollection<PlanEntitlement> PlanEntitlements { get; set; } = [];
    public ICollection<DownloadJob> DownloadJobs { get; set; } = [];
}
