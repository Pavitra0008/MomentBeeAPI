using System.Net;
using Microsoft.Extensions.Configuration;
using MomentBee.Api.Payments;
using Xunit;

namespace MomentBee.Tests;

public sealed class RazorpayCaptureTests
{
    [Theory]
    [InlineData("order_1", 100, "INR", "captured", true)]
    [InlineData("order_2", 100, "INR", "captured", false)]
    [InlineData("order_1", 200, "INR", "captured", false)]
    [InlineData("order_1", 100, "USD", "captured", false)]
    [InlineData("order_1", 100, "INR", "authorized", false)]
    public async Task CaptureRequiresMatchingOrderAmountCurrencyAndStatus(
        string order, int amount, string currency, string status, bool expected)
    {
        var body = System.Text.Json.JsonSerializer.Serialize(new
        {
            order_id = order, amount, currency, status
        });
        using var client = new HttpClient(new StubHandler(body)) { BaseAddress = new Uri("https://example.invalid/") };
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Payments:Razorpay:KeyId"] = "test-key",
            ["Payments:Razorpay:KeySecret"] = "test-secret"
        }).Build();
        var service = new RazorpayService(client, config);
        Assert.Equal(expected, await service.IsCapturedAsync("pay_test", "order_1", 100, CancellationToken.None));
        Assert.False(await service.IsCapturedAsync("../invalid", "order_1", 100, CancellationToken.None));
    }

    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }
}
