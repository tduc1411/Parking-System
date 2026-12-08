/* ===========================================================================
   Migration: Tạo bảng StaffShift để quản lý ca trực nhân viên theo ngày/tuần
   Script idempotent (có thể chạy lại nhiều lần an toàn).
   Lưu ý: Backend cũng tự kiểm tra và tạo bảng này nếu chưa tồn tại.
   =========================================================================== */
USE ParkingManagement;
GO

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
END
GO
