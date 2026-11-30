using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ParkingSystem.Server.Models;

namespace ParkingSystem.Server.Services;

/// <summary>
/// Tạo JWT cho người dùng sau khi đăng nhập. Cấu hình ở section "Jwt" (Key, Issuer, Audience, ExpireMinutes).
/// </summary>
public class JwtTokenService
{
    private readonly string _issuer;
    private readonly string _audience;
    private readonly int _expireMinutes;

    public SymmetricSecurityKey SigningKey { get; }

    public JwtTokenService(IConfiguration configuration)
    {
        var key = configuration["Jwt:Key"];
        if (string.IsNullOrWhiteSpace(key) || Encoding.UTF8.GetByteCount(key) < 32)
        {
            throw new InvalidOperationException(
                "Thiếu cấu hình Jwt:Key (tối thiểu 32 ký tự). Đặt bằng user-secrets hoặc biến môi trường Jwt__Key.");
        }

        _issuer = configuration["Jwt:Issuer"] ?? "ParkingSystem";
        _audience = configuration["Jwt:Audience"] ?? "ParkingSystemClient";
        _expireMinutes = int.TryParse(configuration["Jwt:ExpireMinutes"], out var m) ? m : 720;
        SigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key));
    }

    public string CreateToken(UserInfo user)
    {
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = _issuer,
            Audience = _audience,
            Expires = DateTime.UtcNow.AddMinutes(_expireMinutes),
            SigningCredentials = new SigningCredentials(SigningKey, SecurityAlgorithms.HmacSha256),
            Subject = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, user.UserId.ToString()),
                new Claim(ClaimTypes.Name, user.FullName),
                new Claim(ClaimTypes.Role, user.UserType)
            })
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    public string Issuer => _issuer;
    public string Audience => _audience;
}
