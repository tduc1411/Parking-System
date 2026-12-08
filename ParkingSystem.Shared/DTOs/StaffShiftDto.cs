namespace ParkingSystem.Shared.DTOs;

public class StaffShiftDto
{
    public Guid ShiftId { get; set; }
    public Guid StaffId { get; set; }
    public string StaffName { get; set; } = string.Empty;
    public string StaffUsername { get; set; } = string.Empty;
    public DateTime WorkDate { get; set; }
    public string ShiftType { get; set; } = string.Empty; // Sáng, Chiều, Tối, Full-time
    public TimeSpan StartTime { get; set; }
    public TimeSpan EndTime { get; set; }
    public string Status { get; set; } = "Scheduled"; // Scheduled, CheckedIn, Completed, Absent, Cancelled
    public DateTime? ActualCheckIn { get; set; }
    public DateTime? ActualCheckOut { get; set; }
    public string? Note { get; set; }

    // Thống kê hiệu suất trong ca
    public int RegistrationsHandled { get; set; }
    public decimal RevenueCollected { get; set; }

    public string TimeRangeDisplay => $"{StartTime:hh\\:mm} - {EndTime:hh\\:mm}";
}

public class ShiftScheduleResponse
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public DateTime WeekStart { get; set; }
    public DateTime WeekEnd { get; set; }
    public string CurrentActiveShiftType { get; set; } = string.Empty;
    public List<StaffDto> Staffs { get; set; } = new();
    public List<StaffShiftDto> Shifts { get; set; } = new();
    public ShiftSummaryDto Summary { get; set; } = new();
}

public class ShiftSummaryDto
{
    public int TotalShifts { get; set; }
    public int CheckedInCount { get; set; }
    public int CompletedCount { get; set; }
    public int ScheduledCount { get; set; }
    public int AbsentCount { get; set; }
    public int UncoveredDaysCount { get; set; }
}

public class AssignShiftRequest
{
    public Guid? ShiftId { get; set; }
    public Guid StaffId { get; set; }
    public DateTime WorkDate { get; set; }
    public string ShiftType { get; set; } = "Sáng";
    public TimeSpan? StartTime { get; set; }
    public TimeSpan? EndTime { get; set; }
    public string? Note { get; set; }
}

public class BulkAssignShiftRequest
{
    public List<Guid> StaffIds { get; set; } = new();
    public List<DateTime> WorkDates { get; set; } = new();
    public string ShiftType { get; set; } = "Sáng";
    public string? Note { get; set; }
}

public class UpdateShiftStatusRequest
{
    public Guid ShiftId { get; set; }
    public string Status { get; set; } = "Scheduled";
    public string? Note { get; set; }
}

public class ShiftOperationResponse
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public StaffShiftDto? Shift { get; set; }
    public int CreatedCount { get; set; }
    public int SkippedCount { get; set; }
}

public class MyShiftsResponse
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public string CurrentActiveShiftType { get; set; } = string.Empty;
    public string? DefaultShift { get; set; }
    public List<StaffShiftDto> Shifts { get; set; } = new();
}
