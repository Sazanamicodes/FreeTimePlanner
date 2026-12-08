using System.ComponentModel.DataAnnotations;
namespace FreeTimePlanner.Core;
public sealed class ScheduleEntry
{
    public string UserId { get; set; } = "local-user";
    public string? ActivityId { get; set; }
    public string? Location { get; set; }
    public string Source { get; set; } = "Manual";
    public string Id { get; set; } = "";
    [Required, StringLength(120)] public string Title { get; set; } = "";
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
}
public sealed class Activity
{
    public string UserId { get; set; } = "local-user";
    public string ActivityType { get; set; } = "OneTime";
    public bool IsActive { get; set; } = true;
    public string Id { get; set; } = "";
    [Required, StringLength(120)] public string Title { get; set; } = "";
    [Range(1, 840)] public int DurationMinutes { get; set; } = 30;
    [Range(1, 5)] public int Priority { get; set; } = 3;
    [Range(1, 5)] public int Interest { get; set; } = 3;
}
public enum DecisionKind { Pending, Accepted, Rejected, Expired }
public sealed class RecommendationDecision
{
    public string UserId { get; set; } = "local-user";
    public string Id { get; set; } = "";
    public string ActivityId { get; set; } = "";
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public DecisionKind Kind { get; set; }
}
public sealed record TimeSlot(DateTime Start, DateTime End)
{
    public double Minutes => (End - Start).TotalMinutes;
}
public sealed record Recommendation(string ActivityId, string Title, DateTime Start, DateTime End, int Priority, int Interest);
public static class PlanningEngine
{
    public static bool Overlaps(DateTime start, DateTime end, DateTime otherStart, DateTime otherEnd)
        => start < otherEnd && end > otherStart;
    public static IReadOnlyList<TimeSlot> FindFreeTime(DateTime start, DateTime end, IEnumerable<ScheduleEntry> schedules)
    {
        if (end <= start) throw new ArgumentException("Availability end must follow its start.");
        var slots = new List<TimeSlot>();
        var cursor = start;
        foreach (var entry in schedules.Where(s => s.End > s.Start && Overlaps(start, end, s.Start, s.End)).OrderBy(s => s.Start))
        {
            var busyStart = entry.Start < start ? start : entry.Start;
            var busyEnd = entry.End > end ? end : entry.End;
            if (busyStart > cursor) slots.Add(new(cursor, busyStart));
            if (busyEnd > cursor) cursor = busyEnd;
        }
        if (cursor < end) slots.Add(new(cursor, end));
        return slots;
    }
    // Display and schedule only the unelapsed portion, at whole-minute precision.
    public static IReadOnlyList<TimeSlot> RemainingFreeTime(IEnumerable<TimeSlot> slots, DateTime now)
    {
        var earliest = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerMinute, now.Kind);
        if (earliest < now) earliest = earliest.AddMinutes(1);
        return slots.Where(s => s.End > earliest)
            .Select(s => new TimeSlot(s.Start < earliest ? earliest : s.Start, s.End))
            .Where(s => s.End > s.Start).ToList();
    }
    public static IReadOnlyList<TimeSlot> FreeTimeForDay(IEnumerable<TimeSlot> slots, DateTime day, DateTime now)
        => day.Date == now.Date ? RemainingFreeTime(slots, now) : slots.ToList();
    public static IReadOnlyList<Recommendation> Recommend(IEnumerable<TimeSlot> slots, IEnumerable<Activity> activities, IEnumerable<string> excludedIds)
    {
        var excluded = excludedIds.ToHashSet();
        var remaining = activities.Where(a => !excluded.Contains(a.Id) && a.DurationMinutes > 0)
            .OrderByDescending(a => a.Priority).ThenByDescending(a => a.Interest)
            .ThenBy(a => a.DurationMinutes).ThenBy(a => a.Id).ToList();
        var results = new List<Recommendation>();
        foreach (var slot in slots.OrderBy(s => s.Start))
        {
            var cursor = slot.Start;
            while (remaining.FirstOrDefault(a => a.DurationMinutes <= (slot.End - cursor).TotalMinutes) is { } activity)
            {
                var end = cursor.AddMinutes(activity.DurationMinutes);
                results.Add(new(activity.Id, activity.Title, cursor, end, activity.Priority, activity.Interest));
                remaining.Remove(activity);
                cursor = end;
            }
        }
        return results;
    }
}

// Existing AvailabilityRules schema uses ISO weekdays: Monday=1, Sunday=7.
public sealed class AvailabilityRule
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "local-user";
    [Range(1, 7)] public int DayOfWeek { get; set; }
    [Required, RegularExpression(@"^(?:[01]\d|2[0-3]):[0-5]\d$")]
    public string StartTime { get; set; } = "09:00";
    [Required, RegularExpression(@"^(?:[01]\d|2[0-3]):[0-5]\d$")]
    public string EndTime { get; set; } = "23:00";
    public bool IsEnabled { get; set; } = true;
}

public sealed class DatedAvailability
{
    public string UserId { get; set; } = "local-user";
    public DateTime Day { get; set; }
    public string StartTime { get; set; } = "09:00";
    public string EndTime { get; set; } = "23:00";
}
