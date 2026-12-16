using System.Text.Json;
using ParkingSystem.Server.Services;
using ParkingSystem.Shared.DTOs;

namespace ParkingSystem.Server.Endpoints;

public static class VnPayEndpoints
{
    // VNPay đọc đúng tên "RspCode" và "Message"; mặc định ASP.NET Core đổi thành camelCase (rspCode)
    private static readonly JsonSerializerOptions IpnJson = new() { PropertyNamingPolicy = null };

    public static void MapVnPayEndpoints(this WebApplication app)
    {
        app.MapGet("/payment/vnpay-ipn", HandleIpnAsync);
        app.MapGet("/payment/vnpay-return", HandleReturnAsync);
    }

    // Server VNPay gọi. Phải trả JSON { RspCode, Message } đúng đặc tả.
    private static async Task<IResult> HandleIpnAsync(
        HttpRequest request, VnPayService vnPay, SubscriptionPaymentService payments,
        ILogger<VnPayService> logger)
    {
        try
        {
            if (!vnPay.IsValidSignature(request.Query))
                return Results.Json(new { RspCode = "97", Message = "Invalid signature" }, IpnJson);

            var (code, message) = await ProcessAsync(request.Query, payments);
            return Results.Json(new { RspCode = code, Message = message }, IpnJson);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "VNPay IPN error");
            return Results.Json(new { RspCode = "99", Message = "Unknown error" }, IpnJson);
        }
    }

    // Trình duyệt của khách quay về. Khi chạy localhost, IPN không tới được, nên đây cũng xử lý (idempotent).
    private static async Task<IResult> HandleReturnAsync(
        HttpRequest request, VnPayService vnPay, SubscriptionPaymentService payments)
    {
        var txnRef = request.Query["vnp_TxnRef"].ToString();
        var status = "invalid";

        if (vnPay.IsValidSignature(request.Query))
        {
            await ProcessAsync(request.Query, payments);
            var txn = await payments.FindTransactionAsync(txnRef);
            status = txn?.Status == PaymentTxnStatus.Success ? "success" : "failed";
        }

        return Results.Redirect(
            $"{vnPay.ClientResultUrl}?status={status}&txnRef={Uri.EscapeDataString(txnRef)}");
    }

    // Dùng chung cho IPN và Return. Mã trả về theo đặc tả IPN của VNPay.
    private static async Task<(string Code, string Message)> ProcessAsync(
        IQueryCollection q, SubscriptionPaymentService payments)
    {
        var txnRef = q["vnp_TxnRef"].ToString();
        var txn = await payments.FindTransactionAsync(txnRef);
        if (txn == null) return ("01", "Order not found");

        if (!long.TryParse(q["vnp_Amount"], out var amountX100) || amountX100 / 100m != txn.Amount)
            return ("04", "Invalid amount");

        if (txn.Status != PaymentTxnStatus.Pending)
            return ("02", "Order already confirmed");

        var paid = q["vnp_ResponseCode"] == "00" && q["vnp_TransactionStatus"] == "00";
        if (paid)
        {
            await payments.MarkSuccessAsync(
                txnRef, txn.Amount, PaymentProvider.VNPay,
                collectedByStaffId: null, shiftId: null,              // BR-PAY-02: không gắn ca
                providerTxnNo: q["vnp_TransactionNo"], responseCode: q["vnp_ResponseCode"]);
        }
        else
        {
            await payments.MarkFailedAsync(txnRef, q["vnp_ResponseCode"]);
        }
        return ("00", "Confirm Success");
    }
}
