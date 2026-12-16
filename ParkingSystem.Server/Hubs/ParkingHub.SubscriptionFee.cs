using Microsoft.EntityFrameworkCore;
using ParkingSystem.Shared.DTOs;

namespace ParkingSystem.Server.Hubs
{
    public partial class ParkingHub
    {
        /// <summary>Kết quả: bao nhiêu thời gian được gói che, gói che đến khi nào.</summary>
        private sealed record SubscriptionCoverage(TimeSpan Covered, DateTime? LatestEnd);

        /// <summary>
        /// Thời gian trong [from, to) được các gói ĐÃ THANH TOÁN của xe che phủ.
        /// Lấy cả Active và Expired: gói có thể đã bị đánh Expired trong lúc xe còn trong bãi.
        /// vehicleId là Guid? vì ParkingRegistration.VehicleId trong model là Guid?.
        /// </summary>
        private async Task<SubscriptionCoverage> GetSubscriptionCoverageAsync(Guid? vehicleId, DateTime from, DateTime to)
        {
            if (vehicleId == null || to <= from)
                return new SubscriptionCoverage(TimeSpan.Zero, null);

            var periods = await _context.CustomerSubscriptions
                .AsNoTracking()
                .Where(s => s.VehicleId == vehicleId.Value
                            && (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.Expired)
                            && s.StartDate < to
                            && s.EndDate > from)
                .Select(s => new { Start = s.StartDate!.Value, End = s.EndDate!.Value })
                .ToListAsync();

            if (periods.Count == 0)
                return new SubscriptionCoverage(TimeSpan.Zero, null);

            var covered = CoveredDuration(periods.Select(p => (p.Start, p.End)), from, to);
            return new SubscriptionCoverage(covered, periods.Max(p => p.End));
        }

        /// <summary>Tổng độ dài phần hợp của các khoảng, sau khi cắt về [from, to). Thuần túy, dễ kiểm thử.</summary>
        internal static TimeSpan CoveredDuration(
            IEnumerable<(DateTime Start, DateTime End)> periods, DateTime from, DateTime to)
        {
            var clipped = periods
                .Select(p => (Start: p.Start < from ? from : p.Start, End: p.End > to ? to : p.End))
                .Where(p => p.End > p.Start)
                .OrderBy(p => p.Start)
                .ToList();

            var total = TimeSpan.Zero;
            DateTime? curStart = null, curEnd = null;

            foreach (var p in clipped)
            {
                if (curEnd == null || p.Start > curEnd.Value)
                {
                    // Khoảng mới tách rời: chốt khoảng đang gộp, mở khoảng mới
                    if (curEnd != null) total += curEnd.Value - curStart!.Value;
                    curStart = p.Start;
                    curEnd = p.End;
                }
                else if (p.End > curEnd.Value)
                {
                    curEnd = p.End;   // chồng lên: kéo dài khoảng đang gộp
                }
            }
            if (curEnd != null) total += curEnd.Value - curStart!.Value;

            return total;
        }
    }
}
