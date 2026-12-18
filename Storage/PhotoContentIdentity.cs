using System.Security.Cryptography;

namespace MomentBee.Api.Storage;

internal static class PhotoContentIdentity
{
    internal static async Task<string> HashAsync(Stream source, CancellationToken ct) =>
        Convert.ToHexString(await SHA256.HashDataAsync(source, ct)).ToLowerInvariant();

    internal static string SharedPrefix(Guid photographerId, string hash) =>
        $"shared/{photographerId:N}/webp-v1/{hash}";
}
