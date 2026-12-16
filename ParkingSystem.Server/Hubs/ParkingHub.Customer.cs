using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ParkingSystem.Server.Models;
using ParkingSystem.Shared.DTOs;
using ParkingSystem.Shared.Validation;
namespace ParkingSystem.Server.Hubs
{
    public partial class ParkingHub 
    {

        // Đăng ký Customer
        public async Task<AuthResult> RegisterCustomer(RegisterRequest request)
        {
            var result = await RegisterCustomerCore(request);
            if (result.Success && result.UserInfo != null)
            {
                result.Token = _tokens.CreateToken(result.UserInfo);
            }
            return result;
        }

        private async Task<AuthResult> RegisterCustomerCore(RegisterRequest request)
        {
            try
            {

                // Kiểm tra trùng
                var exists = await _context.Customers
                    .AnyAsync(c => c.Phone == request.Phone );

                if (exists)
                {
                    return new AuthResult
                    {
                        Success = false,
                        Message = "Số điện thoại đã tồn tại!"
                    };
                }

                // Tạo customer mới
                var customer = new Customer
                {
                    CustomerId = Guid.NewGuid(),
                    FullName = request.FullName,
                    Phone = request.Phone,
                    Email = request.Email,
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password)
                };

                _context.Customers.Add(customer);
                await _context.SaveChangesAsync();

                return new AuthResult
                {
                    Success = true,
                    Message = "Đăng ký thành công!",
                    UserInfo = new UserInfo
                    {
                        UserId = customer.CustomerId,
                        FullName = customer.FullName,
                        UserType = "Customer",
                        Email = customer.Email,
                        Phone = customer.Phone
                    }
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error registering customer");
                return new AuthResult { Success = false, Message = "Lỗi hệ thống!" };
            }
        }

        // Đăng nhập
        public async Task<AuthResult> Login(LoginRequest request)
        {
            var result = await LoginCore(request);
            if (result.Success && result.UserInfo != null)
            {
                result.Token = _tokens.CreateToken(result.UserInfo);
            }
            return result;
        }

        private bool IsAdminLogin(LoginRequest request)
        {
            var adminUser = _configuration["Admin:Username"];
            var adminHash = _configuration["Admin:PasswordHash"];
            if (string.IsNullOrWhiteSpace(adminUser) || string.IsNullOrWhiteSpace(adminHash))
                return false;

            return request.UsernameOrEmail == adminUser
                   && !string.IsNullOrEmpty(request.Password)
                   && BCrypt.Net.BCrypt.Verify(request.Password, adminHash);
        }

        private async Task<AuthResult> LoginCore(LoginRequest request)
        {
            try
            {

            if (IsAdminLogin(request))
            {
                return new AuthResult
                {
                    Success = true,
                    UserInfo = new UserInfo
                    {
                        UserId = Guid.Empty, // Or a specific admin GUID
                        FullName = "System Admin",
                        Email = "admin@parking.com",
                        UserType = "Admin"
                    }
                };
             }
            else
                {
                    if (request.IsStaff)
                    {
                        // Login Staff
                        var staff = await _context.Staff
                            .FirstOrDefaultAsync(s => s.Username == request.UsernameOrEmail);

                        if (staff == null || !BCrypt.Net.BCrypt.Verify(request.Password, staff.PasswordHash))
                        {
                            return new AuthResult
                            {
                                Success = false,
                                Message = "Tên đăng nhập hoặc mật khẩu không đúng!"
                            };
                        }

                        return new AuthResult
                        {
                            Success = true,
                            Message = "Đăng nhập thành công!",
                            UserInfo = new UserInfo
                            {
                                UserId = staff.StaffId,
                                FullName = staff.FullName,
                                UserType = "Staff"
                            }
                        };
                    }
                    else
                    {
                        // Login Customer
                        var customer = await _context.Customers
                            .FirstOrDefaultAsync(c => !c.IsDeleted &&
                                                      (c.Email == request.UsernameOrEmail ||
                                                       c.Phone == request.UsernameOrEmail));

                        if (customer == null || !BCrypt.Net.BCrypt.Verify(request.Password, customer.PasswordHash))
                        {
                            return new AuthResult
                            {
                                Success = false,
                                Message = "Email/SĐT hoặc mật khẩu không đúng!"
                            };
                        }

                        return new AuthResult
                        {
                            Success = true,
                            Message = "Đăng nhập thành công!",
                            UserInfo = new UserInfo
                            {
                                UserId = customer.CustomerId,
                                FullName = customer.FullName,
                                UserType = "Customer",
                                Email = customer.Email,
                                Phone = customer.Phone
                            }
                        };
                    }
                } 
              
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during login");
                return new AuthResult { Success = false, Message = "Lỗi hệ thống!" };
            }
        }

        // ============ GET ALL CUSTOMERS ============
        public async Task<List<Customer>> GetAllCustomers()
        {
            try
            {
                var customers = await _context.Customers
                    .Where(c => !c.IsDeleted) // Chỉ lấy khách hàng chưa bị xóa
                    .Include(c => c.Vehicles)
                    .ThenInclude(v => v.ParkingRegistrations)
                    .OrderBy(c => c.FullName)
                    .ToListAsync();

                return customers;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting all customers");
                throw new HubException("Không thể lấy danh sách khách hàng");
            }
        }

        // ============ GET CUSTOMER BY ID ============
        public async Task<Customer> GetCustomerById(Guid customerId)
        {
            var customer = await _context.Customers
                .Where(c => !c.IsDeleted) // Chỉ lấy khách hàng chưa bị xóa
                .Include(c => c.Vehicles)
                .FirstOrDefaultAsync(c => c.CustomerId == customerId);

            if (customer == null)
                throw new HubException("Không tìm thấy khách hàng");

            return customer;
        }

        // ============ ADD CUSTOMER ============
        public async Task<Customer> AddCustomer(Customer customer)
        {
            customer.CustomerId = Guid.NewGuid();
            customer.PasswordHash = BCrypt.Net.BCrypt.HashPassword(customer.PasswordHash);
            _context.Customers.Add(customer);
            await _context.SaveChangesAsync();

            await Clients.All.SendAsync("CustomerAdded", customer);
            return customer;
        }

        // ============ UPDATE CUSTOMER ============
        public async Task<Customer> UpdateCustomer(Customer customer)
        {
            var existing = await _context.Customers.FindAsync(customer.CustomerId);
            if (existing == null)
                throw new HubException("Không tìm thấy khách hàng");

            existing.FullName = customer.FullName;
            existing.Phone = customer.Phone;
            existing.Email = customer.Email;

            await _context.SaveChangesAsync();
            await Clients.All.SendAsync("CustomerUpdated", existing);

            return existing;
        }

        // ============ DELETE CUSTOMER ============
        public async Task DeleteCustomer(Guid customerId)
        {
            var customer = await _context.Customers.FindAsync(customerId);
            if (customer == null)
                throw new HubException("Không tìm thấy khách hàng");
            
            var hasActiveParking = await _context.Vehicles
                .Where(v => v.CustomerId == customerId)
                .SelectMany(v => v.ParkingRegistrations)
                .AnyAsync(pr => pr.Status == "Active" && pr.CheckOutTime == null);

            if (hasActiveParking)
            {
                throw new HubException("Không thể xóa khách hàng có xe đang đỗ trong bãi!");
            }

            customer.IsDeleted = true; // Đánh dấu là đã xóa
            _context.Customers.Update(customer); // Cập nhật trạng thái
            await _context.SaveChangesAsync();

            await Clients.All.SendAsync("CustomerDeleted", customerId);
        }

        // ============ SEARCH ============
        public async Task<List<Customer>> SearchCustomers(string keyword)
        {
            if (string.IsNullOrWhiteSpace(keyword))
                return await GetAllCustomers();

            return await _context.Customers
                .Where(c=> !c.IsDeleted && (c.FullName.Contains(keyword)
                         || c.Phone.Contains(keyword)
                         || c.Email.Contains(keyword)))
                .Include(c => c.Vehicles)
                .ToListAsync();
        }

        public async Task<Customer?> GetCustomerWithFullDetails(Guid customerId)
        {
            try
            {
                var customer = await _context.Customers
                    .Where(c => !c.IsDeleted && c.CustomerId == customerId) // Chỉ lấy khách hàng chưa bị xóa
                    .Include(c => c.Vehicles)
                    .ThenInclude(v => v.ParkingRegistrations.OrderByDescending(pr => pr.CheckInTime))
                    .ThenInclude(pr => pr.Slot)
                    .Include(c => c.Vehicles)
                    .ThenInclude(v => v.ParkingRegistrations)
                    .ThenInclude(pr => pr.Payments)
                    .AsNoTracking()
                    .AsSplitQuery()
                    .FirstOrDefaultAsync();

                return customer;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error getting customer details {customerId}");
                throw new HubException("Không thể lấy thông tin chi tiết khách hàng");
            }
        }

        public async Task<CustomerParkingDetailsResponse> GetCustomerParkingDetails(Guid customerId)
        {
            try
            {
                var customer = await _context.Customers
                    .AsNoTracking()
                    .Where(c => !c.IsDeleted && c.CustomerId == customerId)
                    .Include(c => c.Vehicles)
                    .FirstOrDefaultAsync();

                if (customer == null)
                {
                    return new CustomerParkingDetailsResponse
                    {
                        Success = false,
                        Message = "Không tìm thấy khách hàng"
                    };
                }

                var now = DateTime.Now;
                var priceMap = await GetActivePriceMapAsync();

                var registrations = await _context.ParkingRegistrations
                    .AsNoTracking()
                    .Include(pr => pr.Vehicle)
                    .Include(pr => pr.Slot)
                    .Include(pr => pr.Staff)
                    .Include(pr => pr.Payments)
                    .Where(pr => pr.Vehicle.CustomerId == customerId)
                    .OrderByDescending(pr => pr.CheckInTime)
                    .ToListAsync();

                var records = registrations.Select(pr =>
                {
                    var (pricePerHour, totalAmount, isEstimated, paymentMethod, paymentDate) =
                        ResolveRegistrationPricing(pr, priceMap, now);

                    return new CustomerParkingRecordDto
                    {
                        RegistrationId = pr.RegistrationId,
                        VehicleId = pr.VehicleId ?? Guid.Empty,
                        PlateNumber = pr.Vehicle.PlateNumber,
                        VehicleType = pr.Vehicle.VehicleType ?? "N/A",
                        SlotId = pr.SlotId,
                        SlotCode = pr.Slot.SlotCode,
                        CheckInTime = pr.CheckInTime,
                        CheckOutTime = pr.CheckOutTime,
                        Status = pr.Status,
                        StaffName = pr.Staff != null ? pr.Staff.FullName : null,
                        PricePerHour = pricePerHour,
                        TotalAmount = totalAmount,
                        IsEstimated = isEstimated,
                        PaymentMethod = paymentMethod,
                        PaymentDate = paymentDate
                    };
                }).ToList();

                var recordsByVehicle = records
                    .GroupBy(r => r.VehicleId)
                    .ToDictionary(g => g.Key, g => g.ToList());

                var vehicleSummaries = customer.Vehicles
                    .OrderBy(v => v.PlateNumber)
                    .Select(v =>
                    {
                        recordsByVehicle.TryGetValue(v.VehicleId, out var vRecords);
                        vRecords ??= new List<CustomerParkingRecordDto>();
                        var active = vRecords.FirstOrDefault(r => r.IsActive);

                        return new CustomerVehicleSummaryDto
                        {
                            VehicleId = v.VehicleId,
                            PlateNumber = v.PlateNumber,
                            VehicleType = v.VehicleType ?? "N/A",
                            TotalTrips = vRecords.Count,
                            IsCurrentlyParked = active != null,
                            CurrentSlotCode = active?.SlotCode,
                            TotalSpent = vRecords.Where(r => !r.IsEstimated).Sum(r => r.TotalAmount)
                        };
                    })
                    .ToList();

                return new CustomerParkingDetailsResponse
                {
                    Success = true,
                    Message = "Lấy chi tiết đỗ xe thành công",
                    CustomerId = customer.CustomerId,
                    FullName = customer.FullName,
                    Phone = customer.Phone,
                    Email = customer.Email,
                    TotalVehicles = vehicleSummaries.Count,
                    TotalRegistrations = records.Count,
                    ActiveParkingCount = records.Count(r => r.IsActive),
                    CompletedCount = records.Count(r => !r.IsActive),
                    TotalPaidAmount = records.Where(r => !r.IsEstimated).Sum(r => r.TotalAmount),
                    CurrentEstimatedAmount = records.Where(r => r.IsEstimated).Sum(r => r.TotalAmount),
                    Vehicles = vehicleSummaries,
                    Records = records
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting detailed parking info for customer {CustomerId}", customerId);
                return new CustomerParkingDetailsResponse
                {
                    Success = false,
                    Message = $"Không thể tải chi tiết đỗ xe: {ex.Message}"
                };
            }
        }
        // Lấy tất cả xe của customer
        public async Task<List<ParkingSystem.Server.Models.Vehicle>> GetMyVehicles(Guid customerId)
        {
            try
            {
                var vehicles = await _context.Vehicles
                    .Where(v => v.CustomerId == customerId)
                    .Include(v => v.ParkingRegistrations)
                    .OrderBy(v => v.PlateNumber)
                    .ToListAsync();

                return vehicles;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting vehicles for customer {CustomerId}", customerId);
                throw new HubException("Không thể lấy danh sách xe");
            }
        }

        // Thêm xe mới
        public async Task<ParkingSystem.Server.Models.Vehicle> AddVehicle(Guid customerId, string plateNumber, string vehicleType)
        {
            try
            {
                // Kiểm biển số theo loại xe (ô tô và xe máy khác định dạng), rồi đưa về dạng chuẩn
                var plateError = PlateNumberRules.Validate(plateNumber, vehicleType);
                if (plateError != null)
                    throw new HubException(plateError);
                plateNumber = PlateNumberRules.Normalize(plateNumber, vehicleType);

                // Kiểm tra biển số đã tồn tại chưa
                var exists = await _context.Vehicles
                    .AnyAsync(v => v.PlateNumber == plateNumber);

                if (exists)
                {
                    throw new HubException("Biển số xe này đã tồn tại trong hệ thống!");
                }

                var vehicle = new ParkingSystem.Server.Models.Vehicle
                {
                    VehicleId = Guid.NewGuid(),
                    PlateNumber = plateNumber,
                    VehicleType = vehicleType,
                    CustomerId = customerId
                };

                _context.Vehicles.Add(vehicle);
                await _context.SaveChangesAsync();

                _logger.LogInformation("Vehicle {PlateNumber} added for customer {CustomerId}", plateNumber, customerId);

                // Gửi thông báo real-time
                await Clients.User(customerId.ToString()).SendAsync("VehicleAdded", vehicle);

                return vehicle;
            }
            catch (HubException)
            {
                throw;   // thông báo lỗi nghiệp vụ (biển số sai, trùng) giữ nguyên cho client
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error adding vehicle");
                throw new HubException(ex.Message.Contains("đã tồn tại") ? ex.Message : "Không thể thêm xe");
            }
        }

        // Cập nhật xe
        public async Task<ParkingSystem.Server.Models.Vehicle> UpdateVehicle(Guid vehicleId, string plateNumber, string vehicleType)
        {
            try
            {
                var vehicle = await _context.Vehicles.FindAsync(vehicleId);

                if (vehicle == null)
                {
                    throw new HubException("Không tìm thấy xe");
                }

                var plateError = PlateNumberRules.Validate(plateNumber, vehicleType);
                if (plateError != null)
                    throw new HubException(plateError);
                plateNumber = PlateNumberRules.Normalize(plateNumber, vehicleType);

                // Kiểm tra biển số mới có trùng với xe khác không
                var duplicate = await _context.Vehicles
                    .AnyAsync(v => v.PlateNumber == plateNumber && v.VehicleId != vehicleId);

                if (duplicate)
                {
                    throw new HubException("Biển số xe này đã tồn tại!");
                }

                vehicle.PlateNumber = plateNumber;
                vehicle.VehicleType = vehicleType;

                await _context.SaveChangesAsync();

                _logger.LogInformation("Vehicle {VehicleId} updated", vehicleId);

                // Gửi thông báo real-time
                await Clients.User(vehicle.CustomerId.ToString()).SendAsync("VehicleUpdated", vehicle);

                return vehicle;
            }
            catch (HubException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating vehicle");
                throw new HubException(ex.Message.Contains("tồn tại") ? ex.Message : "Không thể cập nhật xe");
            }
        }

        // Xóa xe
        public async Task DeleteVehicle(Guid vehicleId)
        {
            try
            {
                var vehicle = await _context.Vehicles
                    .Include(v => v.ParkingRegistrations)
                    .FirstOrDefaultAsync(v => v.VehicleId == vehicleId);

                if (vehicle == null)
                {
                    throw new HubException("Không tìm thấy xe");
                }

                // Kiểm tra xe có đang đỗ không
                var hasActiveParking = vehicle.ParkingRegistrations
                    .Any(pr => pr.Status == "Active" && pr.CheckOutTime == null);

                if (hasActiveParking)
                {
                    throw new HubException("Không thể xóa xe đang đỗ trong bãi!");
                }

                _context.Vehicles.Remove(vehicle);
                await _context.SaveChangesAsync();

                _logger.LogInformation("Vehicle {VehicleId} deleted", vehicleId);

                // Gửi thông báo real-time
                await Clients.User(vehicle.CustomerId.ToString()).SendAsync("VehicleDeleted", vehicleId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting vehicle");
                throw new HubException(ex.Message.Contains("đang đỗ") ? ex.Message : "Không thể xóa xe");
            }
        }

        // Lấy chi tiết xe với lịch sử đỗ
        public async Task<ParkingSystem.Server.Models.Vehicle?> GetVehicleDetails(Guid vehicleId)
        {
            try
            {
                var vehicle = await _context.Vehicles
                    .Include(v => v.ParkingRegistrations.OrderByDescending(pr => pr.CheckInTime))
                        .ThenInclude(pr => pr.Slot)
                    .Include(v => v.ParkingRegistrations)
                        .ThenInclude(pr => pr.Payments)
                    .AsNoTracking()
                    .FirstOrDefaultAsync(v => v.VehicleId == vehicleId);

                return vehicle;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting vehicle details");
                throw new HubException("Không thể lấy thông tin xe");
            }
        }

        // Đổi mật khẩu
        public async Task ChangePassword(Guid customerId, ChangePasswordModel model)
        {
            try
            {
                // Validate input
                if (string.IsNullOrEmpty(model.CurrentPassword) || 
                    string.IsNullOrEmpty(model.NewPassword) || 
                    string.IsNullOrEmpty(model.ConfirmPassword))
                {
                    throw new HubException("Vui lòng điền đầy đủ thông tin");
                }

                if (model.NewPassword != model.ConfirmPassword)
                {
                    throw new HubException("Mật khẩu xác nhận không khớp");
                }

                if (model.NewPassword.Length < 6)
                {
                    throw new HubException("Mật khẩu mới phải có ít nhất 6 ký tự");
                }

                // Get customer
                var customer = await _context.Customers.FindAsync(customerId);
                if (customer == null)
                {
                    throw new HubException("Không tìm thấy thông tin khách hàng");
                }

                // Verify current password
                if (!BCrypt.Net.BCrypt.Verify(model.CurrentPassword, customer.PasswordHash))
                {
                    throw new HubException("Mật khẩu hiện tại không đúng");
                }

                // Update password
                customer.PasswordHash = BCrypt.Net.BCrypt.HashPassword(model.NewPassword);
                _context.Customers.Update(customer);
                await _context.SaveChangesAsync();
            }
            catch (HubException)
            {
                throw; // Re-throw HubException as is
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error changing password for customer {CustomerId}", customerId);
                throw new HubException("Đã xảy ra lỗi khi đổi mật khẩu. Vui lòng thử lại sau.");
            }
        }
    }
}
