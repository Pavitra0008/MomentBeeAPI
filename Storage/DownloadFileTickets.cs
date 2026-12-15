using Microsoft.AspNetCore.DataProtection;

namespace MomentBee.Api.Storage;

public sealed class DownloadFileTickets(IDataProtectionProvider provider)
{
    private readonly IDataProtector protector = provider.CreateProtector("MomentBee.DownloadArchiveFile.v1");

    public string Create(Guid jobId, Guid eventId, DateTimeOffset expiresAt) =>
        protector.Protect($"{jobId:N}|{eventId:N}|{expiresAt.UtcTicks}");

    public bool IsValid(string? ticket, Guid jobId, Guid eventId, DateTimeOffset expiresAt)
    {
        if (string.IsNullOrWhiteSpace(ticket) || expiresAt <= DateTimeOffset.UtcNow) return false;
        try
        {
            return protector.Unprotect(ticket) == $"{jobId:N}|{eventId:N}|{expiresAt.UtcTicks}";
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }
}
