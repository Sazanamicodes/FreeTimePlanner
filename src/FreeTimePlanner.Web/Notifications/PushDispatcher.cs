using FreeTimePlanner.Core;
using FreeTimePlanner.Infrastructure;
using Microsoft.EntityFrameworkCore;
namespace FreeTimePlanner.Web.Notifications;

public sealed class PushDispatcher(IServiceScopeFactory scopes, ILogger<PushDispatcher> logger, IConfiguration config) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(config["Push:TimeZone"] ?? "Asia/Tokyo");
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    var push = scope.ServiceProvider.GetRequiredService<PushManager>();
                    if (!push.Configured) continue;
                    var planner = scope.ServiceProvider.GetRequiredService<PlannerService>();
                    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<NotificationDbContext>>();
                    await using var db = await factory.CreateDbContextAsync(token);
                    var utc = DateTime.UtcNow;
                    var now = TimeZoneInfo.ConvertTimeFromUtc(utc, zone);
                    var snapshot = await planner.LoadAsync(now.Date);
                    foreach (var device in await db.Devices.AsNoTracking().Where(x => x.Enabled).ToListAsync(token))
                    {
                        var sentReminder = false;
                        if (device.Reminders)
                        {
                            foreach (var entry in snapshot.Schedules.Where(s => NotificationPolicy.ReminderIsDue(s, now)))
                            {
                                var key = NotificationPolicy.ReminderKey(entry);
                                if (await db.Receipts.AnyAsync(x => x.DeviceId == device.Id && x.EventKey == key, token)) continue;
                                if (await push.SendAsync(device, new("Coming up soon", $"{entry.Title} starts at {entry.Start:HH:mm}.", key), token))
                                {
                                    db.Receipts.Add(new() { DeviceId = device.Id, EventKey = key, SentUtc = utc });
                                    sentReminder = true;
                                    await db.SaveChangesAsync(token);
                                }
                            }
                        }
                        if (device.Suggestions && device.NextSuggestionUtc <= utc)
                        {
                            var candidate = !sentReminder && NotificationPolicy.SuggestionHours(now) ? await planner.GetFreeTimePromptAsync(now) : null;
                            var accepted = candidate is not null && await push.SendAsync(device,
                                new("You have some free time", $"How about {(candidate.End - candidate.Start).TotalMinutes:0} minutes of {candidate.Title}?", "free-time-suggestion"), token);
                            // A failed request or busy period retries after five minutes; successful suggestions are spaced out.
                            await db.Devices.Where(x => x.Id == device.Id).ExecuteUpdateAsync(setters => setters.SetProperty(x => x.NextSuggestionUtc,
                                utc.AddMinutes(accepted ? Random.Shared.Next(30, 61) : 5)), token);
                        }
                    }
                    await db.Receipts.Where(x => x.SentUtc < utc.AddDays(-30)).ExecuteDeleteAsync(token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception ex) { logger.LogWarning(ex, "Notification check could not complete."); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
