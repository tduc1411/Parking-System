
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

        public ParkingHub(
            ParkingManagementContext context,
            ILogger<ParkingHub> logger,
            JwtTokenService tokens,
            IConfiguration configuration)
        {
            _context = context;
            _logger = logger;
            _tokens = tokens;
            _configuration = configuration;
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
            return (pricePerHour, Math.Round((decimal)hours * pricePerHour, 0));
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
