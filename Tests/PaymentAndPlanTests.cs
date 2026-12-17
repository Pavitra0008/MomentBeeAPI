using System.Security.Cryptography;
using System.Text;
using MomentBee.Api.Data;
using MomentBee.Api.Payments;
using Xunit;

namespace MomentBee.Tests;

public sealed class PaymentAndPlanTests
{
    [Fact]
    public void SignatureAcceptsOnlyMatchingPayloadAndSecret()
    {
        const string payload = "order_test|pay_test";
        const string secret = "test-secret";
        var signature = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload)));
        Assert.True(RazorpayService.VerifySignature(payload, signature, secret));
        Assert.False(RazorpayService.VerifySignature(payload + "x", signature, secret));
        Assert.False(RazorpayService.VerifySignature(payload, signature, "wrong"));
        Assert.False(RazorpayService.VerifySignature(payload, new string('z', 64), secret));
        Assert.False(RazorpayService.VerifySignature(payload, signature, null));
    }

    [Theory]
    [InlineData("basic", 349000, 20000)]
    [InlineData("standard", 749000, 100000)]
    [InlineData("essential", 1499000, 200000)]
    [InlineData("premium", 2999000, 500000)]
    public void PlansHaveExpectedPricesAndLimits(string code, int paise, int photos)
    {
        Assert.Equal(paise, PlanPrices.AmountPaise(code));
        Assert.Equal(photos, PhotoPlanLimits.AnnualPhotoLimit(code));
    }

    [Fact]
    public void UnknownPlansAndOffersAreRejected()
    {
        Assert.Null(PlanPrices.AmountPaise("unknown"));
        Assert.Null(PhotoPlanLimits.AnnualPhotoLimit("unknown"));
        Assert.Null(PaymentOffers.AmountPaise("INVALID"));
        Assert.Equal(100, PaymentOffers.AmountPaise(PaymentOffers.Normalize(" kriti99 ")!));
    }
}
