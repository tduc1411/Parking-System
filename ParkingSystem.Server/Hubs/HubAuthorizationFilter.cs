using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ParkingSystem.Server.Models;

namespace ParkingSystem.Server.Hubs;

/// <summary>
/// Kiểm tra đăng nhập, vai trò và quyền sở hữu dữ liệu cho mọi hàm của ParkingHub.
/// Hàm không có trong bảng vai trò: chỉ cần đã đăng nhập.
/// </summary>
public class HubAuthorizationFilter : IHubFilter
{
    private const string Admin = "Admin";
    private const string Staff = "Staff";
    private const string Customer = "Customer";

    private static readonly HashSet<string> Anonymous = new(StringComparer.Ordinal)
    {
        "Login", "RegisterCustomer"
    };

    private static readonly Dictionary<string, string[]> RolesByMethod = Build();

    private static Dictionary<string, string[]> Build()
    {
        var d = new Dictionary<string, string[]>(StringComparer.Ordinal);
        void Set(string[] roles, params string[] methods)
        {
            foreach (var m in methods) d[m] = roles;
        }

        // Chỉ Admin
        Set(new[] { Admin },
            "GetAllReports", "GetAllStaff", "AssignReportToStaff", "ChangePriority", "ReassignReport",
            "GetAdminStatistics", "GetAdminRevenueReport", "GetAllPricesAdmin", "UpsertPrice", "DeletePrice", "TogglePriceStatus",
            "CreateSlot", "BulkCreateSlots", "UpdateSlot", "DeleteSlot", "BulkDeleteSlots",
            "GetAllStaffs", "CreateStaff", "UpdateStaff", "DeleteStaff",
            "GetShiftSchedule", "AssignStaffShift", "BulkAssignShifts", "UpdateShiftStatus", "DeleteStaffShift", "QuickUpdateStaffDefaultShift",
            "AddCustomer", "DeleteCustomer");

        // Admin sửa mọi khách hàng; khách chỉ sửa chính mình (kiểm tra CustomerId ở dưới)
        Set(new[] { Admin, Customer }, "UpdateCustomer");

        // Admin + Staff
        Set(new[] { Admin, Staff },
            "GetSlotsGroupedByArea", "GetSlotsStatistics", "GetAllCustomers", "SearchCustomers",
            "GetMyAssignedReports", "UpdateReportStatusByStaff", "UpdateReportStatus", "AddInternalNote",
            "GetStaffStatistics", "GetStaffHomeDashboardStatistics", "CalculateParkingFee", "CheckOutWithPayment", "CheckOut",
            "CheckCustomerByPhone", "StaffRegisterParking", "RegisterParking", "UpdateSlotStatus",
            "NotifyNewCheckIn", "NotifyCheckOut", "GetAllSlots", "GetSlotsByArea", "GetParkingOverview",
            "GetSlotById", "GetMyShifts", "CheckInShift", "CheckOutShift");

        // Admin + Staff + Customer (khách chỉ được thao tác trên dữ liệu của mình)
        Set(new[] { Admin, Staff, Customer },
            "GetCustomerById", "GetCustomerWithFullDetails", "GetCustomerParkingDetails", "GetMyVehicles", "AddVehicle", "UpdateVehicle",
            "DeleteVehicle", "GetVehicleDetails", "GetCustomerParkingHistory", "GetReportDetail",
            "AddReportComment");

        // Admin + Customer
        Set(new[] { Admin, Customer }, "GetMyReports", "GetMyReportStatistics");

        // Chỉ Customer
        Set(new[] { Customer },
            "ChangePassword", "CreateReport", "RateReport", "RegisterParkingCustomer", "GetSlotsByAreaForCustomer", "GetParkingOverviewForCustomer");

        // ===== Subscription & Payment =====
        Set(new[] { Admin },
            "GetAllPlansAdmin", "UpsertPlan", "TogglePlanStatus",
            "GetAllSubscriptionsAdmin", "CancelSubscriptionAdmin");

        Set(new[] { Admin, Staff },
            "FindPendingSubscriptions", "ConfirmCounterPayment");

        Set(new[] { Admin, Staff, Customer }, "GetActivePlans", "GetVehicleParkingStatus");

        Set(new[] { Customer },
            "PurchaseSubscription", "GetMySubscriptions", "CancelMyPendingSubscription",
            "CreateVnPayPaymentUrl");

        return d;
    }

    public async ValueTask<object?> InvokeMethodAsync(
        HubInvocationContext context,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        var method = context.HubMethodName;
        if (Anonymous.Contains(method))
            return await next(context);

        var user = context.Context.User;
        if (user?.Identity?.IsAuthenticated != true)
            throw new HubException("Chưa đăng nhập hoặc phiên đăng nhập đã hết hạn.");

        if (RolesByMethod.TryGetValue(method, out var allowed) && !allowed.Any(user.IsInRole))
            throw new HubException("Bạn không có quyền thực hiện thao tác này.");

        if (!Guid.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
            throw new HubException("Phiên đăng nhập không hợp lệ.");

        if (user.IsInRole(Customer))
            await EnsureCustomerOwnsDataAsync(context, userId);
        else if (user.IsInRole(Staff))
            await EnsureStaffOwnsDataAsync(context, userId);

        return await next(context);
    }

    // ---------- Customer ----------
    private static async Task EnsureCustomerOwnsDataAsync(HubInvocationContext ctx, Guid userId)
    {
        var parameters = ctx.HubMethod.GetParameters();
        var args = ctx.HubMethodArguments;
        var db = ctx.ServiceProvider.GetRequiredService<ParkingManagementContext>();

        for (var i = 0; i < parameters.Length && i < args.Count; i++)
        {
            var name = parameters[i].Name;
            var arg = args[i];

            if (arg is Guid id)
            {
                if (name == "customerId" && id != userId)
                    throw Forbidden();

                if (name == "vehicleId" &&
                    !await db.Vehicles.AnyAsync(v => v.VehicleId == id && v.CustomerId == userId))
                    throw Forbidden();

                if (name == "reportId" &&
                    !await db.CustomerReports.AnyAsync(r => r.ReportId == id && r.CustomerId == userId))
                    throw Forbidden();
            }
            else if (arg != null && !(arg is string) && arg.GetType().IsClass)
            {
                // Đối tượng request: kiểm tra CustomerId / ReportId bên trong
                var customerIdProp = GetGuidProperty(arg, "CustomerId", out var customerId);
                if (customerIdProp && customerId != userId)
                    throw Forbidden();

                if (GetGuidProperty(arg, "ReportId", out var reportId) && reportId != Guid.Empty &&
                    !await db.CustomerReports.AnyAsync(r => r.ReportId == reportId && r.CustomerId == userId))
                    throw Forbidden();
            }
        }
    }

    // ---------- Staff ----------
    private static async Task EnsureStaffOwnsDataAsync(HubInvocationContext ctx, Guid userId)
    {
        var parameters = ctx.HubMethod.GetParameters();
        var args = ctx.HubMethodArguments;

        for (var i = 0; i < parameters.Length && i < args.Count; i++)
        {
            if (args[i] is Guid id)
            {
                if (parameters[i].Name == "staffId" && id != userId)
                    throw Forbidden();
            }
            else if (args[i] != null && !(args[i] is string) && args[i]!.GetType().IsClass &&
                     GetGuidProperty(args[i]!, "StaffId", out var staffId) && staffId != userId)
            {
                throw Forbidden();
            }
        }

        // Staff chỉ được đổi trạng thái khiếu nại được giao cho mình
        if (ctx.HubMethodName == "UpdateReportStatusByStaff" &&
            args.Count > 0 && args[0] is Guid reportId)
        {
            var db = ctx.ServiceProvider.GetRequiredService<ParkingManagementContext>();
            if (!await db.CustomerReports.AnyAsync(r => r.ReportId == reportId && r.AssignedStaffId == userId))
                throw new HubException("Khiếu nại này không được giao cho bạn.");
        }
    }

    // Trả true nếu có property kiểu Guid/Guid? và có giá trị; false nếu không có property hoặc giá trị null.
    // Với CustomerId kiểu Guid? bị null (yêu cầu của khách) → coi là không hợp lệ ở nơi gọi qua giá trị Guid.Empty.
    private static bool GetGuidProperty(object obj, string propertyName, out Guid value)
    {
        value = Guid.Empty;
        var prop = obj.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        if (prop == null) return false;

        var raw = prop.GetValue(obj);
        if (raw is Guid g)
        {
            value = g;
            return true;
        }

        // Guid? = null → coi như Guid.Empty để so sánh sẽ khác userId và bị từ chối
        if (raw == null && Nullable.GetUnderlyingType(prop.PropertyType) == typeof(Guid))
        {
            value = Guid.Empty;
            return true;
        }

        return false;
    }

    private static HubException Forbidden() => new("Bạn không có quyền truy cập dữ liệu này.");
}
