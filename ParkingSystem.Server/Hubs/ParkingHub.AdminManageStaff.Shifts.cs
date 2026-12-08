using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ParkingSystem.Server.Models;
using ParkingSystem.Shared.DTOs;

namespace ParkingSystem.Server.Hubs
{
    public partial class ParkingHub
    {
        private static readonly SemaphoreSlim _shiftTableLock = new(1, 1);
        private static volatile bool _shiftTableEnsured;

        private static readonly Dictionary<string, (TimeSpan Start, TimeSpan End)> ShiftDefaultWindows =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["Sáng"] = (new TimeSpan(6, 0, 0), new TimeSpan(14, 0, 0)),
                ["Chiều"] = (new TimeSpan(14, 0, 0), new TimeSpan(22, 0, 0)),
                ["Tối"] = (new TimeSpan(22, 0, 0), new TimeSpan(6, 0, 0)),
                ["Full-time"] = (new TimeSpan(6, 0, 0), new TimeSpan(22, 0, 0))
            };

        private static readonly HashSet<string> ValidShiftStatuses =
            new(StringComparer.Ordinal) { "Scheduled", "CheckedIn", "Completed", "Absent", "Cancelled" };

        private static string GetCurrentShiftType(DateTime now)
        {
            var hour = now.Hour;
            if (hour >= 6 && hour < 14) return "Sáng";
            if (hour >= 14 && hour < 22) return "Chiều";
            return "Tối";
        }

        private static (DateTime WindowStart, DateTime WindowEnd) GetShiftWindow(StaffShift shift)
        {
            var date = shift.WorkDate.Date;
            var start = date + shift.StartTime;
            var end = shift.EndTime <= shift.StartTime
                ? date.AddDays(1) + shift.EndTime
                : date + shift.EndTime;
            return (start, end);
        }

        private async Task EnsureStaffShiftTableAsync()
        {
            if (_shiftTableEnsured) return;

            await _shiftTableLock.WaitAsync();
            try
            {
                if (_shiftTableEnsured) return;

                await _context.Database.ExecuteSqlRawAsync(@"
IF OBJECT_ID(N'dbo.StaffShift', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[StaffShift] (
        [ShiftID] UNIQUEIDENTIFIER NOT NULL CONSTRAINT [DF_StaffShift_ShiftID] DEFAULT (NEWID()),
        [StaffID] UNIQUEIDENTIFIER NOT NULL,
        [WorkDate] DATE NOT NULL,
        [ShiftType] NVARCHAR(30) NOT NULL,
        [StartTime] TIME NOT NULL,
        [EndTime] TIME NOT NULL,
        [Status] NVARCHAR(20) NOT NULL CONSTRAINT [DF_StaffShift_Status] DEFAULT (N'Scheduled'),
        [ActualCheckIn] DATETIME NULL,
        [ActualCheckOut] DATETIME NULL,
        [Note] NVARCHAR(500) NULL,
        [CreatedDate] DATETIME NOT NULL CONSTRAINT [DF_StaffShift_CreatedDate] DEFAULT (GETDATE()),
        [UpdatedDate] DATETIME NULL,
        CONSTRAINT [PK_StaffShift] PRIMARY KEY CLUSTERED ([ShiftID] ASC),
        CONSTRAINT [FK_StaffShift_Staff] FOREIGN KEY ([StaffID]) REFERENCES [dbo].[Staff]([StaffID]) ON DELETE CASCADE,
        CONSTRAINT [UQ_StaffShift_Staff_Date_Type] UNIQUE ([StaffID], [WorkDate], [ShiftType])
    );
    CREATE INDEX [IDX_StaffShift_WorkDate] ON [dbo].[StaffShift]([WorkDate]);
END");
                _shiftTableEnsured = true;
            }
            finally
            {
                _shiftTableLock.Release();
            }
        }

        private async Task<List<StaffShiftDto>> BuildShiftDtosWithStatsAsync(List<StaffShift> shifts)
        {
            if (shifts.Count == 0)
                return new List<StaffShiftDto>();

            var staffIds = shifts.Select(s => s.StaffId).Distinct().ToList();
            var minStart = shifts.Min(s => GetShiftWindow(s).WindowStart);
            var maxEnd = shifts.Max(s => GetShiftWindow(s).WindowEnd);

            var registrations = await _context.ParkingRegistrations
                .AsNoTracking()
                .Where(r => r.StaffId.HasValue && staffIds.Contains(r.StaffId.Value)
                            && r.CheckInTime >= minStart && r.CheckInTime <= maxEnd)
                .ToListAsync();

            // Doanh thu được tính theo ca mà nhân viên thực hiện thu tiền,
            // không lấy StaffId từ ParkingRegistration (có thể null khi Customer tự đăng ký).
            var shiftIds = shifts.Select(s => s.ShiftId).Distinct().ToList();
            var payments = await _context.Payments
                .AsNoTracking()
                .Where(p => p.ShiftId.HasValue && shiftIds.Contains(p.ShiftId.Value))
                .Select(p => new { ShiftId = p.ShiftId!.Value, p.Amount })
                .ToListAsync();

            return shifts.Select(s =>
            {
                var (wStart, wEnd) = GetShiftWindow(s);
                var handledCount = registrations.Count(r =>
                    r.StaffId == s.StaffId && r.CheckInTime >= wStart && r.CheckInTime < wEnd);
                var revenue = payments
                    .Where(p => p.ShiftId == s.ShiftId)
                    .Sum(p => p.Amount);

                return new StaffShiftDto
                {
                    ShiftId = s.ShiftId,
                    StaffId = s.StaffId,
                    StaffName = s.Staff?.FullName ?? string.Empty,
                    StaffUsername = s.Staff?.Username ?? string.Empty,
                    WorkDate = s.WorkDate.Date,
                    ShiftType = s.ShiftType,
                    StartTime = s.StartTime,
                    EndTime = s.EndTime,
                    Status = s.Status,
                    ActualCheckIn = s.ActualCheckIn,
                    ActualCheckOut = s.ActualCheckOut,
                    Note = s.Note,
                    RegistrationsHandled = handledCount,
                    RevenueCollected = revenue
                };
            }).ToList();
        }

        private async Task<StaffShiftDto> BuildSingleShiftDtoAsync(Guid shiftId)
        {
            var shift = await _context.StaffShifts
                .AsNoTracking()
                .Include(s => s.Staff)
                .FirstAsync(s => s.ShiftId == shiftId);

            var list = await BuildShiftDtosWithStatsAsync(new List<StaffShift> { shift });
            return list[0];
        }

        public async Task<ShiftScheduleResponse> GetShiftSchedule(
            DateTime weekStartDate, Guid? staffIdFilter = null, string? shiftTypeFilter = null)
        {
            try
            {
                await EnsureStaffShiftTableAsync();

                var weekStart = weekStartDate.Date;
                var weekEnd = weekStart.AddDays(6);

                var staffQuery = _context.Staff.AsNoTracking();
                if (staffIdFilter.HasValue)
                    staffQuery = staffQuery.Where(s => s.StaffId == staffIdFilter.Value);

                var staffs = await staffQuery
                    .Select(s => new StaffDto
                    {
                        StaffId = s.StaffId,
                        FullName = s.FullName,
                        Username = s.Username,
                        Shift = s.Shift,
                        TotalRegistrations = _context.ParkingRegistrations.Count(pr => pr.StaffId == s.StaffId),
                        ActiveRegistrations = _context.ParkingRegistrations.Count(pr => pr.StaffId == s.StaffId && pr.Status == "Active")
                    })
                    .OrderBy(s => s.FullName)
                    .ToListAsync();

                var shiftQuery = _context.StaffShifts
                    .AsNoTracking()
                    .Include(s => s.Staff)
                    .Where(s => s.WorkDate >= weekStart && s.WorkDate <= weekEnd);

                if (staffIdFilter.HasValue)
                    shiftQuery = shiftQuery.Where(s => s.StaffId == staffIdFilter.Value);

                if (!string.IsNullOrWhiteSpace(shiftTypeFilter) && shiftTypeFilter != "All")
                    shiftQuery = shiftQuery.Where(s => s.ShiftType == shiftTypeFilter);

                var shifts = await shiftQuery
                    .OrderBy(s => s.WorkDate)
                    .ThenBy(s => s.StartTime)
                    .ToListAsync();

                var shiftDtos = await BuildShiftDtosWithStatsAsync(shifts);

                var coveredDates = shiftDtos
                    .Where(s => s.Status != "Cancelled" && s.Status != "Absent")
                    .Select(s => s.WorkDate.Date)
                    .ToHashSet();
                var uncoveredDays = Enumerable.Range(0, 7)
                    .Count(offset => !coveredDates.Contains(weekStart.AddDays(offset)));

                return new ShiftScheduleResponse
                {
                    Success = true,
                    Message = "Tải lịch phân ca thành công",
                    WeekStart = weekStart,
                    WeekEnd = weekEnd,
                    CurrentActiveShiftType = GetCurrentShiftType(DateTime.Now),
                    Staffs = staffs,
                    Shifts = shiftDtos,
                    Summary = new ShiftSummaryDto
                    {
                        TotalShifts = shiftDtos.Count(s => s.Status != "Cancelled"),
                        CheckedInCount = shiftDtos.Count(s => s.Status == "CheckedIn"),
                        CompletedCount = shiftDtos.Count(s => s.Status == "Completed"),
                        ScheduledCount = shiftDtos.Count(s => s.Status == "Scheduled"),
                        AbsentCount = shiftDtos.Count(s => s.Status == "Absent"),
                        UncoveredDaysCount = uncoveredDays
                    }
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting shift schedule");
                return new ShiftScheduleResponse
                {
                    Success = false,
                    Message = $"Không thể tải lịch ca: {ex.Message}",
                    WeekStart = weekStartDate.Date,
                    WeekEnd = weekStartDate.Date.AddDays(6)
                };
            }
        }

        public async Task<ShiftOperationResponse> AssignStaffShift(AssignShiftRequest request)
        {
            try
            {
                await EnsureStaffShiftTableAsync();

                if (string.IsNullOrWhiteSpace(request.ShiftType) || !ShiftDefaultWindows.TryGetValue(request.ShiftType.Trim(), out var defaultWin))
                {
                    return new ShiftOperationResponse
                    {
                        Success = false,
                        Message = "Loại ca không hợp lệ (chọn Sáng, Chiều, Tối hoặc Full-time)"
                    };
                }

                var shiftType = ShiftDefaultWindows.Keys.First(k =>
                    string.Equals(k, request.ShiftType.Trim(), StringComparison.OrdinalIgnoreCase));
                var workDate = request.WorkDate.Date;
                var startTime = request.StartTime ?? defaultWin.Start;
                var endTime = request.EndTime ?? defaultWin.End;

                var staffExists = await _context.Staff.AnyAsync(s => s.StaffId == request.StaffId);
                if (!staffExists)
                {
                    return new ShiftOperationResponse { Success = false, Message = "Không tìm thấy nhân viên" };
                }

                StaffShift entity;
                if (request.ShiftId.HasValue)
                {
                    entity = await _context.StaffShifts.FindAsync(request.ShiftId.Value)
                        ?? throw new HubException("Không tìm thấy ca trực cần cập nhật");

                    var duplicate = await _context.StaffShifts.AnyAsync(s =>
                        s.ShiftId != entity.ShiftId &&
                        s.StaffId == request.StaffId &&
                        s.WorkDate == workDate &&
                        s.ShiftType == shiftType);

                    if (duplicate)
                    {
                        return new ShiftOperationResponse
                        {
                            Success = false,
                            Message = "Nhân viên đã có ca này trong ngày đã chọn"
                        };
                    }

                    entity.StaffId = request.StaffId;
                    entity.WorkDate = workDate;
                    entity.ShiftType = shiftType;
                    entity.StartTime = startTime;
                    entity.EndTime = endTime;
                    entity.Note = request.Note?.Trim();
                    entity.UpdatedDate = DateTime.Now;
                }
                else
                {
                    var duplicate = await _context.StaffShifts.AnyAsync(s =>
                        s.StaffId == request.StaffId &&
                        s.WorkDate == workDate &&
                        s.ShiftType == shiftType);

                    if (duplicate)
                    {
                        return new ShiftOperationResponse
                        {
                            Success = false,
                            Message = "Nhân viên đã được phân ca này trong ngày"
                        };
                    }

                    entity = new StaffShift
                    {
                        ShiftId = Guid.NewGuid(),
                        StaffId = request.StaffId,
                        WorkDate = workDate,
                        ShiftType = shiftType,
                        StartTime = startTime,
                        EndTime = endTime,
                        Status = "Scheduled",
                        Note = request.Note?.Trim(),
                        CreatedDate = DateTime.Now
                    };
                    _context.StaffShifts.Add(entity);
                }

                await _context.SaveChangesAsync();

                var dto = await BuildSingleShiftDtoAsync(entity.ShiftId);
                await Clients.Group("Admin").SendAsync("OnShiftUpdated", dto);
                await Clients.User(entity.StaffId.ToString()).SendAsync("OnShiftUpdated", dto);

                return new ShiftOperationResponse
                {
                    Success = true,
                    Message = request.ShiftId.HasValue ? "Cập nhật ca trực thành công" : "Phân ca thành công",
                    Shift = dto,
                    CreatedCount = 1
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error assigning staff shift");
                return new ShiftOperationResponse { Success = false, Message = $"Lỗi: {ex.Message}" };
            }
        }

        public async Task<ShiftOperationResponse> BulkAssignShifts(BulkAssignShiftRequest request)
        {
            try
            {
                await EnsureStaffShiftTableAsync();

                if (request.StaffIds.Count == 0 || request.WorkDates.Count == 0)
                {
                    return new ShiftOperationResponse
                    {
                        Success = false,
                        Message = "Vui lòng chọn ít nhất 1 nhân viên và 1 ngày làm việc"
                    };
                }

                if (string.IsNullOrWhiteSpace(request.ShiftType) || !ShiftDefaultWindows.TryGetValue(request.ShiftType.Trim(), out var defaultWin))
                {
                    return new ShiftOperationResponse { Success = false, Message = "Loại ca không hợp lệ" };
                }

                var shiftType = ShiftDefaultWindows.Keys.First(k =>
                    string.Equals(k, request.ShiftType.Trim(), StringComparison.OrdinalIgnoreCase));
                var dates = request.WorkDates.Select(d => d.Date).Distinct().ToList();
                var staffIds = request.StaffIds.Distinct().ToList();

                var existingPairs = await _context.StaffShifts
                    .AsNoTracking()
                    .Where(s => staffIds.Contains(s.StaffId) && dates.Contains(s.WorkDate) && s.ShiftType == shiftType)
                    .Select(s => new { s.StaffId, s.WorkDate })
                    .ToListAsync();

                var existingSet = existingPairs.Select(x => (x.StaffId, x.WorkDate.Date)).ToHashSet();

                var created = 0;
                var skipped = 0;
                var createdEntities = new List<StaffShift>();

                foreach (var staffId in staffIds)
                {
                    foreach (var date in dates)
                    {
                        if (existingSet.Contains((staffId, date)))
                        {
                            skipped++;
                            continue;
                        }

                        var entity = new StaffShift
                        {
                            ShiftId = Guid.NewGuid(),
                            StaffId = staffId,
                            WorkDate = date,
                            ShiftType = shiftType,
                            StartTime = defaultWin.Start,
                            EndTime = defaultWin.End,
                            Status = "Scheduled",
                            Note = request.Note?.Trim(),
                            CreatedDate = DateTime.Now
                        };
                        _context.StaffShifts.Add(entity);
                        createdEntities.Add(entity);
                        created++;
                    }
                }

                if (created > 0)
                {
                    await _context.SaveChangesAsync();
                    var createdIds = createdEntities.Select(e => e.ShiftId).ToList();
                    var loaded = await _context.StaffShifts
                        .AsNoTracking()
                        .Include(s => s.Staff)
                        .Where(s => createdIds.Contains(s.ShiftId))
                        .ToListAsync();
                    var dtos = await BuildShiftDtosWithStatsAsync(loaded);

                    foreach (var dto in dtos)
                    {
                        await Clients.Group("Admin").SendAsync("OnShiftUpdated", dto);
                        await Clients.User(dto.StaffId.ToString()).SendAsync("OnShiftUpdated", dto);
                    }
                }

                return new ShiftOperationResponse
                {
                    Success = created > 0,
                    Message = $"Đã phân {created} ca thành công" + (skipped > 0 ? $" (bỏ qua {skipped} ca bị trùng)" : string.Empty),
                    CreatedCount = created,
                    SkippedCount = skipped
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error bulk assigning shifts");
                return new ShiftOperationResponse { Success = false, Message = $"Lỗi: {ex.Message}" };
            }
        }

        public async Task<ShiftOperationResponse> UpdateShiftStatus(UpdateShiftStatusRequest request)
        {
            try
            {
                await EnsureStaffShiftTableAsync();

                if (!ValidShiftStatuses.Contains(request.Status))
                    return new ShiftOperationResponse { Success = false, Message = "Trạng thái ca không hợp lệ" };

                var entity = await _context.StaffShifts.FindAsync(request.ShiftId);
                if (entity == null)
                    return new ShiftOperationResponse { Success = false, Message = "Không tìm thấy ca trực" };

                entity.Status = request.Status;
                if (request.Status == "CheckedIn" && !entity.ActualCheckIn.HasValue)
                    entity.ActualCheckIn = DateTime.Now;
                if (request.Status == "Completed")
                {
                    entity.ActualCheckIn ??= DateTime.Now;
                    entity.ActualCheckOut ??= DateTime.Now;
                }
                if (request.Note != null)
                    entity.Note = request.Note.Trim();
                entity.UpdatedDate = DateTime.Now;

                await _context.SaveChangesAsync();

                var dto = await BuildSingleShiftDtoAsync(entity.ShiftId);
                await Clients.Group("Admin").SendAsync("OnShiftUpdated", dto);
                await Clients.User(entity.StaffId.ToString()).SendAsync("OnShiftUpdated", dto);

                return new ShiftOperationResponse
                {
                    Success = true,
                    Message = "Cập nhật trạng thái ca thành công",
                    Shift = dto
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating shift status");
                return new ShiftOperationResponse { Success = false, Message = $"Lỗi: {ex.Message}" };
            }
        }

        public async Task<ShiftOperationResponse> DeleteStaffShift(Guid shiftId)
        {
            try
            {
                await EnsureStaffShiftTableAsync();

                var entity = await _context.StaffShifts.FindAsync(shiftId);
                if (entity == null)
                    return new ShiftOperationResponse { Success = false, Message = "Không tìm thấy ca trực" };

                if (entity.Status == "CheckedIn" || entity.Status == "Completed")
                {
                    return new ShiftOperationResponse
                    {
                        Success = false,
                        Message = "Không thể xóa ca đã vào ca hoặc đã hoàn thành"
                    };
                }

                var staffId = entity.StaffId;
                _context.StaffShifts.Remove(entity);
                await _context.SaveChangesAsync();

                await Clients.Group("Admin").SendAsync("OnShiftDeleted", shiftId);
                await Clients.User(staffId.ToString()).SendAsync("OnShiftDeleted", shiftId);

                return new ShiftOperationResponse
                {
                    Success = true,
                    Message = "Đã xóa ca trực"
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting shift");
                return new ShiftOperationResponse { Success = false, Message = $"Lỗi: {ex.Message}" };
            }
        }

        public async Task<StaffOperationResponse> QuickUpdateStaffDefaultShift(Guid staffId, string? defaultShift)
        {
            try
            {
                var staff = await _context.Staff.FindAsync(staffId);
                if (staff == null)
                    return new StaffOperationResponse { Success = false, Message = "Không tìm thấy nhân viên" };

                staff.Shift = string.IsNullOrWhiteSpace(defaultShift) ? null : defaultShift.Trim();
                await _context.SaveChangesAsync();

                var dto = new StaffDto
                {
                    StaffId = staff.StaffId,
                    FullName = staff.FullName,
                    Username = staff.Username,
                    Shift = staff.Shift,
                    TotalRegistrations = await _context.ParkingRegistrations.CountAsync(pr => pr.StaffId == staff.StaffId),
                    ActiveRegistrations = await _context.ParkingRegistrations.CountAsync(pr => pr.StaffId == staff.StaffId && pr.Status == "Active")
                };

                await Clients.All.SendAsync("OnStaffUpdated", dto);
                return new StaffOperationResponse
                {
                    Success = true,
                    Message = "Đã cập nhật ca mặc định",
                    Staff = dto
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error quick updating default shift");
                return new StaffOperationResponse { Success = false, Message = $"Lỗi: {ex.Message}" };
            }
        }

        public async Task<MyShiftsResponse> GetMyShifts(Guid staffId, DateTime fromDate, DateTime toDate)
        {
            try
            {
                await EnsureStaffShiftTableAsync();

                var staff = await _context.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.StaffId == staffId);
                if (staff == null)
                {
                    return new MyShiftsResponse { Success = false, Message = "Không tìm thấy nhân viên" };
                }

                var start = fromDate.Date;
                var end = toDate.Date;

                var shifts = await _context.StaffShifts
                    .AsNoTracking()
                    .Include(s => s.Staff)
                    .Where(s => s.StaffId == staffId && s.WorkDate >= start && s.WorkDate <= end)
                    .OrderBy(s => s.WorkDate)
                    .ThenBy(s => s.StartTime)
                    .ToListAsync();

                var dtos = await BuildShiftDtosWithStatsAsync(shifts);

                return new MyShiftsResponse
                {
                    Success = true,
                    Message = "Tải ca trực thành công",
                    CurrentActiveShiftType = GetCurrentShiftType(DateTime.Now),
                    DefaultShift = staff.Shift,
                    Shifts = dtos
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting staff shifts");
                return new MyShiftsResponse { Success = false, Message = $"Lỗi: {ex.Message}" };
            }
        }

        public async Task<ShiftOperationResponse> CheckInShift(Guid shiftId, Guid staffId)
        {
            try
            {
                await EnsureStaffShiftTableAsync();

                var entity = await _context.StaffShifts.FirstOrDefaultAsync(s => s.ShiftId == shiftId && s.StaffId == staffId);
                if (entity == null)
                    return new ShiftOperationResponse { Success = false, Message = "Không tìm thấy ca trực của bạn" };

                if (entity.Status == "Completed" || entity.Status == "Cancelled" || entity.Status == "Absent")
                    return new ShiftOperationResponse { Success = false, Message = "Ca trực này đã kết thúc, bị hủy hoặc vắng mặt" };

                if (entity.Status == "CheckedIn")
                    return new ShiftOperationResponse { Success = false, Message = "Bạn đã vào ca này rồi" };

                var (windowStart, windowEnd) = GetShiftWindow(entity);
                var now = DateTime.Now;
                var earliestAllowed = windowStart.AddMinutes(-15);

                if (now < earliestAllowed)
                {
                    return new ShiftOperationResponse
                    {
                        Success = false,
                        Message = $"Chưa đến giờ vào ca! Bạn chỉ có thể nhận ca từ {earliestAllowed:HH:mm dd/MM/yyyy} (trước giờ bắt đầu {windowStart:HH:mm} tối đa 15 phút)."
                    };
                }

                if (now > windowEnd)
                {
                    return new ShiftOperationResponse
                    {
                        Success = false,
                        Message = $"Ca trực này đã qua khung giờ làm việc ({windowStart:HH:mm} - {windowEnd:HH:mm dd/MM/yyyy})."
                    };
                }

                entity.Status = "CheckedIn";
                entity.ActualCheckIn = now;
                entity.UpdatedDate = now;
                await _context.SaveChangesAsync();

                var dto = await BuildSingleShiftDtoAsync(entity.ShiftId);
                await Clients.Group("Admin").SendAsync("OnShiftUpdated", dto);
                await Clients.User(staffId.ToString()).SendAsync("OnShiftUpdated", dto);

                return new ShiftOperationResponse
                {
                    Success = true,
                    Message = "Đã xác nhận vào ca",
                    Shift = dto
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking in shift");
                return new ShiftOperationResponse { Success = false, Message = $"Lỗi: {ex.Message}" };
            }
        }

        public async Task<ShiftOperationResponse> CheckOutShift(Guid shiftId, Guid staffId, string? note = null)
        {
            try
            {
                await EnsureStaffShiftTableAsync();

                var entity = await _context.StaffShifts.FirstOrDefaultAsync(s => s.ShiftId == shiftId && s.StaffId == staffId);
                if (entity == null)
                    return new ShiftOperationResponse { Success = false, Message = "Không tìm thấy ca trực của bạn" };

                if (entity.Status != "CheckedIn")
                    return new ShiftOperationResponse { Success = false, Message = "Bạn cần vào ca trước khi kết ca" };

                entity.Status = "Completed";
                entity.ActualCheckOut = DateTime.Now;
                if (!string.IsNullOrWhiteSpace(note))
                {
                    entity.Note = string.IsNullOrWhiteSpace(entity.Note)
                        ? note.Trim()
                        : $"{entity.Note} | Bàn giao: {note.Trim()}";
                }
                entity.UpdatedDate = DateTime.Now;
                await _context.SaveChangesAsync();

                var dto = await BuildSingleShiftDtoAsync(entity.ShiftId);
                await Clients.Group("Admin").SendAsync("OnShiftUpdated", dto);
                await Clients.User(staffId.ToString()).SendAsync("OnShiftUpdated", dto);

                return new ShiftOperationResponse
                {
                    Success = true,
                    Message = "Đã kết ca và ghi nhận bàn giao",
                    Shift = dto
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking out shift");
                return new ShiftOperationResponse { Success = false, Message = $"Lỗi: {ex.Message}" };
            }
        }
    }
}
