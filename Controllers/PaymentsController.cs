using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MomentBee.Api.Data;
using MomentBee.Api.Data.Entities;
using MomentBee.Api.Payments;

namespace MomentBee.Api.Controllers;

[ApiController]
[Route("api/payments/razorpay")]
public sealed class PaymentsController(MomentBeeDbContext db, RazorpayService razorpay,
    ILogger<PaymentsController> logger) : ControllerBase
{
    public sealed record CreateOrderRequest(string PlanCode, string? OfferCode);
    public sealed record VerifyRequest(string PaymentId, string Signature);

    private Guid? PhotographerId =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id) ? id : null;

    [Authorize]
    [HttpPost("quote")]
    public async Task<IActionResult> Quote(CreateOrderRequest request, CancellationToken ct)
    {
        if (PhotographerId is not Guid photographerId) return Unauthorized();
        var plan = request.PlanCode?.Trim().ToLowerInvariant() ?? "";
        if (PlanPrices.AmountPaise(plan) is not int original) return BadRequest(new { error = "Unknown plan." });
        var offer = PaymentOffers.Normalize(request.OfferCode);
        if (offer is null || PaymentOffers.AmountPaise(offer) is not int amount)
            return BadRequest(new { error = "Invalid offer code." });
        var existing = await db.PaymentOrders.AsNoTracking()
            .SingleOrDefaultAsync(x => x.PhotographerId == photographerId && x.OfferCode == offer, ct);
        if (existing?.Status == "paid") return Conflict(new { error = "This offer has already been used on your account." });
        if (existing is not null && existing.PlanCode != plan)
            return Conflict(new { error = "This offer is reserved for your earlier plan selection." });
        return Ok(new { offerCode = offer, originalAmount = original, amount, currency = "INR" });
    }

    [Authorize]
    [HttpPost("orders")]
    public async Task<IActionResult> CreateOrder(CreateOrderRequest request, CancellationToken ct)
    {
        if (PhotographerId is not Guid photographerId) return Unauthorized();
        if (!razorpay.IsConfigured) return Problem(statusCode: 503, title: "Payments are not configured.");
        var code = request.PlanCode?.Trim().ToLowerInvariant() ?? "";
        if (PlanPrices.AmountPaise(code) is not int amount) return BadRequest(new { error = "Unknown plan." });

        var offer = PaymentOffers.Normalize(request.OfferCode);
        if (offer is not null)
        {
            if (PaymentOffers.AmountPaise(offer) is not int discounted)
                return BadRequest(new { error = "Invalid offer code." });
            amount = discounted;
        }

        var id = Guid.NewGuid();
        try
        {
            // Reserve an offer once per account. Reopening checkout for the same plan reuses its order.
            await using var transaction = offer is null ? null : await db.Database.BeginTransactionAsync(ct);
            if (offer is not null)
            {
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({photographerId.ToString()}, 0))", ct);
                var existing = await db.PaymentOrders.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.PhotographerId == photographerId && x.OfferCode == offer, ct);
                if (existing?.Status == "paid")
                    return Conflict(new { error = "This offer has already been used on your account." });
                if (existing is not null)
                {
                    if (existing.PlanCode != code)
                        return Conflict(new { error = "This offer is reserved for your earlier plan selection." });
                    await transaction!.CommitAsync(ct);
                    return Ok(new { id = existing.Id, orderId = existing.RazorpayOrderId, keyId = razorpay.KeyId,
                        amount = existing.AmountPaise, currency = "INR" });
                }
            }
            var providerId = await razorpay.CreateOrderAsync(amount, id.ToString("N"), ct);
            db.PaymentOrders.Add(new PaymentOrder
            {
                Id = id, PhotographerId = photographerId, PlanCode = code,
                AmountPaise = amount, RazorpayOrderId = providerId, OfferCode = offer
            });
            await db.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            return Ok(new { id, orderId = providerId, keyId = razorpay.KeyId, amount, currency = "INR" });
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Razorpay order creation failed");
            return Problem(statusCode: 502, title: "Payment provider is unavailable.");
        }
    }

    [Authorize]
    [HttpPost("orders/{id:guid}/verify")]
    public async Task<IActionResult> Verify(Guid id, VerifyRequest request, CancellationToken ct)
    {
        if (PhotographerId is not Guid photographerId) return Unauthorized();
        if (!razorpay.IsConfigured) return Problem(statusCode: 503, title: "Payments are not configured.");
        var order = await db.PaymentOrders.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id && x.PhotographerId == photographerId, ct);
        if (order is null) return NotFound();
        if (!razorpay.VerifyCheckout(order.RazorpayOrderId, request.PaymentId, request.Signature))
            return BadRequest(new { error = "Invalid payment signature." });
        try
        {
            var paid = await FulfillAsync(order, request.PaymentId, ct);
            return Ok(new { status = paid ? "paid" : "pending" });
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Payment verification failed for order {OrderId}", id);
            return Problem(statusCode: 502, title: "Payment verification is temporarily unavailable.");
        }
    }

    [Authorize]
    [HttpGet("orders/{id:guid}")]
    public async Task<IActionResult> Status(Guid id, CancellationToken ct)
    {
        if (PhotographerId is not Guid photographerId) return Unauthorized();
        var status = await db.PaymentOrders.AsNoTracking().Where(x => x.Id == id && x.PhotographerId == photographerId)
            .Select(x => x.Status).SingleOrDefaultAsync(ct);
        return status is null ? NotFound() : Ok(new { status });
    }

    [AllowAnonymous]
    [HttpPost("webhook")]
    [RequestSizeLimit(65536)]
    public async Task<IActionResult> Webhook(CancellationToken ct)
    {
        if (!razorpay.IsConfigured || string.IsNullOrWhiteSpace(razorpay.WebhookSecret))
            return Problem(statusCode: 503, title: "Payment webhooks are not configured.");
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        var raw = Encoding.UTF8.GetString(buffer.ToArray());
        if (!RazorpayService.VerifySignature(raw, Request.Headers["X-Razorpay-Signature"].FirstOrDefault(), razorpay.WebhookSecret))
            return Unauthorized();
        try
        {
            using var json = JsonDocument.Parse(raw);
            if (json.RootElement.GetProperty("event").GetString() != "payment.captured") return Ok();
            var payment = json.RootElement.GetProperty("payload").GetProperty("payment").GetProperty("entity");
            var orderId = payment.GetProperty("order_id").GetString();
            var paymentId = payment.GetProperty("id").GetString();
            if (string.IsNullOrWhiteSpace(orderId) || string.IsNullOrWhiteSpace(paymentId)) return BadRequest();
            var order = await db.PaymentOrders.AsNoTracking().SingleOrDefaultAsync(x => x.RazorpayOrderId == orderId, ct);
            if (order is null) return NotFound();
            if (!await FulfillAsync(order, paymentId, ct)) return StatusCode(503);
            return Ok();
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return BadRequest();
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Razorpay webhook verification failed");
            return StatusCode(503);
        }
    }

    private async Task<bool> FulfillAsync(PaymentOrder order, string paymentId, CancellationToken ct)
    {
        if (!await razorpay.IsCapturedAsync(paymentId, order.RazorpayOrderId, order.AmountPaise, ct)) return false;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize fulfilment per photographer, including duplicate webhook deliveries.
        var lockKey = BitConverter.ToInt64(order.PhotographerId.ToByteArray(), 0);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({lockKey})", ct);
        var current = await db.PaymentOrders.SingleAsync(x => x.Id == order.Id, ct);
        if (current.Status == "paid")
        {
            await transaction.CommitAsync(ct);
            return current.RazorpayPaymentId == paymentId;
        }
        var now = DateTimeOffset.UtcNow;
        var latestExpiry = await db.PlanEntitlements.Where(x => x.PhotographerId == order.PhotographerId && x.Status == "active")
            .MaxAsync(x => (DateTimeOffset?)x.ExpiresAt, ct);
        var starts = latestExpiry > now ? latestExpiry.Value : now;
        db.PlanEntitlements.Add(new PlanEntitlement
        {
            PhotographerId = order.PhotographerId, PlanCode = order.PlanCode, Status = "active",
            CanDownloadAllEventPhotos = true, StartsAt = starts, ExpiresAt = starts.AddYears(1)
        });
        current.Status = "paid";
        current.RazorpayPaymentId = paymentId;
        current.PaidAt = now;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
