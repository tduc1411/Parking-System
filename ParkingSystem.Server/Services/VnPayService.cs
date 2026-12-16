using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using ParkingSystem.Server.Models;

namespace ParkingSystem.Server.Services;

public class VnPayOptions
{
    public string BaseUrl { get; set; } = "https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html";
    public string TmnCode { get; set; } = string.Empty;
    public string HashSecret { get; set; } = string.Empty;
    public string ReturnUrl { get; set; } = string.Empty;
    public string ClientResultUrl { get; set; } = string.Empty;
}

public class VnPayService
{
    private readonly VnPayOptions _options;

    public VnPayService(IOptions<VnPayOptions> options) => _options = options.Value;

    public string ClientResultUrl => _options.ClientResultUrl;

    /// <summary>Dựng URL thanh toán có chữ ký cho một giao dịch Pending.</summary>
    public string CreatePaymentUrl(PaymentTransaction txn, string clientIp)
    {
        var data = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["vnp_Version"] = "2.1.0",
            ["vnp_Command"] = "pay",
            ["vnp_TmnCode"] = _options.TmnCode,
            ["vnp_Amount"] = ((long)(txn.Amount * 100)).ToString(CultureInfo.InvariantCulture),  // VNPay tính theo đơn vị x100
            ["vnp_CurrCode"] = "VND",
            ["vnp_TxnRef"] = txn.TxnRef,
            ["vnp_OrderInfo"] = $"Thanh toan ve thang {txn.TxnRef}",   // không dấu
            ["vnp_OrderType"] = "other",
            ["vnp_Locale"] = "vn",
            ["vnp_ReturnUrl"] = _options.ReturnUrl,
            ["vnp_IpAddr"] = clientIp,
            ["vnp_CreateDate"] = txn.CreatedDate.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture),
            ["vnp_ExpireDate"] = txn.ExpiresAt.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)
        };

        var query = BuildQuery(data);
        return $"{_options.BaseUrl}?{query}&vnp_SecureHash={Sign(query)}";
    }

    /// <summary>Kiểm chữ ký trên query VNPay gửi về (dùng cho cả IPN và Return URL).</summary>
    public bool IsValidSignature(IQueryCollection query)
    {
        var received = query["vnp_SecureHash"].ToString();
        if (string.IsNullOrEmpty(received)) return false;

        var data = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in query)
        {
            if (key.StartsWith("vnp_", StringComparison.Ordinal)
                && key != "vnp_SecureHash" && key != "vnp_SecureHashType"
                && !string.IsNullOrEmpty(value))
            {
                data[key] = value.ToString();
            }
        }

        var expected = Sign(BuildQuery(data));
        // So sánh thời gian hằng: không để lộ qua thời gian chạy bao nhiêu ký tự đầu đã khớp
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected),
            Encoding.ASCII.GetBytes(received.ToLowerInvariant()));
    }

    private static string BuildQuery(SortedDictionary<string, string> data) =>
        string.Join("&", data
            .Where(kv => !string.IsNullOrEmpty(kv.Value))
            .Select(kv => $"{WebUtility.UrlEncode(kv.Key)}={WebUtility.UrlEncode(kv.Value)}"));

    private string Sign(string input)
    {
        var hash = HMACSHA512.HashData(
            Encoding.UTF8.GetBytes(_options.HashSecret),
            Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
