using System.Security.Claims;
using System.Text.Json;
using Blazored.LocalStorage;
using Microsoft.AspNetCore.Components.Authorization;
using ParkingSystem.Shared.Models;

namespace ParkingSystem.Client.Services;

public class SimpleAuthStateProvider : AuthenticationStateProvider
{
    private readonly ILocalStorageService _localStorage;
    private readonly AuthTokenStore _tokenStore;
    private const string USER_KEY = "currentUser";

    // Người dùng của RIÊNG tab này. localStorage dùng chung giữa các tab, còn JWT gửi lên hub
    // (AuthTokenStore) chỉ đọc một lần lúc mở tab. Nếu mỗi lần đều đọc lại localStorage thì
    // đăng nhập tài khoản khác ở tab bên cạnh sẽ làm tab này lệch vai trò so với token của nó.
    private ClaimsPrincipal? _cachedUser;

    public SimpleAuthStateProvider(ILocalStorageService localStorage, AuthTokenStore tokenStore)
    {
        _localStorage = localStorage;
        _tokenStore = tokenStore;
    }

    public override async Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        if (_cachedUser != null)
            return new AuthenticationState(_cachedUser);

        try
        {
            var userJson = await _localStorage.GetItemAsStringAsync(USER_KEY);
            
            // Có thông tin người dùng nhưng tab này không có token thì coi như chưa đăng nhập
            if (string.IsNullOrEmpty(userJson) || string.IsNullOrEmpty(_tokenStore.Token))
            {
                return new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity()));
            }

            var user = JsonSerializer.Deserialize<UserInfo>(userJson);
            
            if (user == null)
            {
                return new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity()));
            }

            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, user.UserId.ToString()),
                new Claim(ClaimTypes.Name, user.FullName),
                new Claim(ClaimTypes.Role, user.UserType),
                new Claim(ClaimTypes.Email, user.Email ?? ""),
                new Claim(ClaimTypes.MobilePhone, user.Phone ?? "")
            };

            var identity = new ClaimsIdentity(claims, "LocalStorage");
            var claimsPrincipal = new ClaimsPrincipal(identity);

            _cachedUser = claimsPrincipal;
            return new AuthenticationState(claimsPrincipal);
        }
        catch
        {
            return new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity()));
        }
    }

    public async Task MarkUserAsAuthenticated(UserInfo user, string? token = null)
    {
        var userJson = JsonSerializer.Serialize(user);
        await _localStorage.SetItemAsStringAsync(USER_KEY, userJson);

        if (!string.IsNullOrEmpty(token))
        {
            await _localStorage.SetItemAsStringAsync(AuthTokenStore.StorageKey, token);
            _tokenStore.Token = token;
        }

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.UserId.ToString()),
            new Claim(ClaimTypes.Name, user.FullName),
            new Claim(ClaimTypes.Role, user.UserType),
            new Claim(ClaimTypes.Email, user.Email ?? ""),
            new Claim(ClaimTypes.MobilePhone, user.Phone ?? "")
        };

        var identity = new ClaimsIdentity(claims, "LocalStorage");
        var claimsPrincipal = new ClaimsPrincipal(identity);

        _cachedUser = claimsPrincipal;
        NotifyAuthenticationStateChanged(Task.FromResult(new AuthenticationState(claimsPrincipal)));
    }

    public async Task MarkUserAsLoggedOut()
    {
        await _localStorage.RemoveItemAsync(USER_KEY);
        await _localStorage.RemoveItemAsync(AuthTokenStore.StorageKey);
        _tokenStore.Token = null;
        _cachedUser = null;

        var identity = new ClaimsIdentity();
        var claimsPrincipal = new ClaimsPrincipal(identity);

        NotifyAuthenticationStateChanged(Task.FromResult(new AuthenticationState(claimsPrincipal)));
    }

    public async Task<UserInfo?> GetCurrentUser()
    {
        try
        {
            var userJson = await _localStorage.GetItemAsStringAsync(USER_KEY);
            return string.IsNullOrEmpty(userJson) 
                ? null 
                : JsonSerializer.Deserialize<UserInfo>(userJson);
        }
        catch
        {
            return null;
        }
    }
}