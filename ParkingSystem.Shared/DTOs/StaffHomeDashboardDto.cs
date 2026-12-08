namespace ParkingSystem.Shared.DTOs;

/// <summary>Thống kê thực tế hiển thị trên màn hình chính của Staff.</summary>
public class StaffHomeDashboardDto
{
    public int TotalCustomers { get; set; }
    public int ParkedVehicles { get; set; }
    public int AvailableSlots { get; set; }
    public decimal CurrentShiftRevenue { get; set; }
    public bool HasActiveShift { get; set; }
    public string? CurrentShiftType { get; set; }
}
