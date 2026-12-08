/*
   Migration: Gắn mỗi giao dịch Payment với nhân viên thu tiền và ca làm thực hiện giao dịch.
   Chạy một lần trên database ParkingManagement (script có thể chạy lại an toàn).
   Payment cũ được giữ nguyên; không tự gán nhân viên/ca dựa trên Registration.StaffID
   vì StaffID ở Registration là người tiếp nhận xe, không nhất thiết là người thu tiền.
*/
USE ParkingManagement;
GO

SET XACT_ABORT ON;
GO

IF COL_LENGTH(N'dbo.Payment', N'CollectedByStaffID') IS NULL
BEGIN
    ALTER TABLE dbo.Payment ADD CollectedByStaffID UNIQUEIDENTIFIER NULL;
END
GO

IF COL_LENGTH(N'dbo.Payment', N'ShiftID') IS NULL
BEGIN
    ALTER TABLE dbo.Payment ADD ShiftID UNIQUEIDENTIFIER NULL;
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Payment_CollectedByStaff')
BEGIN
    ALTER TABLE dbo.Payment WITH CHECK
    ADD CONSTRAINT FK_Payment_CollectedByStaff
        FOREIGN KEY (CollectedByStaffID) REFERENCES dbo.Staff(StaffID);
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Payment_StaffShift')
BEGIN
    ALTER TABLE dbo.Payment WITH CHECK
    ADD CONSTRAINT FK_Payment_StaffShift
        FOREIGN KEY (ShiftID) REFERENCES dbo.StaffShift(ShiftID);
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Payment_ShiftID' AND object_id = OBJECT_ID(N'dbo.Payment'))
BEGIN
    CREATE INDEX IX_Payment_ShiftID ON dbo.Payment(ShiftID);
END
GO
