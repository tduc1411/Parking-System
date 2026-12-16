
using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ParkingSystem.Server.Models;
using ParkingSystem.Server.Services;
using ParkingSystem.Shared.Models;

namespace ParkingSystem.Server.Hubs
{
    public partial class ParkingHub : Hub
    {
        private readonly ParkingManagementContext _context;
        private readonly ILogger<ParkingHub> _logger;
        private readonly JwtTokenService _tokens;
        private readonly IConfiguration _configuration;
        private readonly SubscriptionPaymentService _subscriptionPayments;   // Subscription & Payment
        private readonly VnPayService _vnPay;                                // Subscription & Payment

        public ParkingHub(
            ParkingManagementContext context,
            ILogger<ParkingHub> logger,
            JwtTokenService tokens,
            IConfiguration configuration,
            SubscriptionPaymentService subscriptionPayments,
            VnPayService vnPay)
        {
            _context = context;
            _logger = logger;
            _tokens = tokens;
            _configuration = configuration;
            _subscriptionPayments = subscriptionPayments;
            _vnPay = vnPay;
        }

        // Đưa kết nối của Admin/Staff vào group tương ứng (dùng cho Clients.Group("Staff"/"Admin"))
        public override async Task OnConnectedAsync()
        {
            var role = Context.User?.FindFirst(ClaimTypes.Role)?.Value;
            if (role == "Admin" || role == "Staff")
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, role);
            }

            await base.OnConnectedAsync();
        }

        /// <summary>
        /// Xác định nhân viên và ca đang trực từ JWT ở phía Server.
        /// Không nhận StaffId/ShiftId do Client truyền lên để tránh giả mạo doanh thu.
        /// </summary>
        private async Task<(Guid? StaffId, Guid? ShiftId)> ResolvePaymentCollectorAsync(DateTime paymentTime)
        {
            if (Context.User?.IsInRole("Staff") != true)
                return (null, null);

            var staffIdValue = Context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (!Guid.TryParse(staffIdValue, out var staffId))
                throw new HubException("Không xác định được tài khoản nhân viên.");

            await EnsureStaffShiftTableAsync();

            var activeShifts = await _context.StaffShifts
                .AsNoTracking()
                .Where(s => s.StaffId == staffId
                            && s.Status == "CheckedIn"
                            && s.ActualCheckIn.HasValue
                            && s.ActualCheckIn.Value <= paymentTime
                            && (!s.ActualCheckOut.HasValue || s.ActualCheckOut.Value >= paymentTime))
                .OrderByDescending(s => s.ActualCheckIn)
                .Take(2)
                .ToListAsync();

            if (activeShifts.Count == 0)
                throw new HubException("Bạn không có quyền check-out vì hiện tại không thuộc ca làm đang hoạt động của mình. Vui lòng bắt đầu ca trực trước.");

            if (activeShifts.Count > 1)
                throw new HubException("Bạn đang có nhiều ca làm chưa kết thúc. Vui lòng kiểm tra lại ca trực.");

            return (staffId, activeShifts[0].ShiftId);
        }

        /// <summary>
        /// Làm mới doanh thu ca sau khi thanh toán. Lỗi gửi SignalR không làm giao dịch đã lưu bị báo thất bại.
        /// </summary>
        private async Task NotifyShiftRevenueUpdatedSafelyAsync(Guid? staffId, Guid? shiftId)
        {
            if (!staffId.HasValue || !shiftId.HasValue)
                return;

            try
            {
                var updatedShift = await BuildSingleShiftDtoAsync(shiftId.Value);
                await Clients.User(staffId.Value.ToString()).SendAsync("OnShiftUpdated", updatedShift);
                await Clients.Group("Admin").SendAsync("OnShiftUpdated", updatedShift);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể gửi cập nhật doanh thu ca {ShiftId}", shiftId);
            }
        }

        /// <summary>
        /// Báo cho các màn hình Admin tải lại báo cáo khi có Payment mới.
        /// Không để lỗi gửi SignalR ảnh hưởng đến giao dịch đã commit.
        /// </summary>
        private async Task NotifyAdminRevenueUpdatedSafelyAsync()
        {
            try
            {
                await Clients.Group("Admin").SendAsync("OnRevenueUpdated");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể gửi sự kiện cập nhật báo cáo doanh thu Admin");
            }
        }

        private static readonly HashSet<string> ValidSlotStatuses =
            new(StringComparer.Ordinal) { "Available", "InUse", "Maintenance", "Reserved" };

        private static readonly HashSet<string> ValidReportStatuses =
            new(StringComparer.Ordinal) { "Pending", "InProgress", "Resolved", "Rejected" };

        private Task<bool> SlotHasActiveRegistrationAsync(Guid slotId) =>
            _context.ParkingRegistrations.AnyAsync(r =>
                r.SlotId == slotId && (r.Status == "Active" || r.Status == "CheckedIn"));

        /// <summary>
        /// Tính phí ở server (không tin số tiền từ client).
        /// </summary>
        private async Task<(decimal PricePerHour, decimal Total)> ComputeFeeAsync(
            ParkingSystem.Server.Models.ParkingRegistration registration, DateTime checkOutTime)
        {
            var vehicleType = registration.Vehicle?.VehicleType ?? "Xe máy";
            var price = await _context.ParkingPrices
                .FirstOrDefaultAsync(p => p.VehicleType == vehicleType && p.IsActive);
            var pricePerHour = price?.PricePerHour ?? 10000m; // giá mặc định nếu chưa cấu hình
            var hours = Math.Max((checkOutTime - registration.CheckInTime).TotalHours, 0);

            // Subscription: chỉ tính tiền phần thời gian không được vé tháng che (BR-SUB-08)
            var coverage = await GetSubscriptionCoverageAsync(
                registration.VehicleId, registration.CheckInTime, checkOutTime);
            var billableHours = Math.Max(hours - coverage.Covered.TotalHours, 0);
            return (pricePerHour, Math.Round((decimal)billableHours * pricePerHour, 0));
        }

        private async Task<Dictionary<string, decimal>> GetActivePriceMapAsync()
        {
            var prices = await _context.ParkingPrices
                .AsNoTracking()
                .Where(p => p.IsActive)
                .ToListAsync();

            var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in prices)
            {
                map[p.VehicleType.Trim()] = p.PricePerHour;
            }
            return map;
        }

        private static (decimal PricePerHour, decimal TotalAmount, bool IsEstimated, string? PaymentMethod, DateTime? PaymentDate)
            ResolveRegistrationPricing(
                ParkingSystem.Server.Models.ParkingRegistration registration,
                IReadOnlyDictionary<string, decimal> priceMap,
                DateTime now)
        {
            var vehicleType = registration.Vehicle?.VehicleType?.Trim() ?? "Xe máy";
            var pricePerHour = priceMap.TryGetValue(vehicleType, out var configured) ? configured : 10000m;

            var latestPayment = registration.Payments
                .OrderByDescending(p => p.PaymentDate)
                .FirstOrDefault();

            if (registration.Status == "CheckedOut")
            {
                var paidTotal = registration.Payments.Sum(p => p.Amount);
                return (pricePerHour, paidTotal, false, latestPayment?.PaymentMethod, latestPayment?.PaymentDate);
            }

            var hours = Math.Max((now - registration.CheckInTime).TotalHours, 0);
            var estimated = Math.Round((decimal)hours * pricePerHour, 0);
            return (pricePerHour, estimated, true, null, null);
        }
    }
}
