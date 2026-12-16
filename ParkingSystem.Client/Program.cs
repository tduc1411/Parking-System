using Blazored.LocalStorage;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using ParkingSystem.Client;
using ParkingSystem.Client.Services;
using Microsoft.JSInterop;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// ============================
// HTTP Client
// ============================
builder.Services.AddScoped(sp => new HttpClient
{
    BaseAddress = new Uri(builder.HostEnvironment.BaseAddress)
});

// ============================
// LocalStorage
// ============================
builder.Services.AddBlazoredLocalStorage();

// ============================
// Authentication & Authorization
// ============================
builder.Services.AddAuthorizationCore();
builder.Services.AddScoped<AuthenticationStateProvider, SimpleAuthStateProvider>();
builder.Services.AddScoped<SimpleAuthStateProvider>();
builder.Services.AddSingleton<AuthTokenStore>();
builder.Services.AddScoped<UserService>();
builder.Services.AddScoped<AdminService>();
builder.Services.AddSingleton<IStaffManagementService, StaffManagementService>(); 

// ============================
// SignalR Connection - SINGLETON
// ============================
builder.Services.AddSingleton<ISignalRConnectionService, SignalRConnectionService>();

// ============================
// Application Services - SCOPED
// ============================
builder.Services.AddScoped<CustomerService>();
builder.Services.AddScoped<IReportService, ReportService>();
builder.Services.AddScoped<SlotService>();
builder.Services.AddScoped<StaffDashboardService>();
builder.Services.AddScoped<SubscriptionService>();   // Subscription & Payment
// ============================
// Build Host
// ============================
var host = builder.Build();

// ============================
// Initialize SignalR Connection
// ============================
// Nạp JWT đã lưu (nếu có) trước khi kết nối để hub nhận diện đúng người dùng
var tokenStore = host.Services.GetRequiredService<AuthTokenStore>();
try
{
    var js = host.Services.GetRequiredService<IJSRuntime>();
    tokenStore.Token = await js.InvokeAsync<string?>("localStorage.getItem", AuthTokenStore.StorageKey);
}
catch (Exception ex)
{
    Console.WriteLine($"⚠️ Cannot read stored token: {ex.Message}");
}

var connectionService = host.Services.GetRequiredService<ISignalRConnectionService>();
try
{
    await connectionService.StartAsync();
    Console.WriteLine("✅ SignalR connection established!");
}
catch (Exception ex)
{
    Console.WriteLine($"❌ Failed to connect to SignalR: {ex.Message}");
}

// ============================
// Run Application
// ============================
await host.RunAsync();
