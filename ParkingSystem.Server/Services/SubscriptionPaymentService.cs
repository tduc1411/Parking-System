using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ParkingSystem.Server.Hubs;
using ParkingSystem.Server.Models;
using ParkingSystem.Shared.DTOs;

namespace ParkingSystem.Server.Services;

/// <summary>
/// Mọi chuyển trạng thái của gói và giao dịch thanh toán đi qua đây.
/// Dùng chung cho: ParkingHub (khách mua, nhân viên thu), endpoint VNPay, BackgroundService.
/// Thứ tự khóa thống nhất: PaymentTransaction trước, CustomerSubscription sau.
/// </summary>
public class SubscriptionPaymentService
{
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(15);

    private readonly ParkingManagementContext _context;
    private readonly IHubContext<ParkingHub> _hub;
    private readonly ILogger<SubscriptionPaymentService> _logger;

    public SubscriptionPaymentService(
        ParkingManagementContext context,
        IHubContext<ParkingHub> hub,
        ILogger<SubscriptionPaymentService> logger)
    {
        _context = context;
        _hub = hub;
        _logger = logger;
    }

    // Mã gửi cho cổng thanh toán: chỉ chữ số. UNIQUE ở database chặn trường hợp trùng hiếm hoi.
    private static string NewTxnRef() =>
        DateTime.Now.ToString("yyMMddHHmmss") + Random.Shared.Next(100000, 999999);

    // ===== 1. Tạo gói chờ thanh toán + giao dịch Pending =====
    public async Task<ServiceResult<PaymentTransaction>> CreatePendingAsync(PurchaseSubscriptionRequest req)
    {
        static ServiceResult<PaymentTransaction> Fail(string m) => ServiceResult<PaymentTransaction>.Fail(m);

        if (req.Provider != PaymentProvider.Counter && req.Provider != PaymentProvider.VNPay)
            return Fail("Phương thức thanh toán không hợp lệ");

        var customer = await _context.Customers.FindAsync(req.CustomerId);
        if (customer == null || customer.IsDeleted)
            return Fail("Tài khoản không hợp lệ");

        // BR-SUB-01: filter chỉ kiểm CustomerId, xe phải tự kiểm ở đây
        var vehicle = await _context.Vehicles.FirstOrDefaultAsync(v => v.VehicleId == req.VehicleId);
        if (vehicle == null || vehicle.CustomerId != req.CustomerId)
            return Fail("Xe không thuộc tài khoản của bạn");

        var plan = await _context.SubscriptionPlans
            .FirstOrDefaultAsync(p => p.PlanId == req.PlanId && p.IsActive);
        if (plan == null)
            return Fail("Gói không tồn tại hoặc đã ngừng bán");

        // BR-SUB-02
        if (!string.Equals(plan.VehicleType.Trim(), vehicle.VehicleType?.Trim(), StringComparison.OrdinalIgnoreCase))
            return Fail($"Gói này dành cho {plan.VehicleType}, xe của bạn là {vehicle.VehicleType}");

        // BR-SUB-03 (lớp C#; lớp database là UX_CustomerSubscription_OnePending)
        var hasPending = await _context.CustomerSubscriptions.AnyAsync(s =>
            s.VehicleId == vehicle.VehicleId && s.Status == SubscriptionStatus.PendingPayment);
        if (hasPending)
            return Fail("Xe này đang có một gói chờ thanh toán. Hãy thanh toán hoặc hủy gói đó trước.");

        var now = DateTime.Now;
        var sub = new CustomerSubscription
        {
            SubscriptionId = Guid.NewGuid(),
            CustomerId = req.CustomerId,
            VehicleId = vehicle.VehicleId,
            PlanId = plan.PlanId,
            PricePaid = plan.Price,              // BR-SUB-05: snapshot, không lấy từ client
            DurationDays = plan.DurationDays,
            Status = SubscriptionStatus.PendingPayment,
            CreatedDate = now
        };
        var txn = new PaymentTransaction
        {
            TransactionId = Guid.NewGuid(),
            TxnRef = NewTxnRef(),
            SubscriptionId = sub.SubscriptionId,
            Amount = plan.Price,
            Provider = req.Provider,
            Status = PaymentTxnStatus.Pending,
            CreatedDate = now,
            ExpiresAt = now.Add(PendingLifetime)
        };

        _context.CustomerSubscriptions.Add(sub);
        _context.PaymentTransactions.Add(txn);
        try
        {
            await _context.SaveChangesAsync();   // hai INSERT trong một transaction ngầm
        }
        catch (DbUpdateException ex)
        {
            // Hai yêu cầu cùng lúc: chỉ mục unique ở database chặn cái thứ hai
            _logger.LogWarning(ex, "Không tạo được gói chờ cho xe {VehicleId}", vehicle.VehicleId);
            return Fail("Xe này vừa có một gói chờ thanh toán khác");
        }

        await NotifyAsync(sub.SubscriptionId);
        return ServiceResult<PaymentTransaction>.Ok(txn);
    }

    // ===== 2. Thanh toán thành công: idempotent, dùng chung cho quầy và VNPay =====
    public async Task<ServiceResult<bool>> MarkSuccessAsync(
        string txnRef, decimal paidAmount, string paymentMethod,
        Guid? collectedByStaffId, Guid? shiftId,
        string? providerTxnNo = null, string? responseCode = null)
    {
        static ServiceResult<bool> Fail(string m) => ServiceResult<bool>.Fail(m);

        var now = DateTime.Now;
        await using var tx = await _context.Database.BeginTransactionAsync();

        var txn = await _context.PaymentTransactions
            .Include(t => t.Subscription)
            .FirstOrDefaultAsync(t => t.TxnRef == txnRef);
        if (txn == null) return Fail("Không tìm thấy giao dịch");

        // Lớp 1 của idempotency
        if (txn.Status == PaymentTxnStatus.Success)
            return ServiceResult<bool>.Ok(true, "Giao dịch đã được xác nhận trước đó");

        if (txn.Amount != paidAmount)
            return Fail("Số tiền thanh toán không khớp với giao dịch");

        // Lớp 2: Pending -> Success, chỉ một người thắng
        var won = await _context.PaymentTransactions
            .Where(t => t.TransactionId == txn.TransactionId && t.Status == PaymentTxnStatus.Pending)
            .ExecuteUpdateAsync(u => u
                .SetProperty(t => t.Status, PaymentTxnStatus.Success)
                .SetProperty(t => t.CompletedDate, now)
                .SetProperty(t => t.ProviderTxnNo, providerTxnNo)
                .SetProperty(t => t.ResponseCode, responseCode));

        if (won == 0)
        {
            var current = await _context.PaymentTransactions
                .Where(t => t.TransactionId == txn.TransactionId)
                .Select(t => t.Status)
                .FirstAsync();
            return current == PaymentTxnStatus.Success
                ? ServiceResult<bool>.Ok(true, "Giao dịch đã được xác nhận trước đó")
                : Fail("Giao dịch đã hết hạn hoặc đã bị hủy");
        }

        // BR-SUB-04: nối tiếp gói đang hiệu lực của cùng xe, nếu có
        var sub = txn.Subscription;
        var latestEnd = await _context.CustomerSubscriptions
            .Where(s => s.VehicleId == sub.VehicleId
                        && s.Status == SubscriptionStatus.Active
                        && s.EndDate > now)
            .MaxAsync(s => (DateTime?)s.EndDate);
        var start = latestEnd ?? now;
        var end = start.AddDays(sub.DurationDays);

        var activated = await _context.CustomerSubscriptions
            .Where(s => s.SubscriptionId == sub.SubscriptionId && s.Status == SubscriptionStatus.PendingPayment)
            .ExecuteUpdateAsync(u => u
                .SetProperty(s => s.Status, SubscriptionStatus.Active)
                .SetProperty(s => s.StartDate, start)
                .SetProperty(s => s.EndDate, end)
                .SetProperty(s => s.ActivatedDate, now));

        if (activated == 0)
        {
            // Gói đã bị hủy trong lúc khách đang trả tiền: không ghi gì, để lại dấu vết cho Admin hoàn tiền
            _logger.LogWarning("Đã nhận tiền cho giao dịch {TxnRef} nhưng gói không còn chờ thanh toán", txnRef);
            return Fail("Gói không còn ở trạng thái chờ thanh toán");
        }

        // Exclusive arc: tiền mua gói có SubscriptionId, không có RegistrationId
        _context.Payments.Add(new Payment
        {
            PaymentId = Guid.NewGuid(),
            RegistrationId = null,
            SubscriptionId = sub.SubscriptionId,
            Amount = txn.Amount,
            PaymentMethod = paymentMethod,
            PaymentDate = now,
            CollectedByStaffId = collectedByStaffId,
            ShiftId = shiftId
        });
        await _context.SaveChangesAsync();
        await tx.CommitAsync();

        await NotifyAsync(sub.SubscriptionId);   // gửi SAU khi commit
        try
        {
            await _hub.Clients.Group("Admin").SendAsync("OnRevenueUpdated");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không thể gửi cập nhật doanh thu sau thanh toán gói {SubscriptionId}", sub.SubscriptionId);
        }
        return ServiceResult<bool>.Ok(true, $"Gói đã kích hoạt đến {end:dd/MM/yyyy HH:mm}");
    }

    // ===== 3. Khách hủy gói đang chờ =====
    public async Task<ServiceResult<bool>> CancelPendingAsync(Guid subscriptionId, Guid customerId)
    {
        var now = DateTime.Now;
        await using var tx = await _context.Database.BeginTransactionAsync();

        // Cùng thứ tự khóa với MarkSuccessAsync: giao dịch trước, gói sau
        await _context.PaymentTransactions
            .Where(t => t.SubscriptionId == subscriptionId && t.Status == PaymentTxnStatus.Pending)
            .ExecuteUpdateAsync(u => u
                .SetProperty(t => t.Status, PaymentTxnStatus.Failed)
                .SetProperty(t => t.CompletedDate, now));

        var changed = await _context.CustomerSubscriptions
            .Where(s => s.SubscriptionId == subscriptionId
                        && s.CustomerId == customerId
                        && s.Status == SubscriptionStatus.PendingPayment)
            .ExecuteUpdateAsync(u => u
                .SetProperty(s => s.Status, SubscriptionStatus.Cancelled)
                .SetProperty(s => s.CancelledDate, now));

        if (changed == 0)
            return ServiceResult<bool>.Fail("Gói không còn ở trạng thái chờ thanh toán");   // rollback khi dispose

        await tx.CommitAsync();
        await NotifyAsync(subscriptionId);
        return ServiceResult<bool>.Ok(true, "Đã hủy gói");
    }

    // Chỉ gửi id; client tự gọi lại hàm có kiểm quyền để lấy chi tiết
    private async Task NotifyAsync(Guid subscriptionId)
    {
        try
        {
            await _hub.Clients.All.SendAsync("OnSubscriptionChanged", subscriptionId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không gửi được OnSubscriptionChanged {Id}", subscriptionId);
        }
    }

    // ===== 4. Bảo trì định kỳ (gọi từ SubscriptionMaintenanceService) =====
    public async Task<(int ExpiredTxns, int CancelledSubs, int ExpiredSubs)> RunMaintenanceAsync(
        DateTime now, CancellationToken ct)
    {
        // a) Giao dịch treo quá hạn
        var expiredTxns = await _context.PaymentTransactions
            .Where(t => t.Status == PaymentTxnStatus.Pending && t.ExpiresAt <= now)
            .ExecuteUpdateAsync(u => u
                .SetProperty(t => t.Status, PaymentTxnStatus.Expired)
                .SetProperty(t => t.CompletedDate, now), ct);

        // b) Gói chờ đã quá 15 phút và không còn giao dịch nào đang chờ
        //    (trong 15 phút khách vẫn được thử lại VNPay sau một lần thất bại)
        var deadline = now - PendingLifetime;
        var staleIds = await _context.CustomerSubscriptions
            .Where(s => s.Status == SubscriptionStatus.PendingPayment
                        && s.CreatedDate <= deadline
                        && !s.PaymentTransactions.Any(t => t.Status == PaymentTxnStatus.Pending))
            .Select(s => s.SubscriptionId)
            .ToListAsync(ct);

        var cancelledSubs = staleIds.Count == 0 ? 0 : await _context.CustomerSubscriptions
            .Where(s => staleIds.Contains(s.SubscriptionId) && s.Status == SubscriptionStatus.PendingPayment)
            .ExecuteUpdateAsync(u => u
                .SetProperty(s => s.Status, SubscriptionStatus.Cancelled)
                .SetProperty(s => s.CancelledDate, now)
                .SetProperty(s => s.Note, "Quá hạn thanh toán"), ct);

        // c) Gói đã qua EndDate
        var endedIds = await _context.CustomerSubscriptions
            .Where(s => s.Status == SubscriptionStatus.Active && s.EndDate <= now)
            .Select(s => s.SubscriptionId)
            .ToListAsync(ct);

        var expiredSubs = endedIds.Count == 0 ? 0 : await _context.CustomerSubscriptions
            .Where(s => endedIds.Contains(s.SubscriptionId) && s.Status == SubscriptionStatus.Active)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, SubscriptionStatus.Expired), ct);

        foreach (var id in staleIds.Concat(endedIds))
            await NotifyAsync(id);

        return (expiredTxns, cancelledSubs, expiredSubs);
    }

    // ===== 5. Dành cho VNPay =====
    public Task<PaymentTransaction?> FindTransactionAsync(string txnRef) =>
        _context.PaymentTransactions.AsNoTracking().FirstOrDefaultAsync(t => t.TxnRef == txnRef);

    /// <summary>VNPay báo thất bại. Gói vẫn chờ, khách được thử lại trong hạn 15 phút.</summary>
    public async Task MarkFailedAsync(string txnRef, string? responseCode)
    {
        var now = DateTime.Now;
        var txn = await FindTransactionAsync(txnRef);
        if (txn == null) return;

        var changed = await _context.PaymentTransactions
            .Where(t => t.TransactionId == txn.TransactionId && t.Status == PaymentTxnStatus.Pending)
            .ExecuteUpdateAsync(u => u
                .SetProperty(t => t.Status, PaymentTxnStatus.Failed)
                .SetProperty(t => t.CompletedDate, now)
                .SetProperty(t => t.ResponseCode, responseCode));

        if (changed > 0) await NotifyAsync(txn.SubscriptionId);
    }

    /// <summary>Khách bấm "Thanh toán VNPay" lại cho gói đang chờ: giao dịch cũ thành Failed, tạo giao dịch mới cùng hạn chót.</summary>
    public async Task<ServiceResult<PaymentTransaction>> CreateVnPayRetryAsync(Guid subscriptionId, Guid customerId)
    {
        var now = DateTime.Now;
        var sub = await _context.CustomerSubscriptions.AsNoTracking().FirstOrDefaultAsync(s =>
            s.SubscriptionId == subscriptionId && s.CustomerId == customerId
            && s.Status == SubscriptionStatus.PendingPayment);
        if (sub == null)
            return ServiceResult<PaymentTransaction>.Fail("Gói không còn chờ thanh toán");

        var deadline = sub.CreatedDate.Add(PendingLifetime);   // không gia hạn thêm khi thử lại
        if (deadline <= now.AddMinutes(1))
            return ServiceResult<PaymentTransaction>.Fail("Đã quá hạn thanh toán, hãy mua lại gói");

        await using var tx = await _context.Database.BeginTransactionAsync();
        await _context.PaymentTransactions
            .Where(t => t.SubscriptionId == subscriptionId && t.Status == PaymentTxnStatus.Pending)
            .ExecuteUpdateAsync(u => u
                .SetProperty(t => t.Status, PaymentTxnStatus.Failed)
                .SetProperty(t => t.CompletedDate, now));

        var txn = new PaymentTransaction
        {
            TransactionId = Guid.NewGuid(),
            TxnRef = NewTxnRef(),
            SubscriptionId = subscriptionId,
            Amount = sub.PricePaid,
            Provider = PaymentProvider.VNPay,
            Status = PaymentTxnStatus.Pending,
            CreatedDate = now,
            ExpiresAt = deadline
        };
        _context.PaymentTransactions.Add(txn);
        await _context.SaveChangesAsync();
        await tx.CommitAsync();
        return ServiceResult<PaymentTransaction>.Ok(txn);
    }
}
