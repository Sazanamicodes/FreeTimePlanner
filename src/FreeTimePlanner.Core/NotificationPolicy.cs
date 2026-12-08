namespace FreeTimePlanner.Core;
public static class NotificationPolicy
{
    public static bool ReminderIsDue(ScheduleEntry entry, DateTime now)
        => entry.Start >= now && entry.Start <= now.AddMinutes(5) && entry.End > entry.Start;
    public static string ReminderKey(ScheduleEntry entry) => $"schedule:{entry.Id}:{entry.Start.Ticks}";
    public static bool SuggestionHours(DateTime now) => now.Hour >= 8 && now.Hour < 23;
    public static bool IsAllowedPushEndpoint(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Port != 443 || uri.UserInfo.Length > 0) return false;
        var host = uri.IdnHost.ToLowerInvariant();
        return host is "fcm.googleapis.com" or "updates.push.services.mozilla.com" or "web.push.apple.com"
            || host.EndsWith(".notify.windows.com", StringComparison.Ordinal);
    }
}
