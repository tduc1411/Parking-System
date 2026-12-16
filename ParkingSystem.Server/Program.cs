using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.SignalR;
using Microsoft.IdentityModel.Tokens;
using Microsoft.EntityFrameworkCore;
using ParkingSystem.Server.Components;
using ParkingSystem.Server.Endpoints;
using ParkingSystem.Server.Hubs;
using ParkingSystem.Server.Models;
using ParkingSystem.Server.Services;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddDbContext<ParkingManagementContext>(options =>
{
    options.UseSqlServer(builder.Configuration.GetConnectionString("MyParkingManagementContext"));
});

builder.Services.AddHostedService<NotificationBackgroundService>();

// ============ Subscription & Payment ============
builder.Services.AddScoped<SubscriptionPaymentService>();
builder.Services.Configure<VnPayOptions>(builder.Configuration.GetSection("VnPay"));
builder.Services.AddScoped<VnPayService>();
builder.Services.AddHostedService<SubscriptionMaintenanceService>();

// ============ JWT Authentication ============
builder.Services.AddSingleton<JwtTokenService>();
var jwtService = new JwtTokenService(builder.Configuration); // kiểm tra cấu hình Jwt:Key ngay khi khởi động
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtService.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtService.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = jwtService.SigningKey,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1),
            NameClaimType = ClaimTypes.NameIdentifier,
            RoleClaimType = ClaimTypes.Role
        };

        // SignalR (WebSocket) gửi token qua query string access_token
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(accessToken) &&
                    context.HttpContext.Request.Path.StartsWithSegments("/parkinghub"))
                {
                    context.Token = accessToken;
                }
                return Task.CompletedTask;
            }
        };
    });
builder.Services.AddAuthorization();
// Add SignalR
builder.Services.AddSignalR(options =>
    {
        options.EnableDetailedErrors = true;
        options.AddFilter<HubAuthorizationFilter>(); // đăng nhập + phân quyền theo vai trò cho từng hàm
    })
    .AddJsonProtocol(options =>
    {
        // Xử lý circular reference
        options.PayloadSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
        // Hoặc dùng: ReferenceHandler.Preserve (giữ lại references)

        options.PayloadSerializerOptions.WriteIndented = false;
        options.PayloadSerializerOptions.PropertyNamingPolicy = null;

        // Không bao giờ gửi PasswordHash về client (chỉ ảnh hưởng chiều serialize, vẫn nhận được khi client gửi lên)
        options.PayloadSerializerOptions.TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                typeInfo =>
                {
                    foreach (var property in typeInfo.Properties)
                    {
                        if (string.Equals(property.Name, "PasswordHash", StringComparison.OrdinalIgnoreCase))
                        {
                            property.ShouldSerialize = static (_, _) => false;
                        }
                    }
                }
            }
        };
    });// Program.cs
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowBlazor", policy =>
    {
        policy.WithOrigins("https://localhost:7068","http://localhost:5185") 
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials(); // Quan trọng cho SignalR
    });
});


var app = builder.Build();
// Sau khi build
app.UseCors("AllowBlazor");
// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseStaticFiles(); // Remove the duplicate later

app.UseRouting(); // Must come before UseAntiforgery

app.UseAuthentication();
app.UseAuthorization();

app.UseAntiforgery(); // Must come after UseRouting

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// Map SignalR hub
app.MapHub<ParkingHub>("/parkinghub");

// Subscription & Payment: VNPay gọi về qua HTTP (IPN + Return URL)
app.MapVnPayEndpoints();


app.Run();