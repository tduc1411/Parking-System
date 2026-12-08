/* ===========================================================================
   Migration: các cột mới cho nghiệp vụ (chạy 1 lần trên database ParkingManagement)
   Script có thể chạy lại nhiều lần (có kiểm tra tồn tại).
   =========================================================================== */
USE ParkingManagement;
GO

-- 1. Giá chốt lúc vào bãi + hạn giữ chỗ
IF COL_LENGTH('ParkingRegistration', 'PricePerHour') IS NULL
    ALTER TABLE ParkingRegistration ADD PricePerHour decimal(10,2) NULL;
IF COL_LENGTH('ParkingRegistration', 'ReservedUntil') IS NULL
    ALTER TABLE ParkingRegistration ADD ReservedUntil datetime NULL;
GO

-- Các lượt đang đỗ cũ: chốt giá theo bảng giá hiện tại để không bị NULL
UPDATE r
SET r.PricePerHour = p.PricePerHour
FROM ParkingRegistration r
JOIN Vehicle v ON v.VehicleID = r.VehicleID
JOIN ParkingPrice p ON p.VehicleType = v.VehicleType AND p.IsActive = 1
WHERE r.PricePerHour IS NULL AND r.Status IN ('Active', 'CheckedIn', 'InUse');
GO

-- Thống nhất trạng thái cũ "InUse" của registration thành "Active"
UPDATE ParkingRegistration SET Status = 'Active' WHERE Status IN ('InUse', 'CheckedIn');
GO

-- 2. Chi tiết thanh toán (giảm giá / phụ thu / người thu)
IF COL_LENGTH('Payment', 'BaseAmount') IS NULL
    ALTER TABLE Payment ADD BaseAmount decimal(10,2) NOT NULL CONSTRAINT DF_Payment_BaseAmount DEFAULT 0;
IF COL_LENGTH('Payment', 'DiscountAmount') IS NULL
    ALTER TABLE Payment ADD DiscountAmount decimal(10,2) NOT NULL CONSTRAINT DF_Payment_Discount DEFAULT 0;
IF COL_LENGTH('Payment', 'SurchargeAmount') IS NULL
    ALTER TABLE Payment ADD SurchargeAmount decimal(10,2) NOT NULL CONSTRAINT DF_Payment_Surcharge DEFAULT 0;
IF COL_LENGTH('Payment', 'AdjustmentReason') IS NULL
    ALTER TABLE Payment ADD AdjustmentReason nvarchar(200) NULL;
IF COL_LENGTH('Payment', 'ProcessedByStaffID') IS NULL
    ALTER TABLE Payment ADD ProcessedByStaffID uniqueidentifier NULL;
GO
UPDATE Payment SET BaseAmount = Amount WHERE BaseAmount = 0 AND Amount > 0;
GO

-- 3. Nhân viên: khóa tài khoản thay vì xóa
IF COL_LENGTH('Staff', 'IsActive') IS NULL
    ALTER TABLE Staff ADD IsActive bit NOT NULL CONSTRAINT DF_Staff_IsActive DEFAULT 1;
GO

-- 4. Khách: bắt buộc đổi mật khẩu tạm
IF COL_LENGTH('Customer', 'MustChangePassword') IS NULL
    ALTER TABLE Customer ADD MustChangePassword bit NOT NULL CONSTRAINT DF_Customer_MustChangePwd DEFAULT 0;
GO

-- 5. Slot: loại xe được phép đỗ (NULL = mọi loại)
IF COL_LENGTH('ParkingSlot', 'AllowedVehicleType') IS NULL
    ALTER TABLE ParkingSlot ADD AllowedVehicleType nvarchar(50) NULL;
GO

-- 6. Khiếu nại gắn với lượt đỗ xe
IF COL_LENGTH('CustomerReport', 'RegistrationID') IS NULL
BEGIN
    ALTER TABLE CustomerReport ADD RegistrationID uniqueidentifier NULL;
    ALTER TABLE CustomerReport ADD CONSTRAINT FK_CustomerReport_Registration
        FOREIGN KEY (RegistrationID) REFERENCES ParkingRegistration(RegistrationID);
END
GO
