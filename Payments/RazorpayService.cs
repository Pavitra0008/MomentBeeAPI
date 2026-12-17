using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MomentBee.Api.Payments;

public static class PlanPrices
{
    public static int? AmountPaise(string code) => code switch
    {
        "basic" => 349000,
        "standard" => 749000,
        "essential" => 1499000,
        "premium" => 2999000,
        _ => null
    };
}

public static class PaymentOffers
{
    public static string? Normalize(string? code) => string.IsNullOrWhiteSpace(code) ? null : code.Trim().ToUpperInvariant();
    public static int? AmountPaise(string code) => code == "KRITI99" ? 100 : null;
}

public sealed class RazorpayService(HttpClient client, IConfiguration configuration)
{
    public string? KeyId => configuration["Payments:Razorpay:KeyId"];
    private string? KeySecret => configuration["Payments:Razorpay:KeySecret"];
    public string? WebhookSecret => configuration["Payments:Razorpay:WebhookSecret"];
    public bool IsConfigured => !string.IsNullOrWhiteSpace(KeyId) && !string.IsNullOrWhiteSpace(KeySecret);

    public static bool VerifySignature(string message, string? signature, string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret) || signature is null || signature.Length != 64) return false;
        try
        {
            var supplied = Convert.FromHexString(signature);
            var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(message));
            return CryptographicOperations.FixedTimeEquals(expected, supplied);
        }
        catch (FormatException) { return false; }
    }

    public bool VerifyCheckout(string orderId, string paymentId, string? signature) =>
        VerifySignature($"{orderId}|{paymentId}", signature, KeySecret);

    public async Task<string> CreateOrderAsync(int amount, string receipt, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Post, "orders");
        request.Content = JsonContent.Create(new { amount, currency = "INR", receipt });
        using var response = await client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return json.RootElement.GetProperty("id").GetString() ?? throw new InvalidDataException("Missing order ID.");
    }

    public async Task<bool> IsCapturedAsync(string paymentId, string orderId, int amount, CancellationToken ct)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(paymentId, "^pay_[A-Za-z0-9]+$")) return false;
        using var request = Request(HttpMethod.Get, $"payments/{paymentId}");
        using var response = await client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var p = json.RootElement;
        return p.GetProperty("order_id").GetString() == orderId
            && p.GetProperty("amount").GetInt32() == amount
            && p.GetProperty("currency").GetString() == "INR"
            && p.GetProperty("status").GetString() == "captured";
    }

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{KeyId}:{KeySecret}")));
        return request;
    }
}
