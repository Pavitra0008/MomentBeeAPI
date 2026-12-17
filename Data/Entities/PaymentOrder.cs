namespace MomentBee.Api.Data.Entities;

public sealed class PaymentOrder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PhotographerId { get; set; }
    public required string PlanCode { get; set; }
    public int AmountPaise { get; set; }
    public string? OfferCode { get; set; }
    public required string RazorpayOrderId { get; set; }
    public string? RazorpayPaymentId { get; set; }
    public string Status { get; set; } = "created";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PaidAt { get; set; }
}
