using Microsoft.AspNetCore.SignalR.Client;
using ParkingSystem.Shared.DTOs;

namespace ParkingSystem.Client.Services
{
    public interface IStaffManagementService
    {
        Task<StaffListResponse> GetAllStaffs();
        Task<StaffOperationResponse> CreateStaff(CreateStaffRequest request);
        Task<StaffOperationResponse> UpdateStaff(UpdateStaffRequest request);
        Task<StaffOperationResponse> DeleteStaff(DeleteStaffRequest request);
        Task<ShiftScheduleResponse> GetShiftSchedule(DateTime weekStartDate, Guid? staffIdFilter = null, string? shiftTypeFilter = null);
        Task<ShiftOperationResponse> AssignStaffShift(AssignShiftRequest request);
        Task<ShiftOperationResponse> BulkAssignShifts(BulkAssignShiftRequest request);
        Task<ShiftOperationResponse> UpdateShiftStatus(UpdateShiftStatusRequest request);
        Task<ShiftOperationResponse> DeleteStaffShift(Guid shiftId);
        Task<StaffOperationResponse> QuickUpdateStaffDefaultShift(Guid staffId, string? defaultShift);
        Task<MyShiftsResponse> GetMyShifts(Guid staffId, DateTime fromDate, DateTime toDate);
        Task<ShiftOperationResponse> CheckInShift(Guid shiftId, Guid staffId);
        Task<ShiftOperationResponse> CheckOutShift(Guid shiftId, Guid staffId, string? note = null);

        event Action<StaffDto>? OnStaffCreated;
        event Action<StaffDto>? OnStaffUpdated;
        event Action<Guid>? OnStaffDeleted;
        event Action<StaffShiftDto>? OnShiftUpdated;
        event Action<Guid>? OnShiftDeleted;
    }

    public class StaffManagementService : IStaffManagementService
    {
        private readonly ISignalRConnectionService _connectionService;
        private HubConnection Connection => _connectionService.Connection;
        private bool _handlersRegistered = false;
        private readonly SemaphoreSlim _registerLock = new(1, 1);

        public event Action<StaffDto>? OnStaffCreated;
        public event Action<StaffDto>? OnStaffUpdated;
        public event Action<Guid>? OnStaffDeleted;
        public event Action<StaffShiftDto>? OnShiftUpdated;
        public event Action<Guid>? OnShiftDeleted;

        public StaffManagementService(ISignalRConnectionService connectionService)
        {
            _connectionService = connectionService;
        }

        public async Task EnsureConnectedAsync()
        {
            await _connectionService.StartAsync();

            await _registerLock.WaitAsync();
            try
            {
                if (!_handlersRegistered)
                {
                    RegisterEventHandlers();
                    _handlersRegistered = true;
                    Console.WriteLine("[StaffManagementService] Event handlers registered");
                }
            }
            finally
            {
                _registerLock.Release();
            }
        }

        private void RegisterEventHandlers()
        {
            Connection.On<StaffDto>("OnStaffCreated", (staff) =>
            {
                Console.WriteLine($"[SignalR Event] Staff created: {staff.FullName}");
                OnStaffCreated?.Invoke(staff);
            });

            Connection.On<StaffDto>("OnStaffUpdated", (staff) =>
            {
                Console.WriteLine($"[SignalR Event] Staff updated: {staff.FullName}");
                OnStaffUpdated?.Invoke(staff);
            });

            Connection.On<Guid>("OnStaffDeleted", (staffId) =>
            {
                Console.WriteLine($"[SignalR Event] Staff deleted: {staffId}");
                OnStaffDeleted?.Invoke(staffId);
            });

            Connection.On<StaffShiftDto>("OnShiftUpdated", (shift) =>
            {
                OnShiftUpdated?.Invoke(shift);
            });

            Connection.On<Guid>("OnShiftDeleted", (shiftId) =>
            {
                OnShiftDeleted?.Invoke(shiftId);
            });
        }

        public async Task<StaffListResponse> GetAllStaffs()
        {
            try
            {
                await EnsureConnectedAsync();

                Console.WriteLine("[GetAllStaffs] Requesting staff list");

                var response = await Connection.InvokeAsync<StaffListResponse>("GetAllStaffs");

                Console.WriteLine($"[GetAllStaffs] Received {response.TotalCount} staffs");

                return response;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GetAllStaffs Error] {ex.Message}");
                return new StaffListResponse
                {
                    Success = false,
                    Message = $"Lỗi: {ex.Message}",
                    Staffs = new List<StaffDto>(),
                    TotalCount = 0
                };
            }
        }

        public async Task<StaffOperationResponse> CreateStaff(CreateStaffRequest request)
        {
            try
            {
                await EnsureConnectedAsync();

                Console.WriteLine($"[CreateStaff] Creating staff: {request.Username}");

                var response = await Connection.InvokeAsync<StaffOperationResponse>(
                    "CreateStaff",
                    request
                );

                Console.WriteLine($"[CreateStaff] Response: Success={response.Success}");

                return response;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CreateStaff Error] {ex.Message}");
                return new StaffOperationResponse
                {
                    Success = false,
                    Message = $"Lỗi: {ex.Message}"
                };
            }
        }

        public async Task<StaffOperationResponse> UpdateStaff(UpdateStaffRequest request)
        {
            try
            {
                await EnsureConnectedAsync();

                Console.WriteLine($"[UpdateStaff] Updating staff: {request.StaffId}");

                var response = await Connection.InvokeAsync<StaffOperationResponse>(
                    "UpdateStaff",
                    request
                );

                Console.WriteLine($"[UpdateStaff] Response: Success={response.Success}");

                return response;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[UpdateStaff Error] {ex.Message}");
                return new StaffOperationResponse
                {
                    Success = false,
                    Message = $"Lỗi: {ex.Message}"
                };
            }
        }

        public async Task<StaffOperationResponse> DeleteStaff(DeleteStaffRequest request)
        {
            try
            {
                await EnsureConnectedAsync();

                Console.WriteLine($"[DeleteStaff] Deleting staff: {request.StaffId}");

                var response = await Connection.InvokeAsync<StaffOperationResponse>(
                    "DeleteStaff",
                    request
                );

                Console.WriteLine($"[DeleteStaff] Response: Success={response.Success}");

                return response;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DeleteStaff Error] {ex.Message}");
                return new StaffOperationResponse
                {
                    Success = false,
                    Message = $"Lỗi: {ex.Message}"
                };
            }
        }

        public async Task<ShiftScheduleResponse> GetShiftSchedule(
            DateTime weekStartDate, Guid? staffIdFilter = null, string? shiftTypeFilter = null)
        {
            try
            {
                await EnsureConnectedAsync();
                return await Connection.InvokeAsync<ShiftScheduleResponse>(
                    "GetShiftSchedule", weekStartDate, staffIdFilter, shiftTypeFilter);
            }
            catch (Exception ex)
            {
                return new ShiftScheduleResponse
                {
                    Success = false,
                    Message = $"Lỗi tải lịch ca: {ex.Message}",
                    WeekStart = weekStartDate.Date,
                    WeekEnd = weekStartDate.Date.AddDays(6)
                };
            }
        }

        public async Task<ShiftOperationResponse> AssignStaffShift(AssignShiftRequest request)
        {
            try
            {
                await EnsureConnectedAsync();
                return await Connection.InvokeAsync<ShiftOperationResponse>("AssignStaffShift", request);
            }
            catch (Exception ex)
            {
                return new ShiftOperationResponse { Success = false, Message = $"Lỗi: {ex.Message}" };
            }
        }

        public async Task<ShiftOperationResponse> BulkAssignShifts(BulkAssignShiftRequest request)
        {
            try
            {
                await EnsureConnectedAsync();
                return await Connection.InvokeAsync<ShiftOperationResponse>("BulkAssignShifts", request);
            }
            catch (Exception ex)
            {
                return new ShiftOperationResponse { Success = false, Message = $"Lỗi: {ex.Message}" };
            }
        }

        public async Task<ShiftOperationResponse> UpdateShiftStatus(UpdateShiftStatusRequest request)
        {
            try
            {
                await EnsureConnectedAsync();
                return await Connection.InvokeAsync<ShiftOperationResponse>("UpdateShiftStatus", request);
            }
            catch (Exception ex)
            {
                return new ShiftOperationResponse { Success = false, Message = $"Lỗi: {ex.Message}" };
            }
        }

        public async Task<ShiftOperationResponse> DeleteStaffShift(Guid shiftId)
        {
            try
            {
                await EnsureConnectedAsync();
                return await Connection.InvokeAsync<ShiftOperationResponse>("DeleteStaffShift", shiftId);
            }
            catch (Exception ex)
            {
                return new ShiftOperationResponse { Success = false, Message = $"Lỗi: {ex.Message}" };
            }
        }

        public async Task<StaffOperationResponse> QuickUpdateStaffDefaultShift(Guid staffId, string? defaultShift)
        {
            try
            {
                await EnsureConnectedAsync();
                return await Connection.InvokeAsync<StaffOperationResponse>(
                    "QuickUpdateStaffDefaultShift", staffId, defaultShift);
            }
            catch (Exception ex)
            {
                return new StaffOperationResponse { Success = false, Message = $"Lỗi: {ex.Message}" };
            }
        }

        public async Task<MyShiftsResponse> GetMyShifts(Guid staffId, DateTime fromDate, DateTime toDate)
        {
            try
            {
                await EnsureConnectedAsync();
                return await Connection.InvokeAsync<MyShiftsResponse>("GetMyShifts", staffId, fromDate, toDate);
            }
            catch (Exception ex)
            {
                return new MyShiftsResponse { Success = false, Message = $"Lỗi: {ex.Message}" };
            }
        }

        public async Task<ShiftOperationResponse> CheckInShift(Guid shiftId, Guid staffId)
        {
            try
            {
                await EnsureConnectedAsync();
                return await Connection.InvokeAsync<ShiftOperationResponse>("CheckInShift", shiftId, staffId);
            }
            catch (Exception ex)
            {
                return new ShiftOperationResponse { Success = false, Message = $"Lỗi: {ex.Message}" };
            }
        }

        public async Task<ShiftOperationResponse> CheckOutShift(Guid shiftId, Guid staffId, string? note = null)
        {
            try
            {
                await EnsureConnectedAsync();
                return await Connection.InvokeAsync<ShiftOperationResponse>("CheckOutShift", shiftId, staffId, note);
            }
            catch (Exception ex)
            {
                return new ShiftOperationResponse { Success = false, Message = $"Lỗi: {ex.Message}" };
            }
        }
    }
}