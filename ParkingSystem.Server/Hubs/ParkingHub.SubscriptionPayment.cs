using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ParkingSystem.Shared.DTOs;

namespace ParkingSystem.Server.Hubs
{
    public partial class ParkingHub
    {
        private static readonly HashSet<string> CounterPaymentMethods =
            new(StringComparer.Ordinal) { "Cash", "Transfer", "Card" };

        // ============ KHÁCH ============

        public async Task<ServiceResult<PurchaseSubscriptionResult>> PurchaseSubscription(PurchaseSubscriptionRequest request)
        {
            var created = await _subscriptionPayments.CreatePendingAsync(request);
            if (!created.Success || created.Data == null)
                return ServiceResult<PurchaseSubscriptionResult>.Fail(created.Message);

            var txn = created.Data;
            var sub = await SubscriptionQuery().FirstAsync(s => s.SubscriptionId == txn.SubscriptionId);

            var result = new PurchaseSubscriptionResult
            {
                Subscription = ToSubscriptionDto(sub),
                TxnRef = txn.TxnRef,
                ExpiresAt = txn.ExpiresAt,
                PaymentUrl = txn.Provider == PaymentProvider.VNPay ? _vnPay.CreatePaymentUrl(txn, ClientIp()) : null
            };

            var msg = request.Provider == PaymentProvider.Counter
                ? $"Đã giữ gói. Vui lòng thanh toán tại quầy trước {txn.ExpiresAt:HH:mm}."
                : "Đang chuyển sang cổng thanh toán...";
            return ServiceResult<PurchaseSubscriptionResult>.Ok(result, msg);
        }

        public async Task<List<CustomerSubscriptionDto>> GetMySubscriptions(Guid customerId)
        {
            var list = await SubscriptionQuery()
                .Where(s => s.CustomerId == customerId)
                .OrderByDescending(s => s.CreatedDate)
                .ToListAsync();
            return list.Select(ToSubscriptionDto).ToList();
        }

        public Task<ServiceResult<bool>> CancelMyPendingSubscription(Guid customerId, Guid subscriptionId) =>
            _subscriptionPayments.CancelPendingAsync(subscriptionId, customerId);

        // ============ NHÂN VIÊN / ADMIN ============

        /// <summary>Tìm gói chờ thu tiền theo biển số hoặc số điện thoại.</summary>
        public async Task<List<CustomerSubscriptionDto>> FindPendingSubscriptions(string? keyword)
        {
            var query = SubscriptionQuery().Where(s => s.Status == SubscriptionStatus.PendingPayment);
            if (!string.IsNullOrWhiteSpace(keyword))
            {
                var k = keyword.Trim();
                query = query.Where(s => s.Vehicle.PlateNumber.Contains(k) || s.Customer.Phone.Contains(k));
            }
            var list = await query.OrderBy(s => s.CreatedDate).Take(50).ToListAsync();
            return list.Select(ToSubscriptionDto).ToList();
        }

        public async Task<ServiceResult<bool>> ConfirmCounterPayment(ConfirmCounterPaymentRequest request)
        {
            if (!CounterPaymentMethods.Contains(request.PaymentMethod))
                return ServiceResult<bool>.Fail("Phương thức thu tiền không hợp lệ");

            // BR-PAY-01: Staff phải đang trong ca; Admin thì không gắn ca. Ném HubException nếu sai.
            var (staffId, shiftId) = await ResolvePaymentCollectorAsync(DateTime.Now);

            // Chỉ thu tại quầy cho giao dịch Counter: tránh khách vừa trả VNPay vừa trả tiền mặt
            var txn = await _context.PaymentTransactions
                .AsNoTracking()
                .Where(t => t.SubscriptionId == request.SubscriptionId
                            && t.Status == PaymentTxnStatus.Pending
                            && t.Provider == PaymentProvider.Counter)
                .OrderByDescending(t => t.CreatedDate)
                .FirstOrDefaultAsync();
            if (txn == null)
                return ServiceResult<bool>.Fail("Gói này không có giao dịch chờ thu tại quầy");

            var result = await _subscriptionPayments.MarkSuccessAsync(
                txn.TxnRef, txn.Amount, request.PaymentMethod, staffId, shiftId);

            if (result.Success)
                await NotifyShiftRevenueUpdatedSafelyAsync(staffId, shiftId);

            return result;
        }

        // ============ VNPAY ============

        private string ClientIp()
        {
            var ip = Context.GetHttpContext()?.Connection.RemoteIpAddress;
            if (ip == null || System.Net.IPAddress.IsLoopback(ip)) return "127.0.0.1";
            return ip.MapToIPv4().ToString();
        }

        public async Task<ServiceResult<string>> CreateVnPayPaymentUrl(Guid customerId, Guid subscriptionId)
        {
            var r = await _subscriptionPayments.CreateVnPayRetryAsync(subscriptionId, customerId);
            if (!r.Success || r.Data == null) return ServiceResult<string>.Fail(r.Message);
            return ServiceResult<string>.Ok(_vnPay.CreatePaymentUrl(r.Data, ClientIp()));
        }
    }
}
