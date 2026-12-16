using System.Text.RegularExpressions;

namespace ParkingSystem.Shared.Validation;

/// <summary>Nhóm định dạng biển số, suy ra từ loại xe.</summary>
public enum PlateCategory
{
    Car,        // ô tô, xe tải, xe khách: 30A-12345, 51LD-1234
    Motorbike,  // xe máy, xe máy điện: 29B1-12345, 59AB-12345, 29MĐ1-12345
    NoPlate,    // xe đạp, xe đạp điện: không có biển số nhà nước, chỉ cần mã nhận dạng
    Unknown     // loại xe chưa nhận ra: chấp nhận định dạng ô tô hoặc xe máy
}

/// <summary>
/// Quy tắc biển số xe Việt Nam, dùng chung cho client (form) và server (hub).
/// Biển số được lưu ở dạng chuẩn: chữ in hoa, bỏ dấu chấm và khoảng trắng,
/// một dấu gạch ngang giữa phần "mã tỉnh + seri" và phần số. Ví dụ: 30A-12345, 29B1-12345.
/// </summary>
public static class PlateNumberRules
{
    // Mã tỉnh: 2 chữ số. Phần số: 4 chữ số (biển cũ) hoặc 5 chữ số.
    // Ô tô: seri 1–2 chữ cái (30A, 51LD).
    private static readonly Regex CarHead = new(@"^\d{2}[A-Z]{1,2}$");
    // Xe máy: chữ cái + số 1–9 (29B1), hoặc 2 chữ cái (59AB, theo Thông tư 24/2023), hoặc MĐ + số (xe máy điện).
    private static readonly Regex MotorbikeHead = new(@"^\d{2}(?:[A-Z][1-9]|[A-Z]{2}|MĐ[1-9])$");
    private static readonly Regex Number = new(@"^\d{4,5}$");

    // Khi người dùng không gõ dấu gạch ngang thì tách bằng regex trên chuỗi liền.
    private static readonly Regex CarCompact = new(@"^(\d{2}[A-Z]{1,2})(\d{4,5})$");
    private static readonly Regex MotorbikeCompact = new(@"^(\d{2}(?:[A-Z][1-9]|[A-Z]{2}|MĐ[1-9]))(\d{4,5})$");

    public static PlateCategory GetCategory(string? vehicleType)
    {
        var t = (vehicleType ?? string.Empty).Trim().ToLowerInvariant();
        if (t.Length == 0) return PlateCategory.Unknown;

        // Kiểm "xe máy" trước "xe đạp" để "Electric Motorbike" không bị coi là xe đạp
        if (t.Contains("motorbike") || t.Contains("motorcycle") || t.Contains("scooter")
            || t.Contains("xe máy") || t.Contains("mô tô") || t.Contains("mo to"))
            return PlateCategory.Motorbike;

        if (t.Contains("bicycle") || t.Contains("bike") || t.Contains("xe đạp"))
            return PlateCategory.NoPlate;

        if (t.Contains("car") || t.Contains("truck") || t.Contains("bus") || t.Contains("van")
            || t.Contains("ô tô") || t.Contains("oto") || t.Contains("xe tải") || t.Contains("xe khách"))
            return PlateCategory.Car;

        return PlateCategory.Unknown;
    }

    /// <summary>Đưa biển số về dạng chuẩn (nếu nhận ra định dạng); không nhận ra thì chỉ in hoa và bỏ khoảng trắng.</summary>
    public static string Normalize(string? plate, string? vehicleType)
    {
        var compact = Clean(plate);
        if (compact.Length == 0) return string.Empty;

        var category = GetCategory(vehicleType);
        if (category == PlateCategory.NoPlate) return compact;

        return TrySplit(compact, category, out var head, out var number)
            ? $"{head}-{number}"
            : compact;
    }

    /// <summary>Trả về thông báo lỗi, hoặc null nếu biển số hợp lệ với loại xe.</summary>
    public static string? Validate(string? plate, string? vehicleType)
    {
        var compact = Clean(plate);
        if (compact.Length == 0) return "Vui lòng nhập biển số xe.";
        if (compact.Length > 15) return "Biển số quá dài.";

        var category = GetCategory(vehicleType);
        if (category == PlateCategory.NoPlate)
        {
            // Xe đạp không có biển số nhà nước: chỉ cần mã nhận dạng gồm chữ, số, dấu gạch ngang
            return Regex.IsMatch(compact, @"^[A-ZĐ0-9-]{2,15}$")
                ? null
                : "Mã xe đạp chỉ gồm chữ, số và dấu gạch ngang (2–15 ký tự).";
        }

        if (TrySplit(compact, category, out _, out _)) return null;

        return category switch
        {
            PlateCategory.Car => "Biển số ô tô không hợp lệ. Ví dụ: 30A-123.45, 51LD-123.45, 30A-1234.",
            PlateCategory.Motorbike => "Biển số xe máy không hợp lệ. Ví dụ: 29-B1 123.45, 59AB-123.45, 29-B1 1234.",
            _ => "Biển số không hợp lệ. Ví dụ ô tô: 30A-123.45; xe máy: 29-B1 123.45."
        };
    }

    // In hoa, bỏ khoảng trắng và dấu chấm. "29-B1 123.45" -> "29-B112345" -> bỏ gạch ngay sau mã tỉnh -> "29B112345"
    private static string Clean(string? plate)
    {
        if (string.IsNullOrWhiteSpace(plate)) return string.Empty;
        var s = plate.Trim().ToUpperInvariant().Replace(" ", "").Replace(".", "");
        if (s.Length > 3 && char.IsDigit(s[0]) && char.IsDigit(s[1]) && s[2] == '-')
            s = s.Remove(2, 1);
        return s;
    }

    private static bool TrySplit(string compact, PlateCategory category, out string head, out string number)
    {
        head = number = string.Empty;
        var dash = compact.IndexOf('-');

        if (dash >= 0)
        {
            // Có gạch ngang: tách đúng chỗ người dùng gõ, tránh hiểu nhầm 30A-12345 thành 30A1-2345
            if (compact.IndexOf('-', dash + 1) >= 0) return false;
            var h = compact[..dash];
            var n = compact[(dash + 1)..];
            if (!Number.IsMatch(n) || !HeadMatches(h, category)) return false;
            head = h;
            number = n;
            return true;
        }

        // Không có gạch ngang: thử theo đúng nhóm của loại xe
        foreach (var regex in CompactRegexes(category))
        {
            var m = regex.Match(compact);
            if (!m.Success) continue;
            head = m.Groups[1].Value;
            number = m.Groups[2].Value;
            return true;
        }
        return false;
    }

    private static bool HeadMatches(string head, PlateCategory category) => category switch
    {
        PlateCategory.Car => CarHead.IsMatch(head),
        PlateCategory.Motorbike => MotorbikeHead.IsMatch(head),
        _ => CarHead.IsMatch(head) || MotorbikeHead.IsMatch(head)
    };

    private static IEnumerable<Regex> CompactRegexes(PlateCategory category) => category switch
    {
        PlateCategory.Car => new[] { CarCompact },
        PlateCategory.Motorbike => new[] { MotorbikeCompact },
        _ => new[] { CarCompact, MotorbikeCompact }
    };
}
