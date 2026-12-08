using Microsoft.AspNetCore.SignalR.Client;
using ParkingSystem.Shared.DTOs;

namespace ParkingSystem.Client.Services;

public class StaffDashboardService
{
    private readonly ISignalRConnectionService _connectionService;

    public StaffDashboardService(ISignalRConnectionService connectionService)
    {
        _connectionService = connectionService;
    }

    public async Task<StaffHomeDashboardDto> GetStatisticsAsync()
    {
        await _connectionService.StartAsync();

        return await _connectionService.Connection.InvokeAsync<StaffHomeDashboardDto>(
            "GetStaffHomeDashboardStatistics");
    }
}
