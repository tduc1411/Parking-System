namespace ParkingSystem.Server.Services;

/// <summary>
/// Quy tắc tính phí (cấu hình ở section "Parking" trong appsettings, có giá trị mặc định).
/// </summary>
public class BillingOptions
{
    /// <summary>Số phút đầu miễn phí.</summary>
    public int FreeMinutes { get; set; } = 10;

    /// <summary>Làm tròn LÊN theo từng block (phút), ví dụ 60 = làm tròn lên giờ.</summary>
    public int BlockMinutes { get; set; } = 60;

    /// <summary>Phí tối đa cho mỗi 24 giờ = đơn giá giờ × số giờ này (tối đa 24).</summary>
    public int DailyCapHours { get; set; } = 10;

    public static BillingOptions From(IConfiguration configuration)
    {
        var o = new BillingOptions();
        if (int.TryParse(configuration["Parking:FreeMinutes"], out var free) && free >= 0) o.FreeMinutes = free;
        if (int.TryParse(configuration["Parking:BillingBlockMinutes"], out var block) && block > 0) o.BlockMinutes = block;
        if (int.TryParse(configuration["Parking:DailyCapHours"], out var cap) && cap > 0) o.DailyCapHours = Math.Min(cap, 24);
        return o;
    }

    public string Describe() =>
        $"Miễn phí {FreeMinutes} phút đầu; làm tròn lên mỗi {BlockMinutes} phút; tối đa {DailyCapHours} giờ giá cho mỗi 24 giờ.";
}

public static class ParkingFeeCalculator
{
    /// <summary>
    /// Phí = (số ngày trọn 24h × trần ngày) + min(phí phần dư làm tròn lên theo block, trần ngày).
    /// Dưới ngưỡng miễn phí thì không thu.
    /// </summary>
    public static decimal Calculate(DateTime checkIn, DateTime checkOut, decimal pricePerHour, BillingOptions options)
    {
        var minutes = Math.Max((checkOut - checkIn).TotalMinutes, 0);
        if (minutes <= options.FreeMinutes) return 0;

        var block = Math.Max(options.BlockMinutes, 1);
        var blockPrice = pricePerHour * block / 60m;
        var dailyCap = pricePerHour * Math.Min(Math.Max(options.DailyCapHours, 1), 24);

        var fullDays = (int)(minutes / 1440);
        var remainder = minutes - fullDays * 1440;
        var remainderBlocks = (decimal)Math.Ceiling(remainder / block);
        var remainderFee = Math.Min(remainderBlocks * blockPrice, dailyCap);

        return Math.Round(fullDays * dailyCap + remainderFee, 0);
    }
}
