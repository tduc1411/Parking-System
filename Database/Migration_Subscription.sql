USE ParkingManagement;
GO
SET XACT_ABORT ON;
GO
/* 1. Gói do Admin bán */
IF OBJECT_ID(N'dbo.SubscriptionPlan', N'U') IS NULL
BEGIN
CREATE TABLE dbo.SubscriptionPlan (
PlanID UNIQUEIDENTIFIER NOT NULL CONSTRAINT
DF_SubscriptionPlan_PlanID DEFAULT NEWID(),
PlanName NVARCHAR(100) NOT NULL,
VehicleType NVARCHAR(50) NOT NULL,
DurationDays INT NOT NULL,
Price DECIMAL(10,2) NOT NULL,
Description NVARCHAR(500) NULL,
IsActive BIT NOT NULL CONSTRAINT
DF_SubscriptionPlan_IsActive DEFAULT 1,
CreatedDate DATETIME NOT NULL CONSTRAINT
DF_SubscriptionPlan_CreatedDate DEFAULT GETDATE(),
UpdatedDate DATETIME NULL,
CONSTRAINT PK_SubscriptionPlan PRIMARY KEY (PlanID),
CONSTRAINT CK_SubscriptionPlan_Duration CHECK (DurationDays BETWEEN 1
AND 366),
CONSTRAINT CK_SubscriptionPlan_Price CHECK (Price > 0)
);
END
GO
/* 2. Một lần mua gói cho một xe */
IF OBJECT_ID(N'dbo.CustomerSubscription', N'U') IS NULL
BEGIN
CREATE TABLE dbo.CustomerSubscription (
SubscriptionID UNIQUEIDENTIFIER NOT NULL CONSTRAINT
DF_CustomerSubscription_ID DEFAULT NEWID(),
CustomerID UNIQUEIDENTIFIER NOT NULL,
VehicleID UNIQUEIDENTIFIER NOT NULL,
PlanID UNIQUEIDENTIFIER NOT NULL,
PricePaid DECIMAL(10,2) NOT NULL,
DurationDays INT NOT NULL,
StartDate DATETIME NULL,
EndDate DATETIME NULL,
Status NVARCHAR(20) NOT NULL CONSTRAINT
DF_CustomerSubscription_Status DEFAULT N'PendingPayment',
CreatedDate DATETIME NOT NULL CONSTRAINT
DF_CustomerSubscription_Created DEFAULT GETDATE(),
ActivatedDate DATETIME NULL,
CancelledDate DATETIME NULL,
Note NVARCHAR(500) NULL,
CONSTRAINT PK_CustomerSubscription PRIMARY KEY (SubscriptionID),
CONSTRAINT FK_CustomerSubscription_Customer FOREIGN KEY (CustomerID)
REFERENCES dbo.Customer(CustomerID),
CONSTRAINT FK_CustomerSubscription_Vehicle FOREIGN KEY (VehicleID)
REFERENCES dbo.Vehicle(VehicleID),
CONSTRAINT FK_CustomerSubscription_Plan FOREIGN KEY (PlanID)
REFERENCES dbo.SubscriptionPlan(PlanID),
CONSTRAINT CK_CustomerSubscription_Status CHECK (Status IN
(N'PendingPayment', N'Active', N'Expired', N'Cancelled')),
CONSTRAINT CK_CustomerSubscription_Dates CHECK (
(Status = N'PendingPayment' AND StartDate IS NULL AND EndDate
IS NULL)
OR (Status IN (N'Active', N'Expired') AND StartDate IS NOT NULL
AND EndDate > StartDate)
OR (Status = N'Cancelled'))
);
END
GO
/* BR-SUB-03: mỗi xe tối đa một gói đang chờ thanh toán */
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name =
N'UX_CustomerSubscription_OnePending'
AND object_id = OBJECT_ID(N'dbo.CustomerSubscription'))
CREATE UNIQUE INDEX UX_CustomerSubscription_OnePending
ON dbo.CustomerSubscription(VehicleID) WHERE Status =
N'PendingPayment';
GO
/* Tra cứu nhanh "xe này có gói hiệu lực không" khi check-out */
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name =
N'IX_CustomerSubscription_Vehicle_Status'
AND object_id = OBJECT_ID(N'dbo.CustomerSubscription'))
CREATE INDEX IX_CustomerSubscription_Vehicle_Status
ON dbo.CustomerSubscription(VehicleID, Status) INCLUDE (StartDate,
EndDate);
GO
/* 3. Một lần thử thanh toán */
IF OBJECT_ID(N'dbo.PaymentTransaction', N'U') IS NULL
BEGIN
CREATE TABLE dbo.PaymentTransaction (
TransactionID UNIQUEIDENTIFIER NOT NULL CONSTRAINT
DF_PaymentTransaction_ID DEFAULT NEWID(),
TxnRef VARCHAR(50) NOT NULL,
SubscriptionID UNIQUEIDENTIFIER NOT NULL,
Amount DECIMAL(10,2) NOT NULL,
Provider NVARCHAR(20) NOT NULL,
Status NVARCHAR(20) NOT NULL CONSTRAINT
DF_PaymentTransaction_Status DEFAULT N'Pending',
CreatedDate DATETIME NOT NULL CONSTRAINT
DF_PaymentTransaction_Created DEFAULT GETDATE(),
ExpiresAt DATETIME NOT NULL,
CompletedDate DATETIME NULL,
ProviderTxnNo VARCHAR(50) NULL,
ResponseCode VARCHAR(10) NULL,
CONSTRAINT PK_PaymentTransaction PRIMARY KEY (TransactionID),
CONSTRAINT UQ_PaymentTransaction_TxnRef UNIQUE (TxnRef),
CONSTRAINT FK_PaymentTransaction_Subscription FOREIGN KEY
(SubscriptionID)
REFERENCES dbo.CustomerSubscription(SubscriptionID),
CONSTRAINT CK_PaymentTransaction_Amount CHECK (Amount > 0),
CONSTRAINT CK_PaymentTransaction_Provider CHECK (Provider IN
(N'Counter', N'VNPay')),
CONSTRAINT CK_PaymentTransaction_Status CHECK (Status IN
(N'Pending', N'Success', N'Failed', N'Expired'))
);
END
GO
/* BR-SUB-06: một gói chỉ có tối đa một giao dịch thành công */
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name =
N'UX_PaymentTransaction_OneSuccess'
AND object_id = OBJECT_ID(N'dbo.PaymentTransaction'))
CREATE UNIQUE INDEX UX_PaymentTransaction_OneSuccess
ON dbo.PaymentTransaction(SubscriptionID) WHERE Status = N'Success';
GO
/* 4a. Payment: thêm SubscriptionID */
IF COL_LENGTH(N'dbo.Payment', N'SubscriptionID') IS NULL
ALTER TABLE dbo.Payment ADD SubscriptionID UNIQUEIDENTIFIER NULL;
GO
/* 4b. Payment.RegistrationID cho phép NULL.
SQL Server không cho ALTER COLUMN một cột đang có khóa ngoại,
18 / 109nên phải tìm tên khóa ngoại (tên tự sinh), gỡ nó, sửa cột, rồi tạo lại có
tên. */
IF EXISTS (SELECT 1 FROM sys.columns
WHERE object_id = OBJECT_ID(N'dbo.Payment') AND name =
N'RegistrationID' AND is_nullable = 0)
BEGIN
DECLARE @fk SYSNAME, @sql NVARCHAR(400);
SELECT @fk = fk.name
FROM sys.foreign_keys fk
JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id =
fk.object_id
JOIN sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id
= fkc.parent_column_id
WHERE fk.parent_object_id = OBJECT_ID(N'dbo.Payment') AND c.name =
N'RegistrationID';
IF @fk IS NOT NULL
BEGIN
SET @sql = N'ALTER TABLE dbo.Payment DROP CONSTRAINT ' +
QUOTENAME(@fk);
EXEC sp_executesql @sql;
END
ALTER TABLE dbo.Payment ALTER COLUMN RegistrationID UNIQUEIDENTIFIER
NULL;
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name =
N'FK_Payment_Registration')
ALTER TABLE dbo.Payment WITH CHECK ADD CONSTRAINT FK_Payment_Registration
FOREIGN KEY (RegistrationID) REFERENCES
dbo.ParkingRegistration(RegistrationID);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name =
N'FK_Payment_Subscription')
ALTER TABLE dbo.Payment WITH CHECK ADD CONSTRAINT FK_Payment_Subscription
FOREIGN KEY (SubscriptionID) REFERENCES
dbo.CustomerSubscription(SubscriptionID);
GO
/* Exclusive arc: đúng một trong hai */
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name =
N'CK_Payment_ExactlyOneTarget')
ALTER TABLE dbo.Payment WITH CHECK ADD CONSTRAINT
CK_Payment_ExactlyOneTarget CHECK (
(RegistrationID IS NOT NULL AND SubscriptionID IS NULL)
OR (RegistrationID IS NULL AND SubscriptionID IS NOT NULL));
GO
/* BR-SUB-06 lớp thứ hai: một gói chỉ sinh một dòng Payment */
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name =
N'UX_Payment_Subscription'
AND object_id = OBJECT_ID(N'dbo.Payment'))
CREATE UNIQUE INDEX UX_Payment_Subscription
ON dbo.Payment(SubscriptionID) WHERE SubscriptionID IS NOT NULL;
GO
/* 5. Dữ liệu mẫu: mỗi loại xe đang có giá thì có một gói 30 ngày, giá = 120
giờ gửi thường */
IF NOT EXISTS (SELECT 1 FROM dbo.SubscriptionPlan)
INSERT INTO dbo.SubscriptionPlan (PlanName, VehicleType, DurationDays,
Price, Description)
SELECT N'Vé tháng ' + p.VehicleType, p.VehicleType, 30,
ROUND(p.PricePerHour * 120, -3),
N'Dữ liệu mẫu'
FROM dbo.ParkingPrices p
WHERE p.IsActive = 1;
GO
/* Kiểm tra */
SELECT PlanName, VehicleType, DurationDays, Price FROM dbo.SubscriptionPlan;
SELECT name FROM sys.foreign_keys WHERE parent_object_id =
OBJECT_ID(N'dbo.Payment');