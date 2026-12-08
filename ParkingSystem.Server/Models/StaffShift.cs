using System;

namespace ParkingSystem.Server.Models;

public partial class StaffShift
{
    public Guid ShiftId { get; set; }

    public Guid StaffId { get; set; }

    public DateTime WorkDate { get; set; }

    public string ShiftType { get; set; } = null!;

    public TimeSpan StartTime { get; set; }

    public TimeSpan EndTime { get; set; }

    public string Status { get; set; } = "Scheduled";

    public DateTime? ActualCheckIn { get; set; }

    public DateTime? ActualCheckOut { get; set; }

    public string? Note { get; set; }

    public DateTime CreatedDate { get; set; }

    public DateTime? UpdatedDate { get; set; }

    public virtual Staff Staff { get; set; } = null!;
}
