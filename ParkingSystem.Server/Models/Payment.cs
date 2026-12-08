using System;
using System.Collections.Generic;

namespace ParkingSystem.Server.Models;

public partial class Payment
{
    public Guid PaymentId { get; set; }

    public Guid RegistrationId { get; set; }

    public decimal Amount { get; set; }

    public string? PaymentMethod { get; set; }

    public DateTime PaymentDate { get; set; }

    // Nhân viên trực tiếp thu tiền và ca làm phát sinh giao dịch.
    // Nullable để tương thích với các Payment cũ trước khi áp dụng migration.
    public Guid? CollectedByStaffId { get; set; }

    public Guid? ShiftId { get; set; }

    public virtual ParkingRegistration Registration { get; set; } = null!;
}
