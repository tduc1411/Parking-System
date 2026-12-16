namespace ParkingSystem.Shared.DTOs;

/// <summary>Chi tiết một xe cho trang "Xe của tôi": đang đỗ hay không, từ bao giờ, phí tạm tính, vé tháng.</summary>
public class VehicleParkingStatusDto
{
    public Guid VehicleId { get; set; }
    public string PlateNumber { get; set; } = string.Empty;
    public string? VehicleType { get; set; }

    // ===== Lượt đỗ hiện tại =====
    public bool IsParked { get; set; }
    public Guid? RegistrationId { get; set; }
    public string? SlotCode { get; set; }
    public DateTime? CheckInTime { get; set; }
    public DateTime CalculatedAt { get; set; }      // mốc giờ server dùng để tính phí

    // ===== Giá và phí tạm tính (server tính, cùng hàm với lúc check-out) =====
    public decimal PricePerHour { get; set; }
    public double ParkedHours { get; set; }         // tổng số giờ đã đỗ
    public double CoveredHours { get; set; }        // số giờ được vé tháng che
    public double BillableHours { get; set; }       // số giờ tính tiền
    public decimal EstimatedFee { get; set; }       // phí tạm tính nếu ra bãi lúc CalculatedAt

    // ===== Vé tháng =====
    public bool HasActiveSubscription { get; set; }
    public DateTime? SubscriptionEndDate { get; set; }

    // ===== Lịch sử =====
    public int TotalParkings { get; set; }
    public DateTime? LastCheckOutTime { get; set; }
    public decimal? LastAmount { get; set; }
    public decimal TotalSpent { get; set; }

    public string DurationDisplay
    {
        get
        {
            if (CheckInTime == null) return "-";
            var d = CalculatedAt - CheckInTime.Value;
            if (d < TimeSpan.Zero) d = TimeSpan.Zero;
            return d.TotalDays >= 1
                ? $"{(int)d.TotalDays} ngày {d.Hours} giờ {d.Minutes} phút"
                : d.TotalHours >= 1 ? $"{(int)d.TotalHours} giờ {d.Minutes} phút" : $"{d.Minutes} phút";
        }
    }
}
