using System.ComponentModel.DataAnnotations;
using FreeTimePlanner.Core;
using Microsoft.EntityFrameworkCore;
namespace FreeTimePlanner.Infrastructure;
public sealed record PlannerSnapshot(IReadOnlyList<ScheduleEntry> Schedules, IReadOnlyList<Activity> Activities,
    IReadOnlyList<TimeSlot> FreeTime, IReadOnlyList<Recommendation> Recommendations)
{
    public IReadOnlyList<TimeSlot> Availability { get; init; } = [];
    public IReadOnlyList<Activity> EligibleActivities { get; init; } = [];
}
public sealed class PlannerService(IDbContextFactory<PlannerDbContext> factory)
{
    private const string UserId = "local-user";
    // Serializes writes across circuits in this single-process personal application.
    private static readonly SemaphoreSlim WriteGate = new(1, 1);
    public async Task<PlannerSnapshot> LoadAsync(DateTime day)
    {
        day = day.Date;
        var next = day.AddDays(1);
        await using var db = await factory.CreateDbContextAsync();
        var schedules = await db.Schedules.AsNoTracking().Where(s => s.UserId == UserId && s.Start < next && s.End > day).OrderBy(s => s.Start).ToListAsync();
        var activities = await db.Activities.AsNoTracking().Where(a => a.UserId == UserId && a.IsActive).OrderByDescending(a => a.Priority).ThenBy(a => a.Title).ToListAsync();
        var decisions = await db.Decisions.AsNoTracking().Where(d => d.UserId == UserId && (d.Kind == DecisionKind.Accepted || (d.Start >= day && d.Start < next && d.Kind == DecisionKind.Rejected))).ToListAsync();
        var excluded = decisions.Where(d => d.Start.Date == day || activities.Any(a => a.Id == d.ActivityId && a.ActivityType == "OneTime" && d.Kind == DecisionKind.Accepted)).Select(d => d.ActivityId);
        var windows = await AvailabilityWindowsAsync(db, day);
        var slots = windows.SelectMany(w => PlanningEngine.FindFreeTime(w.Start, w.End, schedules)).ToList();
        return new(schedules, activities, slots, PlanningEngine.Recommend(slots, activities, excluded)) { Availability = windows, EligibleActivities = activities.Where(a => !excluded.Contains(a.Id)).ToList() };
    }
    // Both the manual finder and automatic popup use these same eligible, future slots.
    public async Task<IReadOnlyList<Recommendation>> GetSuggestionOptionsAsync(DateTime day, DateTime now)
    {
        var snapshot = await LoadAsync(day.Date);
        if (day.Date < now.Date) return [];
        var slots = PlanningEngine.RemainingFreeTime(snapshot.FreeTime, now);
        return PlanningEngine.Recommend(slots, snapshot.EligibleActivities, []);
    }
    public async Task<Recommendation?> GetFreeTimePromptAsync(DateTime now)
    {
        var snapshot = await LoadAsync(now.Date);
        return FreeTimePromptPicker.Pick(now, snapshot.FreeTime, snapshot.EligibleActivities, Random.Shared.Next);
    }
    public Task SaveScheduleAsync(ScheduleEntry entry) => MutateAsync(async db =>
    {
        Validate(entry);
        if (entry.End <= entry.Start) throw new InvalidOperationException("End time must follow start time.");
        if (await db.Schedules.AnyAsync(s => s.UserId == UserId && s.Id != entry.Id && s.Start < entry.End && s.End > entry.Start))
            throw new InvalidOperationException("This schedule overlaps an existing entry.");
        entry.UserId = UserId;
        if (string.IsNullOrEmpty(entry.Id)) { entry.Id = Guid.NewGuid().ToString(); db.Schedules.Add(entry); }
        else
        {
            var stored = await db.Schedules.SingleOrDefaultAsync(s => s.Id == entry.Id && s.UserId == UserId) ?? throw new InvalidOperationException("Schedule no longer exists.");
            db.Entry(stored).CurrentValues.SetValues(entry);
        }
    });
    public Task SaveActivityAsync(Activity activity) => MutateAsync(async db =>
    {
        Validate(activity);
        activity.UserId = UserId;
        if (string.IsNullOrEmpty(activity.Id)) { activity.Id = Guid.NewGuid().ToString(); db.Activities.Add(activity); }
        else
        {
            var stored = await db.Activities.SingleOrDefaultAsync(a => a.Id == activity.Id && a.UserId == UserId) ?? throw new InvalidOperationException("Activity no longer exists.");
            db.Entry(stored).CurrentValues.SetValues(activity);
        }
    });
    public Task DeleteScheduleAsync(string id) => MutateAsync(async db =>
    {
        if (await db.Schedules.SingleOrDefaultAsync(s => s.Id == id && s.UserId == UserId) is { } entry) db.Schedules.Remove(entry);
    });
    // Archive to preserve suggestion history and the original RESTRICT foreign key.
    public Task DeleteActivityAsync(string id) => MutateAsync(async db =>
    {
        if (await db.Activities.SingleOrDefaultAsync(a => a.Id == id && a.UserId == UserId) is { } activity) activity.IsActive = false;
    });
    // Dragging an activity is an explicit acceptance, with the same persistence and conflict safeguards.
    public async Task ScheduleActivityAsync(string activityId, DateTime start)
    {
        await using var db = await factory.CreateDbContextAsync();
        var activity = await db.Activities.AsNoTracking().SingleOrDefaultAsync(a => a.Id == activityId && a.UserId == UserId && a.IsActive)
            ?? throw new InvalidOperationException("Activity no longer exists. Refresh the planner.");
        await DecideAsync(new(activity.Id, activity.Title, start, start.AddMinutes(activity.DurationMinutes), activity.Priority, activity.Interest), true);
    }
    public Task DecideAsync(Recommendation recommendation, bool accept) => MutateAsync(async db =>
    {
        var day = recommendation.Start.Date;
        var next = day.AddDays(1);
        var activity = await db.Activities.SingleOrDefaultAsync(a => a.Id == recommendation.ActivityId && a.UserId == UserId && a.IsActive)
            ?? throw new InvalidOperationException("Activity no longer exists. Refresh the planner.");
        if (await db.Decisions.AnyAsync(d => d.UserId == UserId && d.ActivityId == activity.Id &&
            ((d.Start >= day && d.Start < next && (d.Kind == DecisionKind.Accepted || d.Kind == DecisionKind.Rejected)) ||
            (activity.ActivityType == "OneTime" && d.Kind == DecisionKind.Accepted))))
            throw new InvalidOperationException("This activity already has a decision. Refresh the planner.");
        if (accept)
        {
            var end = recommendation.Start.AddMinutes(activity.DurationMinutes);
            var windows = await AvailabilityWindowsAsync(db, day);
            if (end != recommendation.End || !windows.Any(w => recommendation.Start >= w.Start && end <= w.End))
                throw new InvalidOperationException("The activity changed. Refresh the planner.");
            if (await db.Schedules.AnyAsync(s => s.UserId == UserId && s.Start < end && s.End > recommendation.Start))
                throw new InvalidOperationException("This time is now occupied. Refresh the planner.");
            db.Schedules.Add(new() { Id = Guid.NewGuid().ToString(), UserId = UserId, ActivityId = activity.Id, Title = activity.Title, Start = recommendation.Start, End = end, Source = "Suggestion" });
        }
        db.Decisions.Add(new() { Id = Guid.NewGuid().ToString(), UserId = UserId, ActivityId = activity.Id, Start = recommendation.Start, End = recommendation.End, Kind = accept ? DecisionKind.Accepted : DecisionKind.Rejected });
    });
    public Task BoostPrioritiesAsync(IEnumerable<string> activityIds) => MutateAsync(async db =>
    {
        var ids = activityIds.Distinct().ToArray();
        var activities = await db.Activities.Where(a => a.UserId == UserId && a.IsActive && ids.Contains(a.Id)).ToListAsync();
        foreach (var activity in activities) activity.Priority = Math.Min(5, activity.Priority + 1);
    });
    public Task SaveAvailabilityAsync(DateTime day, AvailabilityRule rule) => MutateAsync(async db =>
    {
        Validator.ValidateObject(rule, new ValidationContext(rule), true);
        if (string.CompareOrdinal(rule.EndTime, rule.StartTime) <= 0)
            throw new InvalidOperationException("Availability end time must follow its start time.");
        // Additive table only; preserve all original tables and existing weekly defaults.
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS DateAvailability (UserId TEXT NOT NULL, Day TEXT NOT NULL, StartTime TEXT NOT NULL, EndTime TEXT NOT NULL, PRIMARY KEY (UserId, Day))");
        var existing = await db.DateAvailability.FindAsync(UserId, day.Date);
        if (existing is null)
        {
            existing = new() { UserId = UserId, Day = day.Date };
            db.DateAvailability.Add(existing);
        }
        existing.StartTime = rule.StartTime;
        existing.EndTime = rule.EndTime;
    });
    public Task SaveAvailabilityAsync(AvailabilityRule rule) => MutateAsync(async db =>
    {
        Validator.ValidateObject(rule, new ValidationContext(rule), true);
        if (string.CompareOrdinal(rule.EndTime, rule.StartTime) <= 0)
            throw new InvalidOperationException("Availability end time must follow its start time.");
        // The editor explicitly replaces this weekday's windows with one recurring window.
        var previous = await db.AvailabilityRules.Where(r => r.UserId == UserId && r.DayOfWeek == rule.DayOfWeek).ToListAsync();
        db.AvailabilityRules.RemoveRange(previous);
        db.AvailabilityRules.Add(new() { Id = Guid.NewGuid().ToString(), UserId = UserId, DayOfWeek = rule.DayOfWeek,
            StartTime = rule.StartTime, EndTime = rule.EndTime, IsEnabled = true });
    });
    private static async Task<IReadOnlyList<TimeSlot>> AvailabilityWindowsAsync(PlannerDbContext db, DateTime day)
    {
        var hasDateTable = await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE type='table' AND name='DateAvailability'").SingleAsync() > 0;
        if (hasDateTable)
        {
            var dated = await db.DateAvailability.AsNoTracking().SingleOrDefaultAsync(r => r.UserId == UserId && r.Day == day.Date);
            if (dated is not null) return [new(day.Date.Add(TimeOnly.ParseExact(dated.StartTime, "HH:mm").ToTimeSpan()), day.Date.Add(TimeOnly.ParseExact(dated.EndTime, "HH:mm").ToTimeSpan()))];
        }
        var weekday = ((int)day.DayOfWeek + 6) % 7 + 1;
        var rules = await db.AvailabilityRules.AsNoTracking().Where(r => r.UserId == UserId && r.DayOfWeek == weekday).ToListAsync();
        if (rules.Count == 0) return [new(day.Date.AddHours(9), day.Date.AddHours(23))];
        var windows = rules.Where(r => r.IsEnabled).Select(r => new TimeSlot(
            day.Date.Add(TimeOnly.ParseExact(r.StartTime, "HH:mm").ToTimeSpan()),
            day.Date.Add(TimeOnly.ParseExact(r.EndTime, "HH:mm").ToTimeSpan()))).OrderBy(w => w.Start);
        var merged = new List<TimeSlot>();
        foreach (var window in windows)
        {
            if (merged.Count > 0 && window.Start <= merged[^1].End)
                merged[^1] = new(merged[^1].Start, window.End > merged[^1].End ? window.End : merged[^1].End);
            else merged.Add(window);
        }
        return merged;
    }
    private static void Validate(object model)
    {
        Validator.ValidateObject(model, new ValidationContext(model), true);
        var title = model is Activity a ? a.Title : ((ScheduleEntry)model).Title;
        if (string.IsNullOrWhiteSpace(title)) throw new InvalidOperationException("Enter a title.");
    }
    private async Task MutateAsync(Func<PlannerDbContext, Task> action)
    {
        await WriteGate.WaitAsync();
        try
        {
            await using var db = await factory.CreateDbContextAsync();
            await action(db);
            await db.SaveChangesAsync();
        }
        finally { WriteGate.Release(); }
    }
}
