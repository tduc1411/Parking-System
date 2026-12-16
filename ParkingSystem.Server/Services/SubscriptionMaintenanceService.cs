namespace ParkingSystem.Server.Services;

/// <summary>
/// Mỗi phút: hết hạn giao dịch treo, hủy gói quá hạn thanh toán, hết hạn gói qua EndDate (BR-SUB-09).
/// </summary>
public class SubscriptionMaintenanceService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<SubscriptionMaintenanceService> _logger;

    public SubscriptionMaintenanceService(
        IServiceProvider serviceProvider,
        ILogger<SubscriptionMaintenanceService> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Subscription maintenance started");
        using var timer = new PeriodicTimer(Interval);

        try
        {
            do
            {
                await RunOnceAsync(stoppingToken);   // chạy ngay lần đầu, không đợi 1 phút
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Server đang tắt: thoát gọn gàng
        }
        finally
        {
            _logger.LogInformation("Subscription maintenance stopped");
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var payments = scope.ServiceProvider.GetRequiredService<SubscriptionPaymentService>();

            var (txns, cancelled, expired) = await payments.RunMaintenanceAsync(DateTime.Now, ct);
            if (txns + cancelled + expired > 0)
                _logger.LogInformation(
                    "Maintenance: {Txns} giao dịch hết hạn, {Cancelled} gói bị hủy, {Expired} gói hết hạn",
                    txns, cancelled, expired);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;   // để ExecuteAsync thoát
        }
        catch (Exception ex)
        {
            // Mất một lượt, không làm sập server; lượt sau tự xử lý bù vì job lũy đẳng
            _logger.LogError(ex, "Subscription maintenance failed");
        }
    }
}
