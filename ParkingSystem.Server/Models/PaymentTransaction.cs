namespace ParkingSystem.Server.Models;
public partial class PaymentTransaction
{
    public Guid TransactionId { get; set; }
    public string TxnRef { get; set; } = null!;
    public Guid SubscriptionId { get; set; }
    public decimal Amount { get; set; }
    public string Provider { get; set; } = null!; // "Counter" | "VNPay"
    public string Status { get; set; } = null!; // "Pending" | "Success"| "Failed" | "Expired"
    public DateTime CreatedDate { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? CompletedDate { get; set; }
    public string? ProviderTxnNo { get; set; }
    public string? ResponseCode { get; set; }
    public virtual CustomerSubscription Subscription { get; set; } = null!;
}