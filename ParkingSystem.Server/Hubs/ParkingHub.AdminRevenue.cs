using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ParkingSystem.Server.Models;
using ParkingSystem.Shared.DTOs;

namespace ParkingSystem.Server.Hubs;

public partial class ParkingHub
{
    /// <summary>
    /// Báo cáo doanh thu dành riêng cho Admin.
    /// Chỉ lấy các Payment đã được ghi nhận; PaymentTransaction Pending không được tính.
    /// ToDate được tính bao gồm toàn bộ ngày được chọn.
    /// </summary>
    public async Task<AdminRevenueReportDto> GetAdminRevenueReport(DateTime? fromDate, DateTime? toDate)
    {
        try
        {
            var start = fromDate?.Date;
            var endExclusive = toDate?.Date.AddDays(1);

            if (start.HasValue && endExclusive.HasValue && start.Value >= endExclusive.Value)
                throw new HubException("Ngày bắt đầu phải nhỏ hơn hoặc bằng ngày kết thúc.");

            var query = _context.Payments.AsNoTracking().AsQueryable();

            if (start.HasValue)
                query = query.Where(p => p.PaymentDate >= start.Value);

            if (endExclusive.HasValue)
                query = query.Where(p => p.PaymentDate < endExclusive.Value);

            var payments = await query
                .Select(p => new
                {
                    p.Amount,
                    p.PaymentDate,
                    p.PaymentMethod,
                    p.RegistrationId,
                    p.SubscriptionId,
                    p.CollectedByStaffId
                })
                .ToListAsync();

            static bool IsOnline(string? method) =>
                string.Equals(method, PaymentProvider.VNPay, StringComparison.OrdinalIgnoreCase)
                || string.Equals(method, "VNPAY", StringComparison.OrdinalIgnoreCase);

            var onlinePayments = payments.Where(p => IsOnline(p.PaymentMethod)).ToList();
            var counterPayments = payments.Where(p => !IsOnline(p.PaymentMethod)).ToList();
            var staffCollected = counterPayments.Where(p => p.CollectedByStaffId.HasValue).ToList();
            var unassignedCounter = counterPayments.Where(p => !p.CollectedByStaffId.HasValue).ToList();

            var staff = await _context.Staff
                .AsNoTracking()
                .OrderBy(s => s.FullName)
                .Select(s => new { s.StaffId, s.FullName, s.Username })
                .ToListAsync();

            var staffRevenues = staff.Select(s =>
            {
                var ownPayments = staffCollected
                    .Where(p => p.CollectedByStaffId == s.StaffId)
                    .ToList();

                return new StaffRevenueDto
                {
                    StaffId = s.StaffId,
                    StaffName = s.FullName,
                    Username = s.Username,
                    TransactionCount = ownPayments.Count,
                    TotalRevenue = ownPayments.Sum(p => p.Amount),
                    ParkingRevenue = ownPayments
                        .Where(p => p.RegistrationId.HasValue)
                        .Sum(p => p.Amount),
                    SubscriptionRevenue = ownPayments
                        .Where(p => p.SubscriptionId.HasValue)
                        .Sum(p => p.Amount)
                };
            })
            .OrderByDescending(s => s.TotalRevenue)
            .ThenBy(s => s.StaffName)
            .ToList();

            return new AdminRevenueReportDto
            {
                FromDate = start,
                ToDate = toDate?.Date,
                TransactionCount = payments.Count,
                ParkingTransactionCount = payments.Count(p => p.RegistrationId.HasValue),
                SubscriptionTransactionCount = payments.Count(p => p.SubscriptionId.HasValue),
                OnlineTransactionCount = onlinePayments.Count,
                TotalRevenue = payments.Sum(p => p.Amount),
                ParkingRevenue = payments.Where(p => p.RegistrationId.HasValue).Sum(p => p.Amount),
                SubscriptionRevenue = payments.Where(p => p.SubscriptionId.HasValue).Sum(p => p.Amount),
                OtherRevenue = payments
                    .Where(p => !p.RegistrationId.HasValue && !p.SubscriptionId.HasValue)
                    .Sum(p => p.Amount),
                OnlineRevenue = onlinePayments.Sum(p => p.Amount),
                CounterRevenue = counterPayments.Sum(p => p.Amount),
                StaffCollectedRevenue = staffCollected.Sum(p => p.Amount),
                UnassignedCounterRevenue = unassignedCounter.Sum(p => p.Amount),
                StaffRevenues = staffRevenues
            };
        }
        catch (HubException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Không thể tải báo cáo doanh thu Admin");
            throw new HubException("Không thể tải báo cáo doanh thu. Vui lòng thử lại.");
        }
    }
}
