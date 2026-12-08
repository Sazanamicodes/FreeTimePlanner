using FreeTimePlanner.Web.Components;
using FreeTimePlanner.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using FreeTimePlanner.Web.Notifications;
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
var dataDirectory = Path.Combine(builder.Environment.ContentRootPath, "App_Data");
Directory.CreateDirectory(dataDirectory);
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDirectory, "keys")));
var databasePath = Path.Combine(dataDirectory, "FreeTimePlanner.db");
if (!File.Exists(databasePath)) File.Copy(Path.Combine(builder.Environment.ContentRootPath, "Data", "FreeTimePlanner.template.db"), databasePath);
builder.Services.AddDbContextFactory<PlannerDbContext>(options => options.UseSqlite($"Data Source={databasePath};Foreign Keys=True"));
builder.Services.AddScoped<PlannerService>();
builder.Services.AddDbContextFactory<NotificationDbContext>(options => options.UseSqlite($"Data Source={Path.Combine(dataDirectory, "Notifications.db")};Foreign Keys=True"));
builder.Services.AddSingleton<PushManager>();
builder.Services.AddHostedService<PushDispatcher>();
var app = builder.Build();
await using (var notificationDb = await app.Services.GetRequiredService<IDbContextFactory<NotificationDbContext>>().CreateDbContextAsync())
    await notificationDb.Database.EnsureCreatedAsync();
await using (var db = await app.Services.GetRequiredService<IDbContextFactory<PlannerDbContext>>().CreateDbContextAsync())
    await db.Database.ExecuteSqlRawAsync("INSERT OR IGNORE INTO Users (UserId, UserName, TimeZoneId) VALUES ('local-user', 'My planner', 'Asia/Tokyo')");
if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/Error", createScopeForErrors: true);
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();

