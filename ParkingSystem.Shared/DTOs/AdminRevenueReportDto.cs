namespace ParkingSystem.Shared.DTOs;

/// <summary>
/// Báo cáo doanh thu tổng hợp từ các Payment đã được ghi nhận thành công.
/// </summary>
public class AdminRevenueReportDto
{
    public DateTime? FromDate { get; set; }
    public DateTime? ToDate { get; set; }

    public int TransactionCount { get; set; }
    public int ParkingTransactionCount { get; set; }
    public int SubscriptionTransactionCount { get; set; }
    public int OnlineTransactionCount { get; set; }

    public decimal TotalRevenue { get; set; }
    public decimal ParkingRevenue { get; set; }
    public decimal SubscriptionRevenue { get; set; }
    public decimal OtherRevenue { get; set; }
    public decimal OnlineRevenue { get; set; }
    public decimal CounterRevenue { get; set; }
    public decimal StaffCollectedRevenue { get; set; }
    public decimal UnassignedCounterRevenue { get; set; }

    public List<StaffRevenueDto> StaffRevenues { get; set; } = new();
}

public class StaffRevenueDto
{
    public Guid StaffId { get; set; }
    public string StaffName { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;

    public int TransactionCount { get; set; }
    public decimal TotalRevenue { get; set; }
    public decimal ParkingRevenue { get; set; }
    public decimal SubscriptionRevenue { get; set; }
}
