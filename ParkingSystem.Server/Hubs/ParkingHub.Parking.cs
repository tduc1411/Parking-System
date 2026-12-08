using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ParkingSystem.Server.Models;
using ParkingSystem.Server.Services;
using ParkingSystem.Shared.DTOs;

namespace ParkingSystem.Server.Hubs
{
    /// <summary>
    /// Luồng vào bãi: check-in tại quầy (Active ngay), khách giữ chỗ (Reserved), staff xác nhận xe đến, hủy giữ chỗ.
    /// Giữ chỗ KHÔNG tính tiền; thời gian đỗ chỉ bắt đầu khi staff xác nhận xe đến.
    /// </summary>
    public partial class ParkingHub
    {
        // ============ HELPERS ============

        private BillingOptions Billing => BillingOptions.From(_configuration);

        private int ReservationMinutes =>
            int.TryParse(_configuration["Parking:ReservationMinutes"], out var v) && v > 0 ? v : 30;

        private int MaxReservationsPerCustomer =>
            int.TryParse(_configuration["Parking:MaxReservationsPerCustomer"], out var v) && v > 0 ? v : 2;

        /// <summary>Id nhân viên đang thao tác (null nếu là Admin hoặc không phải Staff).</summary>
        private Guid? CurrentStaffId()
        {
            if (Context.User?.IsInRole("Staff") != true) return null;
            return Guid.TryParse(Context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id)
                ? id
                : (Guid?)null;
        }

        private static string GenerateTempPassword()
        {
            const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";
            var chars = new char[8];
            for (var i = 0; i < chars.Length; i++)
                chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
            return new string(chars);
        }

        /// <summary>Bảng giá đang áp dụng của loại xe (so khớp không phân biệt hoa thường theo collation SQL).</summary>
        private async Task<ParkingPrice?> GetActivePriceAsync(string? vehicleType)
        {
            if (string.IsNullOrWhiteSpace(vehicleType)) return null;
            var type = vehicleType.Trim();
            return await _context.ParkingPrices.FirstOrDefaultAsync(p => p.VehicleType == type && p.IsActive);
        }

        /// <summary>Loại xe cho slot: rỗng = mọi loại; nếu có thì phải có trong bảng giá (đang áp dụng).</summary>
        private async Task<(bool Ok, string? Value)> NormalizeAllowedVehicleTypeAsync(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return (true, null);
            var price = await GetActivePriceAsync(input);
            return price == null ? (false, null) : (true, price.VehicleType);
        }

        private static string? SlotMismatchMessage(ParkingSlot slot, string? vehicleType)
        {
            if (string.IsNullOrWhiteSpace(slot.AllowedVehicleType)) return null;
            return string.Equals(slot.AllowedVehicleType.Trim(), vehicleType?.Trim(), StringComparison.OrdinalIgnoreCase)
                ? null
                : $"Chỗ {slot.SlotCode} chỉ dành cho {slot.AllowedVehicleType}";
        }

        private Task<ParkingRegistration?> FindOpenRegistrationAsync(Guid vehicleId) =>
            _context.ParkingRegistrations
                .Include(r => r.Slot)
                .FirstOrDefaultAsync(r => r.VehicleId == vehicleId &&
                    (r.Status == "Active" || r.Status == "CheckedIn" || r.Status == "Reserved"));

        private static RegisterParkingResponse RegFail(string message) =>
            new() { Success = false, Message = message };

        private async Task<ParkingSlotDto> BuildSlotDtoAsync(Guid slotId)
        {
            var slot = await _context.ParkingSlots
                .AsNoTracking()
                .Include(s => s.ParkingRegistrations
                    .Where(r => r.Status == "Active" || r.Status == "CheckedIn" || r.Status == "Reserved"))
                .ThenInclude(r => r.Vehicle)
                .ThenInclude(v => v.Customer)
                .FirstAsync(s => s.SlotId == slotId);

            var reg = slot.ParkingRegistrations.FirstOrDefault();
            return new ParkingSlotDto
            {
                SlotId = slot.SlotId,
                SlotCode = slot.SlotCode,
                Status = slot.Status,
                CurrentRegistrationId = reg?.RegistrationId,
                VehiclePlateNumber = reg?.Vehicle?.PlateNumber,
                VehicleType = reg?.Vehicle?.VehicleType,
                CustomerId = reg?.Vehicle?.CustomerId,
                CustomerName = reg?.Vehicle?.Customer?.FullName,
                CustomerPhone = reg?.Vehicle?.Customer?.Phone,
                CheckInTime = reg?.Status == "Reserved" ? null : reg?.CheckInTime,
                ReservedUntil = reg?.ReservedUntil
            };
        }

        /// <summary>
        /// Phí cơ bản của một lượt đỗ (dùng giá đã chốt lúc vào bãi). Trả null nếu không có bảng giá.
        /// </summary>
        private async Task<(decimal PricePerHour, decimal Amount)?> ComputeFeeAsync(
            ParkingRegistration registration, DateTime checkOutTime)
        {
            decimal? pricePerHour = registration.PricePerHour;
            if (pricePerHour == null)
            {
                // Dữ liệu cũ chưa có giá chốt: dùng giá hiện tại của loại xe
                if (registration.Vehicle == null)
                    await _context.Entry(registration).Reference(r => r.Vehicle).LoadAsync();

                var price = await GetActivePriceAsync(registration.Vehicle?.VehicleType);
                pricePerHour = price?.PricePerHour;
            }

            if (pricePerHour == null) return null;

            var amount = ParkingFeeCalculator.Calculate(
                registration.CheckInTime, checkOutTime, pricePerHour.Value, Billing);
            return (pricePerHour.Value, amount);
        }

        // ============ CHECK-IN TẠI QUẦY (staff) ============

        /// <summary>
        /// Staff đăng ký xe vào bãi: xe vào là tính tiền ngay (Active). Giá/giờ được chốt tại thời điểm này.
        /// </summary>
        public async Task<RegisterParkingResponse> StaffRegisterParking(StaffRegisterParkingRequest request)
        {
            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                var slot = await _context.ParkingSlots.FindAsync(request.SlotId);
                if (slot == null) return RegFail("Không tìm thấy chỗ đỗ");
                if (slot.Status != "Available") return RegFail("Chỗ đỗ này đã được sử dụng");

                // 1. Khách hàng
                Customer customer;
                string? tempPassword = null;

                if (request.CustomerId.HasValue)
                {
                    var found = await _context.Customers.FindAsync(request.CustomerId.Value);
                    if (found == null || found.IsDeleted) return RegFail("Không tìm thấy khách hàng");
                    customer = found;
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(request.CustomerName)) return RegFail("Vui lòng nhập tên khách hàng");
                    if (string.IsNullOrWhiteSpace(request.CustomerPhone)) return RegFail("Vui lòng nhập số điện thoại");

                    var phone = request.CustomerPhone.Trim();
                    if (await _context.Customers.AnyAsync(c => c.Phone == phone && !c.IsDeleted))
                        return RegFail("Số điện thoại này đã được đăng ký. Vui lòng kiểm tra lại.");

                    // Mật khẩu tạm ngẫu nhiên, khách bắt buộc đổi ở lần đăng nhập đầu
                    tempPassword = GenerateTempPassword();
                    customer = new Customer
                    {
                        CustomerId = Guid.NewGuid(),
                        FullName = request.CustomerName.Trim(),
                        Phone = phone,
                        Email = request.CustomerEmail,
                        PasswordHash = BCrypt.Net.BCrypt.HashPassword(tempPassword),
                        MustChangePassword = true
                    };
                    _context.Customers.Add(customer);
                }

                // 2. Xe
                Vehicle vehicle;
                if (request.VehicleId.HasValue)
                {
                    var found = await _context.Vehicles.FindAsync(request.VehicleId.Value);
                    if (found == null) return RegFail("Không tìm thấy xe");
                    if (found.CustomerId != customer.CustomerId) return RegFail("Xe này không thuộc khách hàng đã chọn");
                    vehicle = found;
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(request.PlateNumber)) return RegFail("Vui lòng nhập biển số xe");

                    var plate = request.PlateNumber.Trim();
                    var existingVehicle = await _context.Vehicles
                        .Include(v => v.Customer)
                        .FirstOrDefaultAsync(v => v.PlateNumber == plate);

                    if (existingVehicle != null)
                    {
                        if (existingVehicle.CustomerId == customer.CustomerId)
                        {
                            vehicle = existingVehicle;
                        }
                        else if (existingVehicle.Customer.IsDeleted)
                        {
                            // Chủ cũ đã bị xóa: chuyển xe cho khách hiện tại
                            existingVehicle.CustomerId = customer.CustomerId;
                            vehicle = existingVehicle;
                        }
                        else
                        {
                            return RegFail($"Biển số {plate} đang thuộc khách hàng khác. Nếu xe đã đổi chủ, nhờ quản trị viên chuyển quyền sở hữu.");
                        }
                    }
                    else
                    {
                        var newTypePrice = await GetActivePriceAsync(request.VehicleType);
                        if (newTypePrice == null) return RegFail("Loại xe không hợp lệ hoặc chưa có bảng giá");

                        vehicle = new Vehicle
                        {
                            VehicleId = Guid.NewGuid(),
                            PlateNumber = plate,
                            VehicleType = newTypePrice.VehicleType,
                            CustomerId = customer.CustomerId
                        };
                        _context.Vehicles.Add(vehicle);
                    }
                }

                // 3. Điều kiện nghiệp vụ
                var openReg = await FindOpenRegistrationAsync(vehicle.VehicleId);
                if (openReg != null)
                {
                    var what = openReg.Status == "Reserved"
                        ? "đang giữ chỗ (hãy dùng 'Xác nhận xe đến')"
                        : "đang đỗ";
                    return RegFail($"Xe {vehicle.PlateNumber} {what} ở chỗ {openReg.Slot?.SlotCode}.");
                }

                var price = await GetActivePriceAsync(vehicle.VehicleType);
                if (price == null)
                    return RegFail($"Chưa có bảng giá cho loại xe '{vehicle.VehicleType ?? "(trống)"}'. Hãy cập nhật loại xe hoặc nhờ quản trị viên cấu hình giá.");

                var mismatch = SlotMismatchMessage(slot, vehicle.VehicleType);
                if (mismatch != null) return RegFail(mismatch);

                // 4. Chiếm slot nguyên tử (chống 2 người cùng đăng ký một chỗ)
                var claimed = await _context.ParkingSlots
                    .Where(s => s.SlotId == request.SlotId && s.Status == "Available")
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "InUse"));
                if (claimed == 0) return RegFail("Chỗ đỗ này đã được sử dụng");
                slot.Status = "InUse";

                // 5. Tạo lượt đỗ với giá chốt
                Guid? staffId = CurrentStaffId();
                if (staffId == null && request.StaffId != Guid.Empty &&
                    await _context.Staff.AnyAsync(s => s.StaffId == request.StaffId))
                {
                    staffId = request.StaffId;
                }

                var registration = new ParkingRegistration
                {
                    RegistrationId = Guid.NewGuid(),
                    VehicleId = vehicle.VehicleId,
                    SlotId = request.SlotId,
                    StaffId = staffId,
                    CheckInTime = DateTime.Now,
                    Status = "Active",
                    PricePerHour = price.PricePerHour
                };
                _context.ParkingRegistrations.Add(registration);

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                var slotDto = await BuildSlotDtoAsync(request.SlotId);
                var response = new RegisterParkingResponse
                {
                    Success = true,
                    Message = "Đăng ký chỗ đỗ thành công",
                    RegistrationId = registration.RegistrationId,
                    CustomerId = customer.CustomerId,
                    VehicleId = vehicle.VehicleId,
                    CheckInTime = registration.CheckInTime,
                    UpdatedSlot = slotDto,
                    TemporaryPassword = tempPassword
                };

                // Không broadcast mật khẩu tạm cho các client khác
                var broadcast = new RegisterParkingResponse
                {
                    Success = true,
                    Message = response.Message,
                    RegistrationId = response.RegistrationId,
                    CustomerId = response.CustomerId,
                    VehicleId = response.VehicleId,
                    CheckInTime = response.CheckInTime,
                    UpdatedSlot = slotDto
                };
                await Clients.All.SendAsync("OnParkingRegistered", broadcast);
                await Clients.All.SendAsync("OnSlotUpdated", slotDto);

                return response;
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error in StaffRegisterParking");
                return RegFail($"Lỗi server: {ex.Message}");
            }
        }

        // ============ KHÁCH GIỮ CHỖ ============

        /// <summary>
        /// Khách giữ chỗ trước: slot chuyển sang Reserved đến hạn ReservedUntil, KHÔNG tính tiền.
        /// Hết hạn mà xe chưa đến thì tự hủy (NotificationBackgroundService).
        /// </summary>
        public async Task<RegisterParkingResponse> RegisterParkingCustomer(RegisterParkingRequest request)
        {
            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                if (!request.CustomerId.HasValue || !request.VehicleId.HasValue)
                    return RegFail("Thiếu thông tin khách hàng hoặc xe");

                var customer = await _context.Customers.FindAsync(request.CustomerId.Value);
                if (customer == null || customer.IsDeleted) return RegFail("Không tìm thấy khách hàng");

                var vehicle = await _context.Vehicles.FirstOrDefaultAsync(v => v.VehicleId == request.VehicleId.Value);
                if (vehicle == null) return RegFail("Không tìm thấy xe");
                if (vehicle.CustomerId != customer.CustomerId) return RegFail("Xe này không thuộc về bạn");

                var openReg = await FindOpenRegistrationAsync(vehicle.VehicleId);
                if (openReg != null)
                {
                    return RegFail($"Xe này đang {(openReg.Status == "Reserved" ? "giữ chỗ" : "đỗ")} ở chỗ {openReg.Slot?.SlotCode}. Vui lòng hoàn tất hoặc hủy trước khi đăng ký chỗ mới.");
                }

                var reservedCount = await _context.ParkingRegistrations.CountAsync(r =>
                    r.Status == "Reserved" && r.Vehicle.CustomerId == customer.CustomerId);
                if (reservedCount >= MaxReservationsPerCustomer)
                    return RegFail($"Bạn chỉ được giữ tối đa {MaxReservationsPerCustomer} chỗ cùng lúc");

                var slot = await _context.ParkingSlots.FindAsync(request.SlotId);
                if (slot == null) return RegFail("Không tìm thấy chỗ đỗ");
                if (slot.Status != "Available") return RegFail("Chỗ đỗ này đã được sử dụng");

                var price = await GetActivePriceAsync(vehicle.VehicleType);
                if (price == null)
                    return RegFail($"Chưa có bảng giá cho loại xe '{vehicle.VehicleType ?? "(trống)"}'. Vui lòng cập nhật loại xe.");

                var mismatch = SlotMismatchMessage(slot, vehicle.VehicleType);
                if (mismatch != null) return RegFail(mismatch);

                var claimed = await _context.ParkingSlots
                    .Where(s => s.SlotId == request.SlotId && s.Status == "Available")
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Reserved"));
                if (claimed == 0) return RegFail("Chỗ đỗ này đã được sử dụng");
                slot.Status = "Reserved";

                var now = DateTime.Now;
                var until = now.AddMinutes(ReservationMinutes);
                var registration = new ParkingRegistration
                {
                    RegistrationId = Guid.NewGuid(),
                    VehicleId = vehicle.VehicleId,
                    SlotId = request.SlotId,
                    CheckInTime = now, // chỉ là mốc tạo; thời gian đỗ thật bắt đầu khi staff xác nhận xe đến
                    Status = "Reserved",
                    ReservedUntil = until
                };
                _context.ParkingRegistrations.Add(registration);

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                var slotDto = await BuildSlotDtoAsync(request.SlotId);
                var response = new RegisterParkingResponse
                {
                    Success = true,
                    Message = $"Đã giữ chỗ {slot.SlotCode} đến {until:HH:mm dd/MM}. Vui lòng đưa xe đến bãi trước thời hạn; thời gian đỗ và phí chỉ tính từ khi nhân viên xác nhận xe vào bãi.",
                    RegistrationId = registration.RegistrationId,
                    CustomerId = customer.CustomerId,
                    VehicleId = vehicle.VehicleId,
                    CheckInTime = null,
                    ReservedUntil = until,
                    UpdatedSlot = slotDto
                };

                await Clients.All.SendAsync("OnParkingRegistered", response);
                await Clients.All.SendAsync("OnSlotUpdated", slotDto);

                return response;
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error reserving slot");
                return RegFail($"Lỗi server: {ex.Message}");
            }
        }

        // ============ STAFF XÁC NHẬN XE ĐẾN ============

        /// <summary>
        /// Xe đến bãi: Reserved → Active. Từ đây mới tính thời gian đỗ và chốt giá/giờ.
        /// </summary>
        public async Task<ReservationActionResponse> ConfirmArrival(Guid registrationId)
        {
            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                var reg = await _context.ParkingRegistrations
                    .Include(r => r.Slot)
                    .Include(r => r.Vehicle)
                    .FirstOrDefaultAsync(r => r.RegistrationId == registrationId);

                if (reg == null)
                    return new ReservationActionResponse { Success = false, Message = "Không tìm thấy lượt giữ chỗ" };
                if (reg.Status != "Reserved")
                    return new ReservationActionResponse { Success = false, Message = "Lượt này không ở trạng thái giữ chỗ" };

                var price = await GetActivePriceAsync(reg.Vehicle.VehicleType);
                if (price == null)
                    return new ReservationActionResponse
                    {
                        Success = false,
                        Message = $"Chưa có bảng giá cho loại xe '{reg.Vehicle.VehicleType ?? "(trống)"}'"
                    };

                var now = DateTime.Now;
                var staffId = CurrentStaffId();
                var pricePerHour = (decimal?)price.PricePerHour;

                var updated = await _context.ParkingRegistrations
                    .Where(r => r.RegistrationId == registrationId && r.Status == "Reserved")
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(r => r.Status, "Active")
                        .SetProperty(r => r.CheckInTime, now)
                        .SetProperty(r => r.PricePerHour, pricePerHour)
                        .SetProperty(r => r.StaffId, staffId)
                        .SetProperty(r => r.ReservedUntil, (DateTime?)null));
                if (updated == 0)
                    return new ReservationActionResponse { Success = false, Message = "Lượt giữ chỗ đã được xử lý trước đó" };

                await _context.ParkingSlots
                    .Where(s => s.SlotId == reg.SlotId && s.Status == "Reserved")
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "InUse"));

                await transaction.CommitAsync();

                var slotDto = await BuildSlotDtoAsync(reg.SlotId);
                await Clients.All.SendAsync("OnSlotUpdated", slotDto);
                await Clients.User(reg.Vehicle.CustomerId.ToString()).SendAsync("ReceiveNotification", new
                {
                    Title = "Xe đã vào bãi",
                    Message = $"Xe {reg.Vehicle.PlateNumber} đã được xác nhận vào chỗ {reg.Slot.SlotCode}. Thời gian đỗ bắt đầu tính từ bây giờ.",
                    Type = "info",
                    Timestamp = now
                });

                return new ReservationActionResponse
                {
                    Success = true,
                    Message = "Đã xác nhận xe vào bãi",
                    UpdatedSlot = slotDto
                };
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error confirming arrival");
                return new ReservationActionResponse { Success = false, Message = $"Lỗi server: {ex.Message}" };
            }
        }

        // ============ HỦY GIỮ CHỖ ============

        /// <summary>Khách (của mình) hoặc staff/admin hủy lượt giữ chỗ chưa vào bãi. Không phát sinh phí.</summary>
        public async Task<ReservationActionResponse> CancelReservation(Guid registrationId)
        {
            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                var reg = await _context.ParkingRegistrations
                    .Include(r => r.Slot)
                    .FirstOrDefaultAsync(r => r.RegistrationId == registrationId);

                if (reg == null)
                    return new ReservationActionResponse { Success = false, Message = "Không tìm thấy lượt giữ chỗ" };
                if (reg.Status != "Reserved")
                    return new ReservationActionResponse { Success = false, Message = "Chỉ hủy được lượt đang giữ chỗ. Xe đã vào bãi thì cần check-out." };

                var now = DateTime.Now;
                var updated = await _context.ParkingRegistrations
                    .Where(r => r.RegistrationId == registrationId && r.Status == "Reserved")
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(r => r.Status, "Cancelled")
                        .SetProperty(r => r.CheckOutTime, (DateTime?)now));
                if (updated == 0)
                    return new ReservationActionResponse { Success = false, Message = "Lượt giữ chỗ đã được xử lý trước đó" };

                await _context.ParkingSlots
                    .Where(s => s.SlotId == reg.SlotId && s.Status == "Reserved")
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Available"));

                await transaction.CommitAsync();

                var slotDto = await BuildSlotDtoAsync(reg.SlotId);
                await Clients.All.SendAsync("OnSlotUpdated", slotDto);

                return new ReservationActionResponse
                {
                    Success = true,
                    Message = "Đã hủy giữ chỗ",
                    UpdatedSlot = slotDto
                };
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error cancelling reservation");
                return new ReservationActionResponse { Success = false, Message = $"Lỗi server: {ex.Message}" };
            }
        }
    }
}
