using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
namespace ParkingSystem.Shared.Models;
using System.ComponentModel.DataAnnotations;
using ParkingSystem.Shared.Validation;

public partial class Vehicle : IValidatableObject
{
    public Guid VehicleId { get; set; }


    [Required(ErrorMessage = "Biển số xe là bắt buộc.")]
    // Định dạng biển số phụ thuộc loại xe (ô tô khác xe máy) nên kiểm ở Validate() bên dưới
    [StringLength(20, ErrorMessage = "Biển số quá dài.")]
    public string PlateNumber { get; set; } = null!;

    public string? VehicleType { get; set; }

    public Guid CustomerId { get; set; }

    [ForeignKey(nameof(CustomerId))]
    public virtual Customer Customer { get; set; } = null!;
    public bool HasActiveParking => ParkingRegistrations.Any(pr => pr.Status == "Active" && pr.CheckOutTime == null);

    public virtual ICollection<ParkingRegistration> ParkingRegistrations { get; set; } = new List<ParkingRegistration>();

    // EditForm + DataAnnotationsValidator gọi hàm này khi bấm Lưu: kiểm biển số theo loại xe
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var error = PlateNumberRules.Validate(PlateNumber, VehicleType);
        if (error != null)
            yield return new ValidationResult(error, new[] { nameof(PlateNumber) });
    }
}
