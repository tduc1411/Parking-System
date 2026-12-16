namespace ParkingSystem.Server.Models;
public partial class CustomerSubscription
{
    public Guid SubscriptionId { get; set; }
    public Guid CustomerId { get; set; }
    public Guid VehicleId { get; set; }
    public Guid PlanId { get; set; }
    public decimal PricePaid { get; set; } // snapshot giá lúc mua
    public int DurationDays { get; set; } // snapshot thời hạn lúc mua
    public DateTime? StartDate { get; set; } // NULL khi PendingPayment
    public DateTime? EndDate { get; set; }
    public string Status { get; set; } = null!;
    public DateTime CreatedDate { get; set; }
    public DateTime? ActivatedDate { get; set; }
    public DateTime? CancelledDate { get; set; }
    public string? Note { get; set; }
    public virtual Customer Customer { get; set; } = null!;
    public virtual Vehicle Vehicle { get; set; } = null!;
    public virtual SubscriptionPlan Plan { get; set; } = null!;
    public virtual ICollection<PaymentTransaction> PaymentTransactions { get; set; } = new List<PaymentTransaction>();
    public virtual ICollection<Payment> Payments { get; set; } = new List<Payment>();
}