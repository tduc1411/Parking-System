using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using ParkingSystem.Shared.DTOs;

namespace ParkingSystem.Client.Services;

public class SubscriptionService
{
    private readonly ISignalRConnectionService _signalR;
    private readonly ILogger<SubscriptionService> _logger;
    private HubConnection Connection => _signalR.Connection;

    public event Action<SubscriptionPlanDto>? OnPlanUpdated;
    public event Action<Guid>? OnSubscriptionChanged;

    public SubscriptionService(ISignalRConnectionService signalR, ILogger<SubscriptionService> logger)
    {
        _signalR = signalR;
        _logger = logger;

        Connection.On<SubscriptionPlanDto>("OnPlanUpdated", p => OnPlanUpdated?.Invoke(p));
        Connection.On<Guid>("OnSubscriptionChanged", id => OnSubscriptionChanged?.Invoke(id));
    }

    // ===== Admin =====
    public Task<List<SubscriptionPlanDto>> GetAllPlansAdmin() => ListAsync<SubscriptionPlanDto>("GetAllPlansAdmin");
    public Task<ServiceResult<SubscriptionPlanDto>> UpsertPlan(UpsertPlanRequest r) => CallAsync<SubscriptionPlanDto>("UpsertPlan", r);
    public Task<ServiceResult<SubscriptionPlanDto>> TogglePlanStatus(Guid planId) => CallAsync<SubscriptionPlanDto>("TogglePlanStatus", planId);
    public Task<List<CustomerSubscriptionDto>> GetAllSubscriptionsAdmin(string? status) => ListAsync<CustomerSubscriptionDto>("GetAllSubscriptionsAdmin", status);
    public Task<ServiceResult<bool>> CancelSubscriptionAdmin(Guid id, string? reason) => CallAsync<bool>("CancelSubscriptionAdmin", id, reason);

    // ===== Khách =====
    public Task<List<SubscriptionPlanDto>> GetActivePlans() => ListAsync<SubscriptionPlanDto>("GetActivePlans");
    public Task<List<CustomerSubscriptionDto>> GetMySubscriptions(Guid customerId) => ListAsync<CustomerSubscriptionDto>("GetMySubscriptions", customerId);
    public Task<ServiceResult<PurchaseSubscriptionResult>> Purchase(PurchaseSubscriptionRequest r) => CallAsync<PurchaseSubscriptionResult>("PurchaseSubscription", r);
    public Task<ServiceResult<bool>> CancelMyPending(Guid customerId, Guid subscriptionId) => CallAsync<bool>("CancelMyPendingSubscription", customerId, subscriptionId);
    public Task<ServiceResult<string>> CreateVnPayPaymentUrl(Guid customerId, Guid subscriptionId) => CallAsync<string>("CreateVnPayPaymentUrl", customerId, subscriptionId);

    // ===== Nhân viên =====
    public Task<List<CustomerSubscriptionDto>> FindPending(string? keyword) => ListAsync<CustomerSubscriptionDto>("FindPendingSubscriptions", keyword);
    public Task<ServiceResult<bool>> ConfirmCounterPayment(ConfirmCounterPaymentRequest r) => CallAsync<bool>("ConfirmCounterPayment", r);

    // ===== Hỗ trợ chung =====
    private async Task<List<T>> ListAsync<T>(string method, params object?[] args)
    {
        EnsureConnected();
        try
        {
            return await Connection.InvokeCoreAsync<List<T>>(method, args);
        }
        catch (HubException ex)
        {
            throw new InvalidOperationException(Clean(ex.Message));
        }
    }

    private async Task<ServiceResult<T>> CallAsync<T>(string method, params object?[] args)
    {
        if (Connection?.State != HubConnectionState.Connected)
            return ServiceResult<T>.Fail("Mất kết nối tới server, hãy tải lại trang");
        try
        {
            return await Connection.InvokeCoreAsync<ServiceResult<T>>(method, args);
        }
        catch (HubException ex)
        {
            return ServiceResult<T>.Fail(Clean(ex.Message));   // ví dụ lỗi "không thuộc ca làm"
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi gọi {Method}", method);
            return ServiceResult<T>.Fail($"Lỗi kết nối: {ex.Message}");
        }
    }

    private void EnsureConnected()
    {
        if (Connection?.State != HubConnectionState.Connected)
            throw new InvalidOperationException("Mất kết nối tới server, hãy tải lại trang");
    }

    // "An unexpected error occurred invoking 'X' on the server. HubException: Thông báo" -> "Thông báo"
    private static string Clean(string message)
    {
        const string marker = "HubException: ";
        var i = message.IndexOf(marker, StringComparison.Ordinal);
        return i >= 0 ? message[(i + marker.Length)..] : message;
    }
}
