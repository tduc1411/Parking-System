namespace ParkingSystem.Client.Services;

/// <summary>
/// Giữ JWT hiện tại trong bộ nhớ để SignalR gắn vào kết nối (AccessTokenProvider).
/// Token được lưu bền trong localStorage (key "authToken") và nạp lại khi app khởi động.
/// </summary>
public class AuthTokenStore
{
    public const string StorageKey = "authToken";

    public string? Token { get; set; }
}
