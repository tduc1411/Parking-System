using System;
using System.Collections.Generic;

namespace ParkingSystem.Server.Models;

public partial class Payment
{
    public Guid PaymentId { get; set; }
    // Subscription: NULL khi đây là tiền mua gói
public Guid? RegistrationId { get; set; }
    public decimal Amount { get; set; }
    public string? PaymentMethod { get; set; }
    public DateTime PaymentDate { get; set; }
    public Guid? CollectedByStaffId { get; set; }
    public Guid? ShiftId { get; set; }
    // Subscription: có giá trị khi đây là tiền mua gói
    public Guid? SubscriptionId { get; set; }
    public virtual ParkingRegistration? Registration { get; set; }
    // Subscription
    public virtual CustomerSubscription? Subscription { get; set; }
}
