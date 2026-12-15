namespace ParkingSystem.Server.Models;
public partial class SubscriptionPlan
{
    public Guid PlanId { get; set; }
    public string PlanName { get; set; } = null!;
    public string VehicleType { get; set; } = null!;
    public int DurationDays { get; set; }
    public decimal Price { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedDate { get; set; }
    public DateTime? UpdatedDate { get; set; }
    public virtual ICollection<CustomerSubscription> CustomerSubscriptions
    {
        get; set;
    }
    = new List<CustomerSubscription>();
}