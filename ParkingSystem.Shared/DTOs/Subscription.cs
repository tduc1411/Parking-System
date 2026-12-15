using System.ComponentModel.DataAnnotations;
using System.Runtime.InteropServices;
namespace ParkingSystem.Shared.DTOs;
// ===== Hằng số trạng thái: một chỗ duy nhất =====
public static class SubscriptionStatus
{
    public const string PendingPayment = "PendingPayment";
    public const string Active = "Active";
    public const string Expired = "Expired";
    public const string Cancelled = "Cancelled";
}
public static class PaymentTxnStatus
{
    public const string Pending = "Pending";
    public const string Success = "Success";
    public const string Failed = "Failed";
    public const string Expired = "Expired";
}
public static class PaymentProvider
{
    public const string Counter = "Counter"; // thu tại quầy
    public const string VNPay = "VNPay";
}
// ===== Kết quả chung =====
public class ServiceResult<T>
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public T? Data { get; set; }
    public static ServiceResult<T> Ok(T data, string message = "") => new() { Success = true, Data = data, Message = message };
    public static ServiceResult<T> Fail(string message) =>
    new() { Success = false, Message = message };
}
// ===== Gói (Admin quản lý) =====
public class SubscriptionPlanDto
{
    public Guid PlanId { get; set; }
    public string PlanName { get; set; } = string.Empty;
    public string VehicleType { get; set; } = string.Empty;
    public int DurationDays { get; set; }
    public decimal Price { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedDate { get; set; }
    public DateTime? UpdatedDate { get; set; }
    public string PriceDisplay => $"{Price:N0} đ";
    public string StatusDisplay => IsActive ? "Đang bán" : "Ngừng bán";
}
public class UpsertPlanRequest
{
    public Guid? PlanId { get; set; } // null = tạo mới
    [Required(ErrorMessage = "Nhập tên gói")]
    [StringLength(100)]
    public string PlanName { get; set; } = string.Empty;
    [Required(ErrorMessage = "Chọn loại xe")]
    public string VehicleType { get; set; } = string.Empty;
    [Range(1, 366, ErrorMessage = "Thời hạn từ 1 đến 366 ngày")]
    public int DurationDays { get; set; } = 30;
    [Range(typeof(decimal), "1000", "99999999", ErrorMessage = "Giá từ 1.000 đến 99.999.999")]
    public decimal Price { get; set; }
    [StringLength(500)]
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
}
// ===== Gói đã mua =====
public class CustomerSubscriptionDto
{
    public Guid SubscriptionId { get; set; }
    public Guid CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public Guid VehicleId { get; set; }
    public string PlateNumber { get; set; } = string.Empty;
    public string VehicleType { get; set; } = string.Empty;
    public Guid PlanId { get; set; }
    public string PlanName { get; set; } = string.Empty;
    public decimal PricePaid { get; set; }
    public int DurationDays { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime CreatedDate { get; set; }
    // Giao dịch đang chờ (nếu có) để khách bấm "Thanh toán tiếp"
    public string? PendingTxnRef { get; set; }
    public string? PendingProvider { get; set; }
    public DateTime? PendingExpiresAt { get; set; }
    public string StatusDisplay => Status switch
    {
        SubscriptionStatus.PendingPayment => "Chờ thanh toán",
        SubscriptionStatus.Active => "Đang hiệu lực",
        SubscriptionStatus.Expired => "Hết hạn",
        SubscriptionStatus.Cancelled => "Đã hủy",
        _ => Status
    };
}
// ===== Mua gói =====
public class PurchaseSubscriptionRequest
{
    // Tên "CustomerId" để HubAuthorizationFilter tự kiểm khách chỉ mua cho chính mình
    public Guid CustomerId { get; set; }
    public Guid VehicleId { get; set; }
    public Guid PlanId { get; set; }
    public string Provider { get; set; } = PaymentProvider.Counter;
}
public class PurchaseSubscriptionResult
{
    public CustomerSubscriptionDto Subscription { get; set; } = new();
    public string TxnRef { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public string? PaymentUrl { get; set; } // chỉ có khi Provider = VNPay (Bước 10)
}
// ===== Nhân viên xác nhận đã thu tiền tại quầy =====
public class ConfirmCounterPaymentRequest
{
    public Guid SubscriptionId { get; set; }
    public string PaymentMethod { get; set; } = "Cash";
}