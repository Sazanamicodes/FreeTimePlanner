using System.Net;
using System.Text.Json;
using FreeTimePlanner.Core;
using FreeTimePlanner.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using WebPush;
namespace FreeTimePlanner.Web.Notifications;

public sealed record BrowserSubscription(string Endpoint, BrowserKeys Keys, string DeviceId);
public sealed record BrowserKeys(string P256dh, string Auth);
public sealed record PushMessage(string Title, string Body, string Tag, string Url = "/");

public sealed class PushManager
{
    private readonly IDbContextFactory<NotificationDbContext> factory;
    private readonly ILogger<PushManager> logger;
    private readonly string subject;
    private readonly VapidDetails keys;
    public bool Configured => Uri.TryCreate(subject, UriKind.Absolute, out var uri) && uri.Scheme is "mailto" or "https";
    public string PublicKey => keys.PublicKey;
    private sealed record StoredKeys(string PublicKey, string PrivateKey);
    public PushManager(IDbContextFactory<NotificationDbContext> factory, IWebHostEnvironment environment,
        IDataProtectionProvider protection, IConfiguration configuration, ILogger<PushManager> logger)
    {
        this.factory = factory;
        this.logger = logger;
        subject = configuration["Push:Subject"] ?? "";
        var protector = protection.CreateProtector("FreeTimePlanner.Vapid.v1");
        var file = Path.Combine(environment.ContentRootPath, "App_Data", "vapid.json");
        if (File.Exists(file))
        {
            var saved = JsonSerializer.Deserialize<StoredKeys>(File.ReadAllText(file))!;
            keys = new(subject, saved.PublicKey, protector.Unprotect(saved.PrivateKey));
        }
        else
        {
            keys = VapidHelper.GenerateVapidKeys();
            keys.Subject = subject;
            File.WriteAllText(file, JsonSerializer.Serialize(new StoredKeys(keys.PublicKey, protector.Protect(keys.PrivateKey))));
        }
    }
    public async Task SubscribeAsync(BrowserSubscription subscription, bool reminders, bool suggestions)
    {
        if (!Configured) throw new InvalidOperationException("Set Push:Subject to your real mailto: contact address or HTTPS site URL before enabling notifications.");
        if (!Guid.TryParse(subscription.DeviceId, out _) || !NotificationPolicy.IsAllowedPushEndpoint(subscription.Endpoint)
            || subscription.Endpoint.Length > 4096 || subscription.Keys is null || subscription.Keys.P256dh.Length is < 80 or > 100 || subscription.Keys.Auth.Length is < 16 or > 100)
            throw new InvalidOperationException("The browser returned an unsupported push subscription.");
        await using var db = await factory.CreateDbContextAsync();
        var device = await db.Devices.FindAsync(subscription.DeviceId);
        if (device is null)
        {
            // A browser endpoint can only belong to one device record.
            var old = await db.Devices.SingleOrDefaultAsync(x => x.Endpoint == subscription.Endpoint);
            if (old is not null) db.Devices.Remove(old);
            device = new() { Id = subscription.DeviceId, NextSuggestionUtc = DateTime.UtcNow.AddMinutes(Random.Shared.Next(30, 61)) };
            db.Devices.Add(device);
        }
        device.Endpoint = subscription.Endpoint;
        device.P256dh = subscription.Keys.P256dh;
        device.Auth = subscription.Keys.Auth;
        device.Enabled = true;
        device.Reminders = reminders;
        device.Suggestions = suggestions;
        await db.SaveChangesAsync();
    }
    public async Task DisableAsync(string id)
    {
        await using var db = await factory.CreateDbContextAsync();
        if (await db.Devices.FindAsync(id) is { } device) { device.Enabled = false; await db.SaveChangesAsync(); }
    }
    public async Task<NotificationDevice?> GetDeviceAsync(string id)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Devices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
    }
    public async Task TestAsync(string id, CancellationToken token = default)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var device = await db.Devices.FindAsync([id], token) ?? throw new InvalidOperationException("Enable notifications on this device first.");
        if (!device.Enabled || !await SendAsync(device, new("FreeTime Planner", "Your phone notifications are connected. Tap to open your planner.", "test"), token))
            throw new InvalidOperationException("The push service did not accept the test. Try enabling notifications again.");
    }
    public async Task<bool> SendAsync(NotificationDevice device, PushMessage message, CancellationToken token)
    {
        if (!Configured || !device.Enabled || !NotificationPolicy.IsAllowedPushEndpoint(device.Endpoint)) return false;
        try
        {
            using var client = new WebPushClient();
            var options = new Dictionary<string, object> { ["vapidDetails"] = keys, ["TTL"] = 300 };
            await client.SendNotificationAsync(new PushSubscription(device.Endpoint, device.P256dh, device.Auth),
                JsonSerializer.Serialize(new { message.Title, message.Body, message.Tag, url = "./?notification=1", expiresAt = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeMilliseconds() }, new JsonSerializerOptions(JsonSerializerDefaults.Web)), options, token);
            return true;
        }
        catch (WebPushException ex) when (ex.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound)
        {
            await DisableAsync(device.Id);
            return false;
        }
        catch (Exception ex) when (ex is WebPushException or HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("Push delivery was not accepted ({ErrorType}).", ex.GetType().Name);
            return false;
        }
    }
}
