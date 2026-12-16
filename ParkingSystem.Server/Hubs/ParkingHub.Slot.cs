using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ParkingSystem.Server.Models;
using ParkingSystem.Shared.DTOs;
using ParkingSystem.Shared.Validation;

namespace ParkingSystem.Server.Hubs
{
    public partial class ParkingHub
    {
        public async Task<ParkingHistoryResponse> GetCustomerParkingHistory(Guid customerId)
        {
            try
            {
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

                // Nhân viên check-out = người thu tiền (Payment.CollectedByStaffId), tra tên một lần cho cả danh sách
                var collectorIds = registrations
                    .SelectMany(r => r.Payments)
                    .Where(p => p.CollectedByStaffId.HasValue)
                    .Select(p => p.CollectedByStaffId!.Value)
                    .Distinct()
                    .ToList();
                var collectorNames = collectorIds.Count == 0
                    ? new Dictionary<Guid, string>()
                    : await _context.Staff
                        .AsNoTracking()
                        .Where(s => collectorIds.Contains(s.StaffId))
                        .ToDictionaryAsync(s => s.StaffId, s => s.FullName);

                var histories = registrations.Select(pr =>
                {
                    var collectorId = pr.Payments
                        .OrderByDescending(p => p.PaymentDate)
                        .Select(p => p.CollectedByStaffId)
                        .FirstOrDefault(id => id.HasValue);

                    var (pricePerHour, totalAmount, isEstimated, paymentMethod, paymentDate) =
                        ResolveRegistrationPricing(pr, priceMap, now);

                    return new ParkingHistoryDto
                    {
                        RegistrationID = pr.RegistrationId,
                        PlateNumber = pr.Vehicle.PlateNumber,
                        VehicleType = pr.Vehicle.VehicleType ?? "N/A",
                        SlotCode = pr.Slot.SlotCode,
                        CheckInTime = pr.CheckInTime,
                        CheckOutTime = pr.CheckOutTime,
                        Status = pr.Status,
                        StaffName = pr.Staff != null ? pr.Staff.FullName : null,
                        CheckOutStaffName = collectorId.HasValue && collectorNames.TryGetValue(collectorId.Value, out var name)
                            ? name
                            : null,
                        PricePerHour = pricePerHour,
                        TotalAmount = totalAmount,
                        IsEstimated = isEstimated,
                        PaymentMethod = paymentMethod,
                        PaymentDate = paymentDate
                    };
                }).ToList();

                var activeCount = histories.Count(h => h.Status == "Active" || h.Status == "CheckedIn");

                return new ParkingHistoryResponse
                {
                    Success = true,
                    Message = "Lấy lịch sử thành công",
                    Histories = histories,
                    TotalRecords = histories.Count,
                    ActiveParking = activeCount,
                    TotalSpent = histories.Where(h => !h.IsEstimated).Sum(h => h.TotalAmount),
                    EstimatedCurrentFee = histories.Where(h => h.IsEstimated).Sum(h => h.TotalAmount)
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GetCustomerParkingHistory Error] {ex.Message}");
                return new ParkingHistoryResponse
                {
                    Success = false,
                    Message = $"Lỗi: {ex.Message}",
                    Histories = new List<ParkingHistoryDto>(),
                    TotalRecords = 0,
                    ActiveParking = 0
                };
            }
        }

        /// <summary>
        /// Broadcast khi có check-in mới (để update real-time cho trang history)
        /// </summary>
        public async Task NotifyNewCheckIn(Guid customerId, ParkingHistoryDto newHistory)
        {
            await Clients.All.SendAsync("OnNewCheckIn", customerId, newHistory);
        }

        /// <summary>
        /// Broadcast khi có check-out (để update real-time cho trang history)
        /// </summary>
        public async Task NotifyCheckOut(Guid customerId, Guid registrationId)
        {
            await Clients.All.SendAsync("OnCheckOut", customerId, registrationId);
        }
        // ============ STAFF REGISTRATION WORKFLOW ============

        /// <summary>
        /// Bước 1: Kiểm tra customer theo số điện thoại
        /// </summary>
        public async Task<CustomerCheckResult> CheckCustomerByPhone(string phoneNumber)
        {
            try
            {
                _logger.LogInformation($"Checking customer with phone: {phoneNumber}");

                var customer = await _context.Customers
                    .Include(c => c.Vehicles)
                    .FirstOrDefaultAsync(c => c.Phone == phoneNumber);

                if (customer == null)
                {
                    return new CustomerCheckResult
                    {
                        Exists = false,
                        Phone = phoneNumber,
                        Vehicles = new List<VehicleSummaryDto>()
                    };
                }

                // Lấy danh sách xe và kiểm tra xe nào đang đỗ
                var vehicles = new List<VehicleSummaryDto>();
                
                foreach (var vehicle in customer.Vehicles)
                {
                    var activeReg = await _context.ParkingRegistrations
                        .Include(r => r.Slot)
                        .FirstOrDefaultAsync(r => 
                            r.VehicleId == vehicle.VehicleId && 
                            (r.Status == "Active" || r.Status == "CheckedIn"));

                    vehicles.Add(new VehicleSummaryDto
                    {
                        VehicleId = vehicle.VehicleId,
                        PlateNumber = vehicle.PlateNumber,
                        VehicleType = vehicle.VehicleType ?? "N/A",
                        IsCurrentlyParked = activeReg != null,
                        CurrentSlotCode = activeReg?.Slot?.SlotCode
                    });
                }

                return new CustomerCheckResult
                {
                    Exists = true,
                    CustomerId = customer.CustomerId,
                    FullName = customer.FullName,
                    Email = customer.Email,
                    Phone = customer.Phone,
                    Vehicles = vehicles
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking customer by phone");
                throw new HubException($"Error checking customer: {ex.Message}");
            }
        }

        /// <summary>
        /// Đăng ký parking cho Staff - Xử lý toàn bộ flow
        /// </summary>
        public async Task<RegisterParkingResponse> StaffRegisterParking(StaffRegisterParkingRequest request)
        {
            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                _logger.LogInformation($"Staff registering parking for slot {request.SlotId}");

                // 1. Kiểm tra slot
                var slot = await _context.ParkingSlots.FindAsync(request.SlotId);
                if (slot == null)
                {
                    return new RegisterParkingResponse
                    {
                        Success = false,
                        Message = "Không tìm thấy chỗ đỗ"
                    };
                }

                if (slot.Status != "Available")
                {
                    return new RegisterParkingResponse
                    {
                        Success = false,
                        Message = "Chỗ đỗ này đã được sử dụng"
                    };
                }

                // 2. Xử lý Customer
                Customer customer;
                
                if (request.CustomerId.HasValue)
                {
                    // Customer đã tồn tại
                    customer = await _context.Customers.FindAsync(request.CustomerId.Value);
                    if (customer == null)
                    {
                        return new RegisterParkingResponse
                        {
                            Success = false,
                            Message = "Không tìm thấy khách hàng"
                        };
                    }
                }
                else
                {
                    // Tạo customer mới
                    if (string.IsNullOrWhiteSpace(request.CustomerName))
                    {
                        return new RegisterParkingResponse
                        {
                            Success = false,
                            Message = "Vui lòng nhập tên khách hàng"
                        };
                    }

                    // Kiểm tra số điện thoại đã tồn tại chưa
                    var existingCustomer = await _context.Customers
                        .FirstOrDefaultAsync(c => c.Phone == request.CustomerPhone);
                    
                    if (existingCustomer != null)
                    {
                        return new RegisterParkingResponse
                        {
                            Success = false,
                            Message = "Số điện thoại này đã được đăng ký. Vui lòng kiểm tra lại."
                        };
                    }

                    customer = new Customer
                    {
                        CustomerId = Guid.NewGuid(),
                        FullName = request.CustomerName,
                        Phone = request.CustomerPhone,
                        Email = request.CustomerEmail,
                        PasswordHash = BCrypt.Net.BCrypt.HashPassword($"customer_{request.CustomerPhone}") // Default password
                    };
                    
                    _context.Customers.Add(customer);
                    _logger.LogInformation($"Created new customer: {customer.FullName} - {customer.Phone}");
                }

                // 3. Xử lý Vehicle
                Vehicle vehicle;

                if (request.VehicleId.HasValue)
                {
                    // Xe đã tồn tại - Kiểm tra xe có đang đỗ không
                    vehicle = await _context.Vehicles.FindAsync(request.VehicleId.Value);
                    if (vehicle == null)
                    {
                        return new RegisterParkingResponse
                        {
                            Success = false,
                            Message = "Không tìm thấy xe"
                        };
                    }

                    // Kiểm tra xe có đang đỗ ở slot khác không
                    var existingActiveReg = await _context.ParkingRegistrations
                        .Include(r => r.Slot)
                        .FirstOrDefaultAsync(r => 
                            r.VehicleId == vehicle.VehicleId && 
                            (r.Status == "Active" || r.Status == "CheckedIn"));

                    if (existingActiveReg != null)
                    {
                        return new RegisterParkingResponse
                        {
                            Success = false,
                            Message = $"Xe {vehicle.PlateNumber} đang đỗ ở chỗ {existingActiveReg.Slot?.SlotCode}. Vui lòng check-out trước."
                        };
                    }
                }
                else
                {
                    // Tạo xe mới
                    if (string.IsNullOrWhiteSpace(request.PlateNumber))
                    {
                        return new RegisterParkingResponse
                        {
                            Success = false,
                            Message = "Vui lòng nhập biển số xe"
                        };
                    }

                    // Kiểm biển số theo loại xe rồi đưa về dạng chuẩn để so trùng đúng
                    var plateError = PlateNumberRules.Validate(request.PlateNumber, request.VehicleType);
                    if (plateError != null)
                    {
                        return new RegisterParkingResponse { Success = false, Message = plateError };
                    }
                    request.PlateNumber = PlateNumberRules.Normalize(request.PlateNumber, request.VehicleType);

                    // Kiểm tra biển số đã tồn tại chưa
                    var existingVehicle = await _context.Vehicles
                        .FirstOrDefaultAsync(v => v.PlateNumber == request.PlateNumber);

                    if (existingVehicle != null)
                    {
                        // Nếu xe đã tồn tại nhưng thuộc về customer này
                        if (existingVehicle.CustomerId == customer.CustomerId)
                        {
                            vehicle = existingVehicle;
                            _logger.LogInformation($"Using existing vehicle: {vehicle.PlateNumber}");
                        }
                        else
                        {
                            return new RegisterParkingResponse
                            {
                                Success = false,
                                Message = $"Biển số {request.PlateNumber} đã được đăng ký bởi khách hàng khác"
                            };
                        }
                    }
                    else
                    {
                        vehicle = new Vehicle
                        {
                            VehicleId = Guid.NewGuid(),
                            PlateNumber = request.PlateNumber,
                            VehicleType = request.VehicleType,
                            CustomerId = customer.CustomerId
                        };
                        
                        _context.Vehicles.Add(vehicle);
                        _logger.LogInformation($"Created new vehicle: {vehicle.PlateNumber}");
                    }
                }

                // 4. Tạo parking registration
                var registration = new ParkingRegistration
                {
                    RegistrationId = Guid.NewGuid(),
                    VehicleId = vehicle.VehicleId,
                    SlotId = request.SlotId,
                    StaffId = request.StaffId,
                    CheckInTime = DateTime.Now,
                    Status = "Active"
                };
                
                _context.ParkingRegistrations.Add(registration);

                // 5. Cập nhật trạng thái slot
                // Chiếm slot nguyên tử: chỉ thành công nếu slot vẫn còn Available
                var claimed = await _context.ParkingSlots
                    .Where(s => s.SlotId == request.SlotId && s.Status == "Available")
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "InUse"));
                if (claimed == 0)
                {
                    return new RegisterParkingResponse
                    {
                        Success = false,
                        Message = "Chỗ đỗ này đã được sử dụng"
                    };
                }
                slot.Status = "InUse";

                // 6. Lưu tất cả thay đổi
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                // 7. Load lại thông tin slot để trả về
                var updatedSlot = await _context.ParkingSlots
                    .Include(s => s.ParkingRegistrations.Where(r => r.Status == "Active"))
                    .ThenInclude(r => r.Vehicle)
                    .ThenInclude(v => v.Customer)
                    .FirstOrDefaultAsync(s => s.SlotId == request.SlotId);

                var currentReg = updatedSlot?.ParkingRegistrations.FirstOrDefault();

                var slotDto = new ParkingSlotDto
                {
                    SlotId = updatedSlot!.SlotId,
                    SlotCode = updatedSlot.SlotCode,
                    Status = updatedSlot.Status,
                    CurrentRegistrationId = currentReg?.RegistrationId,
                    VehiclePlateNumber = currentReg?.Vehicle?.PlateNumber,
                    VehicleType = currentReg?.Vehicle?.VehicleType,
                    CustomerName = currentReg?.Vehicle?.Customer?.FullName,
                    CustomerPhone = currentReg?.Vehicle?.Customer?.Phone,
                    CheckInTime = currentReg?.CheckInTime
                };

                _logger.LogInformation($"Successfully registered parking: Slot {slot.SlotCode}, Vehicle {vehicle.PlateNumber}");

                var response = new RegisterParkingResponse
                {
                    Success = true,
                    Message = "Đăng ký chỗ đỗ thành công",
                    RegistrationId = registration.RegistrationId,
                    CustomerId = customer.CustomerId,
                    VehicleId = vehicle.VehicleId,
                    CheckInTime = registration.CheckInTime,
                    UpdatedSlot = slotDto
                };

                // Broadcast to all clients
                await Clients.All.SendAsync("OnParkingRegistered", response);
                await Clients.All.SendAsync("OnSlotUpdated", slotDto);

                return response;
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error in StaffRegisterParking");
                return new RegisterParkingResponse
                {
                    Success = false,
                    Message = $"Lỗi server: {ex.Message}"
                };
            }
        }
        // ============ PARKING SLOT OPERATIONS ============

        public async Task<List<ParkingSlotDto>> GetAllSlots()
        {
            try
            {
                var slots = await _context.ParkingSlots
                    .OrderBy(s => s.SlotCode)
                    .Select(s => new ParkingSlotDto
                    {
                        SlotId = s.SlotId,
                        SlotCode = s.SlotCode,
                        Status = s.Status
                    })
                    .ToListAsync();

                return slots;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting all slots");
                throw new HubException($"Error getting slots: {ex.Message}");
            }
        }
        
        public async Task<List<ParkingAreaDto>> GetSlotsByArea()
        {
            try
            {
                _logger.LogInformation("Bắt đầu lấy slots theo khu vực...");
                
                // Kiểm tra kết nối database
                var totalCount = await _context.ParkingSlots.CountAsync();
                _logger.LogInformation($"Tổng số slots trong database: {totalCount}");
                
                if (totalCount == 0)
                {
                    _logger.LogWarning("Không có slots nào trong database!");
                    return new List<ParkingAreaDto>();
                }

                var allSlots = await _context.ParkingSlots
                    .Include(s => s.ParkingRegistrations
                        .Where(r => r.Status == "Active" || r.Status == "CheckedIn"))
                    .ThenInclude(r => r.Vehicle)
                    .ThenInclude(v => v.Customer)
                    .OrderBy(s => s.SlotCode)
                    .ToListAsync();

                _logger.LogInformation($"Đã lấy được {allSlots.Count} slots từ database");

                // Nhóm slots theo ký tự đầu tiên (Zone/Area)
                var groupedSlots = allSlots
                    .GroupBy(s => s.SlotCode.Length > 0 ? s.SlotCode[0].ToString().ToUpper() : "Unknown")
                    .Select(g => new ParkingAreaDto
                    {
                        AreaName = $"Khu {g.Key}",
                        TotalSlots = g.Count(),
                        AvailableSlots = g.Count(s => s.Status == "Available"),
                        OccupiedSlots = g.Count(s => s.Status == "InUse" || s.Status == "Occupied"),
                        Slots = g.Select(s =>
                        {
                            var currentReg = s.ParkingRegistrations
                                .FirstOrDefault(r => r.Status == "Active" || r.Status == "CheckedIn");

                            return new ParkingSlotDto
                            {
                                SlotId = s.SlotId,
                                SlotCode = s.SlotCode,
                                Status = s.Status,
                                CurrentRegistrationId = currentReg?.RegistrationId,
                                VehiclePlateNumber = currentReg?.Vehicle?.PlateNumber,
                                VehicleType = currentReg?.Vehicle?.VehicleType,
                                CustomerId =currentReg?.Vehicle?.CustomerId,
                                CustomerName = currentReg?.Vehicle?.Customer?.FullName,
                                CustomerPhone = currentReg?.Vehicle?.Customer?.Phone,
                                CheckInTime = currentReg?.CheckInTime
                            };
                        }).ToList()
                    })
                    .OrderBy(a => a.AreaName)
                    .ToList();

                _logger.LogInformation($"Đã nhóm thành {groupedSlots.Count} khu vực");
                return groupedSlots;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi khi lấy slots theo khu vực: {Message}", ex.Message);
                throw new HubException($"Error getting slots by area: {ex.Message}");
            }
        }

        public async Task<ParkingOverviewDto> GetParkingOverview()
        {
            try
            {
                _logger.LogInformation("Bắt đầu lấy tổng quan parking...");
                
                var totalSlots = await _context.ParkingSlots.CountAsync();
                _logger.LogInformation($"Tổng số slots: {totalSlots}");
                
                var availableSlots = await _context.ParkingSlots
                    .CountAsync(s => s.Status == "Available");
                _logger.LogInformation($"Số slots trống: {availableSlots}");
                
                var occupiedSlots = await _context.ParkingSlots
                    .CountAsync(s => s.Status == "InUse" || s.Status == "Occupied");
                _logger.LogInformation($"Số slots đã sử dụng: {occupiedSlots}");

                var overview = new ParkingOverviewDto
                {
                    TotalSlots = totalSlots,
                    AvailableSlots = availableSlots,
                    OccupiedSlots = occupiedSlots,
                    OccupancyRate = totalSlots > 0
                        ? Math.Round((double)occupiedSlots / totalSlots * 100, 1)
                        : 0
                };

                _logger.LogInformation($"Hoàn thành lấy tổng quan: Total={overview.TotalSlots}, Available={overview.AvailableSlots}, Occupied={overview.OccupiedSlots}");
                return overview;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi khi lấy tổng quan parking: {Message}", ex.Message);
                throw new HubException($"Error getting parking overview: {ex.Message}");
            }
        }

        public async Task<ParkingSlotDto> GetSlotById(Guid id)
        {
            try
            {
                var slot = await _context.ParkingSlots
                    .Include(s => s.ParkingRegistrations
                        .Where(r => r.Status == "Active" || r.Status == "CheckedIn"))
                    .ThenInclude(r => r.Vehicle)
                    .ThenInclude(v => v.Customer)
                    .Where(s => s.SlotId == id)
                    .FirstOrDefaultAsync();

                if (slot == null)
                {
                    throw new HubException($"Không tìm thấy slot với ID: {id}");
                }

                var currentReg = slot.ParkingRegistrations
                    .FirstOrDefault(r => r.Status == "Active" || r.Status == "CheckedIn");

                var slotDto = new ParkingSlotDto
                {
                    SlotId = slot.SlotId,
                    SlotCode = slot.SlotCode,
                    Status = slot.Status,
                    CurrentRegistrationId = currentReg?.RegistrationId,
                    VehiclePlateNumber = currentReg?.Vehicle?.PlateNumber,
                    VehicleType = currentReg?.Vehicle?.VehicleType,
                    CustomerId = currentReg?.Vehicle?.CustomerId,
                    CustomerName = currentReg?.Vehicle?.Customer?.FullName,
                    CustomerPhone = currentReg?.Vehicle?.Customer?.Phone,
                    CheckInTime = currentReg?.CheckInTime
                };

                return slotDto;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Lỗi khi lấy slot {id}");
                throw new HubException($"Error getting slot: {ex.Message}");
            }
        }

        public async Task<List<ParkingSlotDto>> GetAvailableSlots()
        {
            try
            {
                var availableSlots = await _context.ParkingSlots
                    .Where(s => s.Status == "Available")
                    .OrderBy(s => s.SlotCode)
                    .Select(s => new ParkingSlotDto
                    {
                        SlotId = s.SlotId,
                        SlotCode = s.SlotCode,
                        Status = s.Status
                    })
                    .ToListAsync();

                return availableSlots;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi khi lấy slots trống");
                throw new HubException($"Error getting available slots: {ex.Message}");
            }
        }

        public async Task<ParkingSlotDto> UpdateSlotStatus(Guid id, string status)
        {
            try
            {
                var slot = await _context.ParkingSlots.FindAsync(id);

                if (slot == null)
                {
                    throw new HubException($"Không tìm thấy slot với ID: {id}");
                }

                if (!ValidSlotStatuses.Contains(status))
                {
                    throw new HubException($"Trạng thái slot không hợp lệ: {status}");
                }

                if (status != "InUse" && await SlotHasActiveRegistrationAsync(slot.SlotId))
                {
                    throw new HubException("Slot đang có xe, vui lòng check-out trước khi đổi trạng thái");
                }

                slot.Status = status;
                await _context.SaveChangesAsync();

                var slotDto = new ParkingSlotDto
                {
                    SlotId = slot.SlotId,
                    SlotCode = slot.SlotCode,
                    Status = slot.Status
                };

                // Broadcast to all clients
                await Clients.All.SendAsync("OnSlotUpdated", slotDto);

                return slotDto;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Lỗi khi cập nhật trạng thái slot {id}");
                throw new HubException($"Error updating slot status: {ex.Message}");
            }
        }

        public async Task<RegisterParkingResponse> RegisterParking(RegisterParkingRequest request)
        {
            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                // 1. Kiểm tra slot có tồn tại và available không
                var slot = await _context.ParkingSlots.FindAsync(request.SlotId);
                if (slot == null)
                {
                    return new RegisterParkingResponse
                    {
                        Success = false,
                        Message = "Không tìm thấy chỗ đỗ"
                    };
                }

                if (slot.Status != "Available")
                {
                    return new RegisterParkingResponse
                    {
                        Success = false,
                        Message = "Chỗ đỗ này đã được sử dụng"
                    };
                }

                // 2. Tìm hoặc tạo khách hàng
                Customer? customer;
                if (request.CustomerId.HasValue)
                {
                    customer = await _context.Customers.FindAsync(request.CustomerId.Value);
                    if (customer == null)
                    {
                        return new RegisterParkingResponse
                        {
                            Success = false,
                            Message = "Không tìm thấy khách hàng"
                        };
                    }
                }
                else
                {
                    // Tạo khách hàng mới
                    if (string.IsNullOrWhiteSpace(request.CustomerName))
                    {
                        return new RegisterParkingResponse
                        {
                            Success = false,
                            Message = "Vui lòng nhập tên khách hàng"
                        };
                    }

                    if (await _context.Customers.AnyAsync(c => c.Phone == request.CustomerPhone))
                    {
                        return new RegisterParkingResponse
                        {
                            Success = false,
                            Message = "Số điện thoại này đã được đăng ký. Vui lòng kiểm tra lại."
                        };
                    }

                    customer = new Customer
                    {
                        CustomerId = Guid.NewGuid(),
                        FullName = request.CustomerName,
                        Phone = request.CustomerPhone,
                        Email = request.CustomerEmail,
                        PasswordHash = BCrypt.Net.BCrypt.HashPassword($"customer_{request.CustomerPhone}")
                    };
                    _context.Customers.Add(customer);
                }

                // 3. Tìm hoặc tạo xe (biển số kiểm theo loại xe, đưa về dạng chuẩn)
                var plateError = PlateNumberRules.Validate(request.PlateNumber, request.VehicleType);
                if (plateError != null)
                {
                    return new RegisterParkingResponse { Success = false, Message = plateError };
                }
                request.PlateNumber = PlateNumberRules.Normalize(request.PlateNumber, request.VehicleType);

                var vehicle = await _context.Vehicles
                    .FirstOrDefaultAsync(v => v.PlateNumber == request.PlateNumber);

                if (vehicle == null)
                {
                    vehicle = new Vehicle
                    {
                        VehicleId = Guid.NewGuid(),
                        PlateNumber = request.PlateNumber,
                        VehicleType = request.VehicleType,
                        CustomerId = customer.CustomerId
                    };
                    _context.Vehicles.Add(vehicle);
                }
                else
                {
                    // Không cho chuyển xe sang khách khác
                    if (vehicle.CustomerId != customer.CustomerId)
                    {
                        return new RegisterParkingResponse
                        {
                            Success = false,
                            Message = $"Biển số {request.PlateNumber} đã được đăng ký bởi khách hàng khác"
                        };
                    }

                    var vehicleActiveReg = await _context.ParkingRegistrations
                        .Include(r => r.Slot)
                        .FirstOrDefaultAsync(r => r.VehicleId == vehicle.VehicleId &&
                                                  (r.Status == "Active" || r.Status == "CheckedIn"));
                    if (vehicleActiveReg != null)
                    {
                        return new RegisterParkingResponse
                        {
                            Success = false,
                            Message = $"Xe {vehicle.PlateNumber} đang đỗ ở chỗ {vehicleActiveReg.Slot?.SlotCode}. Vui lòng check-out trước."
                        };
                    }
                }

                // 4. Tạo parking registration
                var registration = new ParkingRegistration
                {
                    RegistrationId = Guid.NewGuid(),
                    VehicleId = vehicle.VehicleId,
                    SlotId = request.SlotId,
                    StaffId = request.StaffId,
                    CheckInTime = DateTime.Now,
                    Status = "Active"
                };
                _context.ParkingRegistrations.Add(registration);

                // 5. Cập nhật trạng thái slot
                // Chiếm slot nguyên tử: chỉ thành công nếu slot vẫn còn Available
                var claimed = await _context.ParkingSlots
                    .Where(s => s.SlotId == request.SlotId && s.Status == "Available")
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "InUse"));
                if (claimed == 0)
                {
                    return new RegisterParkingResponse
                    {
                        Success = false,
                        Message = "Chỗ đỗ này đã được sử dụng"
                    };
                }
                slot.Status = "InUse";

                // 6. Lưu tất cả thay đổi
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                // 7. Load lại thông tin slot để trả về
                var updatedSlot = await _context.ParkingSlots
                    .Include(s => s.ParkingRegistrations.Where(r => r.Status == "Active"))
                    .ThenInclude(r => r.Vehicle)
                    .ThenInclude(v => v.Customer)
                    .FirstOrDefaultAsync(s => s.SlotId == request.SlotId);

                var currentReg = updatedSlot?.ParkingRegistrations.FirstOrDefault();

                var slotDto = new ParkingSlotDto
                {
                    SlotId = updatedSlot!.SlotId,
                    SlotCode = updatedSlot.SlotCode,
                    Status = updatedSlot.Status,
                    CurrentRegistrationId = currentReg?.RegistrationId,
                    VehiclePlateNumber = currentReg?.Vehicle?.PlateNumber,
                    VehicleType = currentReg?.Vehicle?.VehicleType,
                    CustomerId = currentReg?.Vehicle?.CustomerId,
                    CustomerName = currentReg?.Vehicle?.Customer?.FullName,
                    CustomerPhone = currentReg?.Vehicle?.Customer?.Phone,
                    CheckInTime = currentReg?.CheckInTime
                };

                _logger.LogInformation($"Successfully registered parking for slot {slot.SlotCode}");

                var response = new RegisterParkingResponse
                {
                    Success = true,
                    Message = "Đăng ký chỗ đỗ thành công",
                    RegistrationId = registration.RegistrationId,
                    CustomerId = customer.CustomerId,
                    VehicleId = vehicle.VehicleId,
                    CheckInTime = registration.CheckInTime,
                    UpdatedSlot = slotDto
                };

                // Broadcast to all clients
                await Clients.All.SendAsync("OnParkingRegistered", response);
                await Clients.All.SendAsync("OnSlotUpdated", slotDto);

                return response;
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Lỗi khi đăng ký parking");
                return new RegisterParkingResponse
                {
                    Success = false,
                    Message = $"Lỗi server: {ex.Message}"
                };
            }
        }


        public async Task<RegisterParkingResponse> RegisterParkingCustomer(RegisterParkingRequest request)
        {
            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                // 1. Kiểm tra slot có tồn tại và available không
                var slot = await _context.ParkingSlots.FindAsync(request.SlotId);
                if (slot == null)
                {
                    return new RegisterParkingResponse
                    {
                        Success = false,
                        Message = "Không tìm thấy chỗ đỗ"
                    };
                }

                if (slot.Status != "Available")
                {
                    return new RegisterParkingResponse
                    {
                        Success = false,
                        Message = "Chỗ đỗ này đã được sử dụng"
                    };
                }

                // 2. Tìm hoặc tạo khách hàng
                Customer? customer;
                if (request.CustomerId.HasValue)
                {
                    customer = await _context.Customers.FindAsync(request.CustomerId.Value);
                    if (customer == null)
                    {
                        return new RegisterParkingResponse
                        {
                            Success = false,
                            Message = "Không tìm thấy khách hàng"
                        };
                    }
                }
                else
                {
                    return new RegisterParkingResponse
                    {
                        Success = false,
                        Message = "Thiếu thông tin khách hàng"
                    };
                }

                // 3. ⭐ KIỂM TRA XE ĐÃ ĐANG ĐỖ Ở SLOT KHÁC CHƯA
                var existingActiveRegistration = await _context.ParkingRegistrations
                    .Include(r => r.Slot)
                    .FirstOrDefaultAsync(r =>
                        r.VehicleId == request.VehicleId &&
                        (r.Status == "Active" || r.Status == "CheckedIn"));

                if (existingActiveRegistration != null)
                {
                    return new RegisterParkingResponse
                    {
                        Success = false,
                        Message = $"Xe này đang đỗ ở chỗ {existingActiveRegistration.Slot?.SlotCode}. Vui lòng check-out trước khi đăng ký chỗ mới."
                    };
                }

                // 4. Kiểm tra vehicle có tồn tại và thuộc về customer này không
                var vehicle = await _context.Vehicles
                    .FirstOrDefaultAsync(v => v.VehicleId == request.VehicleId);

                if (vehicle == null)
                {
                    return new RegisterParkingResponse
                    {
                        Success = false,
                        Message = "Không tìm thấy xe"
                    };
                }

                if (vehicle.CustomerId != request.CustomerId.Value)
                {
                    return new RegisterParkingResponse
                    {
                        Success = false,
                        Message = "Xe này không thuộc về bạn"
                    };
                }

                // 4. Tạo parking registration
                var registration = new ParkingRegistration
                {
                    RegistrationId = Guid.NewGuid(),
                    VehicleId = request.VehicleId,
                    SlotId = request.SlotId,
                    CheckInTime = DateTime.Now,
                    Status = "Active"
                };

                _context.ParkingRegistrations.Add(registration);

                // 5. Cập nhật trạng thái slot
                // Chiếm slot nguyên tử: chỉ thành công nếu slot vẫn còn Available
                var claimed = await _context.ParkingSlots
                    .Where(s => s.SlotId == request.SlotId && s.Status == "Available")
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "InUse"));
                if (claimed == 0)
                {
                    return new RegisterParkingResponse
                    {
                        Success = false,
                        Message = "Chỗ đỗ này đã được sử dụng"
                    };
                }
                slot.Status = "InUse";

                // 6. Lưu tất cả thay đổi
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                // 7. Load lại thông tin slot để trả về
                var updatedSlot = await _context.ParkingSlots
                    .Include(s => s.ParkingRegistrations.Where(r => r.Status == "Active"))
                    .ThenInclude(r => r.Vehicle)
                    .ThenInclude(v => v.Customer)
                    .FirstOrDefaultAsync(s => s.SlotId == request.SlotId);

                var currentReg = updatedSlot?.ParkingRegistrations.FirstOrDefault();

                var slotDto = new ParkingSlotDto
                {
                    SlotId = updatedSlot!.SlotId,
                    SlotCode = updatedSlot.SlotCode,
                    Status = updatedSlot.Status,
                    CurrentRegistrationId = currentReg?.RegistrationId,
                    VehiclePlateNumber = currentReg?.Vehicle?.PlateNumber,
                    VehicleType = currentReg?.Vehicle?.VehicleType,
                    CustomerId = currentReg?.Vehicle?.CustomerId,
                    CustomerName = currentReg?.Vehicle?.Customer?.FullName,
                    CustomerPhone = currentReg?.Vehicle?.Customer?.Phone,
                    CheckInTime = currentReg?.CheckInTime
                };

                _logger.LogInformation($"Successfully registered parking for slot {slot.SlotCode}");

                var response = new RegisterParkingResponse
                {
                    Success = true,
                    Message = "Đăng ký chỗ đỗ thành công",
                    RegistrationId = registration.RegistrationId,
                    CustomerId = request.CustomerId,
                    VehicleId = request.VehicleId,
                    CheckInTime = registration.CheckInTime,
                    UpdatedSlot = slotDto
                };

                // Broadcast to all clients
                await Clients.All.SendAsync("OnParkingRegistered", response);
                await Clients.All.SendAsync("OnSlotUpdated", slotDto);

                return response;
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Lỗi khi đăng ký parking");
                return new RegisterParkingResponse
                {
                    Success = false,
                    Message = $"Lỗi server: {ex.Message}"
                };
            }
        }

        public async Task<CheckOutResponse> CheckOut(CheckOutRequest request)
        {
            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                // 1. Tìm registration
                var registration = await _context.ParkingRegistrations
                    .Include(r => r.Slot)
                    .FirstOrDefaultAsync(r => r.RegistrationId == request.RegistrationId);

                if (registration == null)
                {
                    return new CheckOutResponse
                    {
                        Success = false,
                        Message = "Không tìm thấy thông tin đăng ký"
                    };
                }

                if (registration.Status == "CheckedOut")
                {
                    return new CheckOutResponse
                    {
                        Success = false,
                        Message = "Đã check out trước đó"
                    };
                }

                var checkOutTime = DateTime.Now;
                var (collectedByStaffId, shiftId) = await ResolvePaymentCollectorAsync(checkOutTime);

                // Đóng registration nguyên tử để tránh check-out trùng
                var closed = await _context.ParkingRegistrations
                    .Where(r => r.RegistrationId == request.RegistrationId && r.Status != "CheckedOut")
                    .ExecuteUpdateAsync(r => r.SetProperty(x => x.Status, "CheckedOut"));
                if (closed == 0)
                {
                    return new CheckOutResponse
                    {
                        Success = false,
                        Message = "Đã check out trước đó"
                    };
                }

                // 2. Cập nhật registration
                registration.CheckOutTime = checkOutTime;
                registration.Status = "CheckedOut";

                // 3. Cập nhật slot status
                var slotId = registration.SlotId;
                if (registration.Slot != null)
                {
                    registration.Slot.Status = "Available";
                }

                // 4. Tạo payment theo số tiền server tự tính
                await _context.Entry(registration).Reference(r => r.Vehicle).LoadAsync();
                var (_, fee) = await ComputeFeeAsync(registration, registration.CheckOutTime.Value);
                if (fee > 0)
                {
                    var payment = new Payment
                    {
                        PaymentId = Guid.NewGuid(),
                        RegistrationId = registration.RegistrationId,
                        Amount = fee,
                        PaymentMethod = request.PaymentMethod ?? "Cash",
                        PaymentDate = checkOutTime,
                        CollectedByStaffId = collectedByStaffId,
                        ShiftId = shiftId
                    };
                    _context.Payments.Add(payment);
                }

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                var duration = registration.CheckOutTime.Value - registration.CheckInTime;

                _logger.LogInformation($"Successfully checked out registration {registration.RegistrationId}");

                var response = new CheckOutResponse
                {
                    Success = true,
                    Message = "Check out thành công",
                    CheckOutTime = registration.CheckOutTime,
                    TotalAmount = fee,
                    Duration = duration
                };

                // Broadcast to all clients
                await Clients.All.SendAsync("OnSlotCheckedOut", slotId);
                await NotifyShiftRevenueUpdatedSafelyAsync(collectedByStaffId, shiftId);
                if (fee > 0)
                    await NotifyAdminRevenueUpdatedSafelyAsync();

                return response;
            }
            catch (HubException ex)
            {
                await transaction.RollbackAsync();
                _logger.LogWarning(ex, "Không thể thu tiền trong ca hiện tại");
                return new CheckOutResponse
                {
                    Success = false,
                    Message = ex.Message
                };
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Lỗi khi check out");
                return new CheckOutResponse
                {
                    Success = false,
                    Message = $"Lỗi server: {ex.Message}"
                };
            }
        }

        // ============ CUSTOMER VIEW OPERATIONS (Privacy Protected) ============

        /// <summary>
        /// Lấy slots theo khu vực cho Customer - Hiển thị thông tin chi tiết CHỈ cho slot của chính họ
        /// </summary>
        public async Task<List<CustomerParkingAreaDto>> GetSlotsByAreaForCustomer(Guid customerId)
        {
            try
            {
                _logger.LogInformation($"Customer {customerId} đang lấy slots theo khu vực...");
                
                var allSlots = await _context.ParkingSlots
                    .Include(s => s.ParkingRegistrations
                        .Where(r => r.Status == "Active" || r.Status == "CheckedIn"))
                    .ThenInclude(r => r.Vehicle)
                    .ThenInclude(v => v.Customer)
                    .OrderBy(s => s.SlotCode)
                    .ToListAsync();

                // Nhóm slots theo khu vực
                var groupedSlots = allSlots
                    .GroupBy(s => s.SlotCode.Length > 0 ? s.SlotCode[0].ToString().ToUpper() : "Unknown")
                    .Select(g => new CustomerParkingAreaDto
                    {
                        AreaName = $"Khu {g.Key}",
                        TotalSlots = g.Count(),
                        AvailableSlots = g.Count(s => s.Status == "Available"),
                        OccupiedSlots = g.Count(s => s.Status == "InUse" || s.Status == "Occupied"),
                        Slots = g.Select(s =>
                        {
                            var currentReg = s.ParkingRegistrations
                                .FirstOrDefault(r => r.Status == "Active" || r.Status == "CheckedIn");
                            
                            // Kiểm tra xem slot này có phải của customer hiện tại không
                            bool isMySlot = currentReg != null && 
                                           currentReg.Vehicle != null && 
                                           currentReg.Vehicle.CustomerId == customerId;

                            return new CustomerParkingSlotDto
                            {
                                SlotId = s.SlotId,
                                SlotCode = s.SlotCode,
                                Status = s.Status,
                                IsMySlot = isMySlot,
                                // Chỉ hiển thị thông tin chi tiết nếu là slot của customer này
                                CurrentRegistrationId = isMySlot ? currentReg?.RegistrationId : null,
                                VehiclePlateNumber = isMySlot ? currentReg?.Vehicle?.PlateNumber : null,
                                VehicleType = isMySlot ? currentReg?.Vehicle?.VehicleType : null,
                                CustomerId = isMySlot ? currentReg?.Vehicle?.CustomerId : null,
                                CustomerPhone = isMySlot ? currentReg?.Vehicle?.Customer?.Phone : null,
                                CheckInTime = isMySlot ? currentReg?.CheckInTime : null
                            };
                        }).ToList()
                    })
                    .OrderBy(a => a.AreaName)
                    .ToList();

                _logger.LogInformation($"Đã trả về {groupedSlots.Count} khu vực cho Customer (privacy protected)");
                return groupedSlots;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi khi lấy slots cho Customer");
                throw new HubException($"Error getting slots: {ex.Message}");
            }
            }

        /// <summary>
        /// Lấy tổng quan parking cho Customer - Chỉ số liệu thống kê
        /// </summary>
        public async Task<ParkingOverviewDto> GetParkingOverviewForCustomer()
        {
            // Tổng quan thì cả Customer và Staff đều xem được số liệu như nhau
            return await GetParkingOverview();
        }
    }
}
