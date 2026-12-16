using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ParkingSystem.Server.Models;
using ParkingSystem.Shared.DTOs;

namespace ParkingSystem.Server.Hubs
{
    public partial class ParkingHub
    {
        // ============ GÓI: XEM ============

        /// <summary>Admin: mọi gói, kể cả đã tắt.</summary>
        public async Task<List<SubscriptionPlanDto>> GetAllPlansAdmin()
        {
            var plans = await _context.SubscriptionPlans
                .AsNoTracking()
                .OrderByDescending(p => p.IsActive)
                .ThenBy(p => p.VehicleType)
                .ThenBy(p => p.DurationDays)
                .ToListAsync();
            return plans.Select(ToPlanDto).ToList();
        }

        /// <summary>Mọi vai trò: chỉ gói đang bán (trang mua gói của khách).</summary>
        public async Task<List<SubscriptionPlanDto>> GetActivePlans()
        {
            var plans = await _context.SubscriptionPlans
                .AsNoTracking()
                .Where(p => p.IsActive)
                .OrderBy(p => p.VehicleType)
                .ThenBy(p => p.DurationDays)
                .ToListAsync();
            return plans.Select(ToPlanDto).ToList();
        }

        // ============ GÓI: THÊM / SỬA / BẬT-TẮT (ADMIN) ============

        public async Task<ServiceResult<SubscriptionPlanDto>> UpsertPlan(UpsertPlanRequest request)
        {
            static ServiceResult<SubscriptionPlanDto> Fail(string m) => ServiceResult<SubscriptionPlanDto>.Fail(m);

            try
            {
                _logger.LogInformation("Admin upserting plan {Name}", request.PlanName);

                var name = request.PlanName?.Trim() ?? string.Empty;
                var type = request.VehicleType?.Trim() ?? string.Empty;

                // Kiểm lại ở server: Data Annotations chỉ chạy trên form của client
                if (name.Length == 0) return Fail("Nhập tên gói");
                if (request.DurationDays < 1 || request.DurationDays > 366) return Fail("Thời hạn từ 1 đến 366 ngày");
                if (request.Price < 1000) return Fail("Giá gói tối thiểu 1.000 đ");
                if (!await _context.ParkingPrices.AnyAsync(p => p.VehicleType == type))
                    return Fail($"Loại xe '{type}' chưa có trong bảng giá gửi xe");

                SubscriptionPlan? plan;
                if (request.PlanId.HasValue)
                {
                    plan = await _context.SubscriptionPlans.FindAsync(request.PlanId.Value);
                    if (plan == null) return Fail("Không tìm thấy gói");
                    plan.UpdatedDate = DateTime.Now;
                }
                else
                {
                    plan = new SubscriptionPlan { PlanId = Guid.NewGuid(), CreatedDate = DateTime.Now };
                    _context.SubscriptionPlans.Add(plan);
                }

                plan.PlanName = name;
                plan.VehicleType = type;
                plan.DurationDays = request.DurationDays;
                plan.Price = Math.Round(request.Price, 0);   // VND không có số lẻ, giống ComputeFeeAsync
                plan.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
                plan.IsActive = request.IsActive;

                await _context.SaveChangesAsync();

                var dto = ToPlanDto(plan);
                await Clients.All.SendAsync("OnPlanUpdated", dto);
                return ServiceResult<SubscriptionPlanDto>.Ok(dto,
                    request.PlanId.HasValue ? "Đã cập nhật gói" : "Đã thêm gói");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error upserting plan");
                return Fail($"Lỗi server: {ex.Message}");
            }
        }

        public async Task<ServiceResult<SubscriptionPlanDto>> TogglePlanStatus(Guid planId)
        {
            var plan = await _context.SubscriptionPlans.FindAsync(planId);
            if (plan == null) return ServiceResult<SubscriptionPlanDto>.Fail("Không tìm thấy gói");

            plan.IsActive = !plan.IsActive;          // BR-SUB-10: gói đã bán không bị ảnh hưởng
            plan.UpdatedDate = DateTime.Now;
            await _context.SaveChangesAsync();

            var dto = ToPlanDto(plan);
            await Clients.All.SendAsync("OnPlanUpdated", dto);
            return ServiceResult<SubscriptionPlanDto>.Ok(dto, plan.IsActive ? "Đã mở bán gói" : "Đã ngừng bán gói");
        }

        // ============ GÓI ĐÃ BÁN (ADMIN) ============

        public async Task<List<CustomerSubscriptionDto>> GetAllSubscriptionsAdmin(string? status)
        {
            var query = SubscriptionQuery();
            if (!string.IsNullOrWhiteSpace(status))
                query = query.Where(s => s.Status == status);

            var list = await query
                .OrderByDescending(s => s.CreatedDate)
                .Take(500)
                .ToListAsync();
            return list.Select(ToSubscriptionDto).ToList();
        }

        public async Task<ServiceResult<bool>> CancelSubscriptionAdmin(Guid subscriptionId, string? reason)
        {
            var now = DateTime.Now;

            // Chuyển trạng thái nguyên tử: chỉ hủy khi đang PendingPayment hoặc Active
            var changed = await _context.CustomerSubscriptions
                .Where(s => s.SubscriptionId == subscriptionId &&
                            (s.Status == SubscriptionStatus.PendingPayment || s.Status == SubscriptionStatus.Active))
                .ExecuteUpdateAsync(u => u
                    .SetProperty(s => s.Status, SubscriptionStatus.Cancelled)
                    .SetProperty(s => s.CancelledDate, now)
                    .SetProperty(s => s.Note, reason));

            if (changed == 0)
                return ServiceResult<bool>.Fail("Gói đã hết hạn hoặc đã hủy trước đó");

            // Giao dịch còn treo của gói này cũng kết thúc
            await _context.PaymentTransactions
                .Where(t => t.SubscriptionId == subscriptionId && t.Status == PaymentTxnStatus.Pending)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(t => t.Status, PaymentTxnStatus.Failed)
                    .SetProperty(t => t.CompletedDate, now));

            await Clients.All.SendAsync("OnSubscriptionChanged", subscriptionId);
            return ServiceResult<bool>.Ok(true, "Đã hủy gói");
        }

        // ============ HỖ TRỢ (private: client không gọi được) ============

        private IQueryable<CustomerSubscription> SubscriptionQuery() =>
            _context.CustomerSubscriptions
                .AsNoTracking()
                .Include(s => s.Customer)
                .Include(s => s.Vehicle)
                .Include(s => s.Plan)
                .Include(s => s.PaymentTransactions.Where(t => t.Status == PaymentTxnStatus.Pending));

        private static SubscriptionPlanDto ToPlanDto(SubscriptionPlan p) => new()
        {
            PlanId = p.PlanId,
            PlanName = p.PlanName,
            VehicleType = p.VehicleType,
            DurationDays = p.DurationDays,
            Price = p.Price,
            Description = p.Description,
            IsActive = p.IsActive,
            CreatedDate = p.CreatedDate,
            UpdatedDate = p.UpdatedDate
        };

        private static CustomerSubscriptionDto ToSubscriptionDto(CustomerSubscription s)
        {
            var pending = s.PaymentTransactions
                .Where(t => t.Status == PaymentTxnStatus.Pending)
                .OrderByDescending(t => t.CreatedDate)
                .FirstOrDefault();

            return new CustomerSubscriptionDto
            {
                SubscriptionId = s.SubscriptionId,
                CustomerId = s.CustomerId,
                CustomerName = s.Customer?.FullName ?? string.Empty,
                VehicleId = s.VehicleId,
                PlateNumber = s.Vehicle?.PlateNumber ?? string.Empty,
                VehicleType = s.Vehicle?.VehicleType ?? s.Plan?.VehicleType ?? string.Empty,
                PlanId = s.PlanId,
                PlanName = s.Plan?.PlanName ?? string.Empty,
                PricePaid = s.PricePaid,
                DurationDays = s.DurationDays,
                StartDate = s.StartDate,
                EndDate = s.EndDate,
                Status = s.Status,
                CreatedDate = s.CreatedDate,
                PendingTxnRef = pending?.TxnRef,
                PendingProvider = pending?.Provider,
                PendingExpiresAt = pending?.ExpiresAt
            };
        }
    }
}
