namespace ParkingSystem.Shared.DTOs;

public class CustomerParkingDetailsResponse
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public Guid CustomerId { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string? Email { get; set; }

    public int TotalVehicles { get; set; }
    public int TotalRegistrations { get; set; }
    public int ActiveParkingCount { get; set; }
    public int CompletedCount { get; set; }
    public decimal TotalPaidAmount { get; set; }
    public decimal CurrentEstimatedAmount { get; set; }

    public List<CustomerVehicleSummaryDto> Vehicles { get; set; } = new();
    public List<CustomerParkingRecordDto> Records { get; set; } = new();
}

public class CustomerVehicleSummaryDto
{
    public Guid VehicleId { get; set; }
    public string PlateNumber { get; set; } = string.Empty;
    public string VehicleType { get; set; } = string.Empty;
    public int TotalTrips { get; set; }
    public bool IsCurrentlyParked { get; set; }
    public string? CurrentSlotCode { get; set; }
    public decimal TotalSpent { get; set; }
}

public class CustomerParkingRecordDto
{
    public Guid RegistrationId { get; set; }
    public Guid VehicleId { get; set; }
    public string PlateNumber { get; set; } = string.Empty;
    public string VehicleType { get; set; } = string.Empty;
    public Guid SlotId { get; set; }
    public string SlotCode { get; set; } = string.Empty;
    public DateTime CheckInTime { get; set; }
    public DateTime? CheckOutTime { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? StaffName { get; set; }
    public decimal PricePerHour { get; set; }
    public decimal TotalAmount { get; set; }
    public bool IsEstimated { get; set; }
    public string? PaymentMethod { get; set; }
    public DateTime? PaymentDate { get; set; }

    public bool IsActive => Status == "Active" || Status == "CheckedIn";

    public string DurationDisplay
    {
        get
        {
            var end = CheckOutTime ?? DateTime.Now;
            var duration = end - CheckInTime;
            if (duration.TotalMinutes < 0) duration = TimeSpan.Zero;
            if (duration.TotalDays >= 1)
                return $"{(int)duration.TotalDays} ngày {duration.Hours}h {duration.Minutes}m";
            if (duration.TotalHours >= 1)
                return $"{(int)duration.TotalHours}h {duration.Minutes}m";
            return $"{duration.Minutes}m";
        }
    }
}
