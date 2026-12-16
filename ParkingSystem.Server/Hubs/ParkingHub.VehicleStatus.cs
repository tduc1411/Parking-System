using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ParkingSystem.Shared.DTOs;

namespace ParkingSystem.Server.Hubs
{
    public partial class ParkingHub
    {
        /// <summary>
        /// Chi tiết một xe cho trang "Xe của tôi". Khách chỉ xem được xe của mình:
        /// HubAuthorizationFilter tự kiểm tham số tên "vehicleId" thuộc về khách đang đăng nhập.
        /// </summary>
        public async Task<VehicleParkingStatusDto> GetVehicleParkingStatus(Guid vehicleId)
        {
            var now = DateTime.Now;

            var vehicle = await _context.Vehicles
                .AsNoTracking()
                .FirstOrDefaultAsync(v => v.VehicleId == vehicleId);
            if (vehicle == null)
                throw new HubException("Không tìm thấy xe");

            var dto = new VehicleParkingStatusDto
            {
                VehicleId = vehicle.VehicleId,
                PlateNumber = vehicle.PlateNumber,
                VehicleType = vehicle.VehicleType,
                CalculatedAt = now
            };

            // Lượt đang đỗ (chưa check-out)
            var active = await _context.ParkingRegistrations
                .AsNoTracking()
                .Include(r => r.Slot)
                .Include(r => r.Vehicle)
                .Where(r => r.VehicleId == vehicleId
                            && (r.Status == "Active" || r.Status == "CheckedIn")
                            && r.CheckOutTime == null)
                .OrderByDescending(r => r.CheckInTime)
                .FirstOrDefaultAsync();

            if (active != null)
            {
                // Cùng hàm tính phí với lúc check-out, nên số khách thấy khớp số bị thu (đã trừ vé tháng)
                var (pricePerHour, fee) = await ComputeFeeAsync(active, now);
                var coverage = await GetSubscriptionCoverageAsync(active.VehicleId, active.CheckInTime, now);
                var parkedHours = Math.Max((now - active.CheckInTime).TotalHours, 0);

                dto.IsParked = true;
                dto.RegistrationId = active.RegistrationId;
                dto.SlotCode = active.Slot?.SlotCode;
                dto.CheckInTime = active.CheckInTime;
                dto.PricePerHour = pricePerHour;
                dto.ParkedHours = Math.Round(parkedHours, 2);
                dto.CoveredHours = Math.Round(Math.Min(coverage.Covered.TotalHours, parkedHours), 2);
                dto.BillableHours = Math.Round(Math.Max(parkedHours - coverage.Covered.TotalHours, 0), 2);
                dto.EstimatedFee = fee;
            }
            else
            {
                // Không đỗ: vẫn cho biết đơn giá theo loại xe
                var priceMap = await GetActivePriceMapAsync();
                var type = vehicle.VehicleType?.Trim() ?? string.Empty;
                dto.PricePerHour = priceMap.TryGetValue(type, out var p) ? p : 10000m;
            }

            // Vé tháng đang hiệu lực (lấy ngày hết hạn xa nhất, tính cả gói gia hạn nối tiếp)
            dto.SubscriptionEndDate = await _context.CustomerSubscriptions
                .AsNoTracking()
                .Where(s => s.VehicleId == vehicleId
                            && s.Status == SubscriptionStatus.Active
                            && s.EndDate > now)
                .MaxAsync(s => (DateTime?)s.EndDate);
            dto.HasActiveSubscription = dto.SubscriptionEndDate != null;

            // Lịch sử
            dto.TotalParkings = await _context.ParkingRegistrations
                .CountAsync(r => r.VehicleId == vehicleId);

            var last = await _context.ParkingRegistrations
                .AsNoTracking()
                .Where(r => r.VehicleId == vehicleId && r.Status == "CheckedOut" && r.CheckOutTime != null)
                .OrderByDescending(r => r.CheckOutTime)
                .Select(r => new { r.CheckOutTime, Amount = r.Payments.Sum(p => (decimal?)p.Amount) ?? 0m })
                .FirstOrDefaultAsync();
            dto.LastCheckOutTime = last?.CheckOutTime;
            dto.LastAmount = last?.Amount;

            dto.TotalSpent = await _context.Payments
                .Where(p => p.Registration != null && p.Registration.VehicleId == vehicleId)
                .SumAsync(p => (decimal?)p.Amount) ?? 0m;

            return dto;
        }
    }
}
