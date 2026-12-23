using System.ComponentModel.DataAnnotations;
using System.Globalization;
using FreeTimePlanner.Core;
namespace FreeTimePlanner.Client.Services;

public sealed record PlannerSnapshot(IReadOnlyList<ScheduleEntry> Schedules, IReadOnlyList<Activity> Activities,
    IReadOnlyList<TimeSlot> FreeTime, IReadOnlyList<Recommendation> Recommendations)
{
    public IReadOnlyList<TimeSlot> Availability { get; init; } = [];
    public IReadOnlyList<Activity> EligibleActivities { get; init; } = [];
    public WeeklyAvailability WeeklyAvailability { get; init; } = new();
    public bool HasDailyAvailabilityOverride { get; init; }
}

// Browser-side orchestration; scheduling and ranking remain in the shared Core project.
public sealed class PlannerService(ICloudRecords store, GoalService goals)
{
    private readonly SemaphoreSlim writes = new(1, 1);
    private sealed record State(IReadOnlyList<ScheduleEntry> Schedules, IReadOnlyList<Activity> Activities,
        IReadOnlyList<RecommendationDecision> Decisions);
    private async Task<State> ReadAsync()
    {
        var schedules = store.LoadAsync<ScheduleEntry>("schedule");
        var activities = store.LoadAsync<Activity>("activity");
        var decisions = store.LoadAsync<RecommendationDecision>("decision");
        await Task.WhenAll(schedules, activities, decisions);
        return new(await schedules, await activities, await decisions);
    }
    private sealed record AvailabilityState(IReadOnlyList<TimeSlot> Windows, WeeklyAvailability Weekly, bool IsDailyOverride);
    private async Task<AvailabilityState> ReadAvailabilityAsync(DateTime day)
    {
        var rules = await store.LoadAsync<CloudAvailability>("availability");
        var weekday = rules.SingleOrDefault(r => r.Group == "weekdays");
        var weekend = rules.SingleOrDefault(r => r.Group == "weekends");
        // Nullable Day/Group keeps existing date-only records compatible with weekly records.
        var weekly = new WeeklyAvailability
        {
            WeekdayStart = ParseTime(weekday?.StartTime ?? "18:00"), WeekdayEnd = ParseTime(weekday?.EndTime ?? "23:00"),
            WeekendStart = ParseTime(weekend?.StartTime ?? "09:00"), WeekendEnd = ParseTime(weekend?.EndTime ?? "23:00")
        };
        var daily = rules.SingleOrDefault(r => r.Group is null && r.Day?.Date == day.Date);
        var window = daily is null ? weekly.WindowForDate(day) : new TimeSlot(
            day.Date.Add(ParseTime(daily.StartTime).ToTimeSpan()), day.Date.Add(ParseTime(daily.EndTime).ToTimeSpan()));
        return new([window], weekly, daily is not null);
    }
    private async Task<IReadOnlyList<TimeSlot>> WindowsAsync(DateTime day) => (await ReadAvailabilityAsync(day)).Windows;
    private static TimeOnly ParseTime(string time) => TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture);
    private static string FormatTime(TimeOnly? time) => time!.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
    public async Task<PlannerSnapshot> LoadAsync(DateTime day)
    {
        day = day.Date;
        var state = await ReadAsync();
        var schedules = state.Schedules.Where(s => s.Start < day.AddDays(1) && s.End > day).OrderBy(s => s.Start).ToList();
        var activities = state.Activities.Where(a => a.IsActive).OrderByDescending(a => a.Priority).ThenBy(a => a.Title).ToList();
        var excluded = activities.Where(a => IsSuggestionExcluded(state, a, day)).Select(a => a.Id).ToHashSet();
        var availability = await ReadAvailabilityAsync(day);
        var windows = availability.Windows;
        var free = windows.SelectMany(w => PlanningEngine.FindFreeTime(w.Start, w.End, schedules)).ToList();
        return new(schedules, activities, free, PlanningEngine.Recommend(free, activities, excluded))
        { Availability = windows, EligibleActivities = activities.Where(a => !excluded.Contains(a.Id)).ToList(),
            WeeklyAvailability = availability.Weekly, HasDailyAvailabilityOverride = availability.IsDailyOverride };
    }
    public async Task<IReadOnlyList<Recommendation>> GetSuggestionOptionsAsync(DateTime day, DateTime now)
    {
        if (day.Date < now.Date) return [];
        var snapshot = await LoadAsync(day);
        return PlanningEngine.Recommend(PlanningEngine.RemainingFreeTime(snapshot.FreeTime, now), snapshot.EligibleActivities, []);
    }
    public async Task<Recommendation?> GetFreeTimePromptAsync(DateTime now)
    {
        var snapshot = await LoadAsync(now.Date);
        return FreeTimePromptPicker.Pick(now, snapshot.FreeTime, snapshot.EligibleActivities, Random.Shared.Next,
            await goals.GetActivityMultipliersAsync(now.Date));
    }
    public Task SaveActivityAsync(Activity activity) => MutateAsync(async () =>
    {
        ValidateTitle(activity, activity.Title);
        if (activity.ActivityType is not ("OneTime" or "Repeatable")) throw new InvalidOperationException("Choose an activity type.");
        if (string.IsNullOrEmpty(activity.Id)) activity.Id = Guid.NewGuid().ToString();
        await store.SaveAsync("activity", activity.Id, activity);
    });
    public Task DeleteActivityAsync(string id) => MutateAsync(async () =>
    {
        var activity = (await store.LoadAsync<Activity>("activity")).SingleOrDefault(a => a.Id == id);
        if (activity is null) return;
        activity.IsActive = false;
        await store.SaveAsync("activity", id, activity);
    });
    public Task SaveScheduleAsync(ScheduleEntry entry) => MutateAsync(async () =>
    {
        ValidateTitle(entry, entry.Title);
        if (entry.End <= entry.Start) throw new InvalidOperationException("End time must follow start time.");
        var schedules = await store.LoadAsync<ScheduleEntry>("schedule");
        if (schedules.Any(s => s.Id != entry.Id && PlanningEngine.Overlaps(s.Start, s.End, entry.Start, entry.End)))
            throw new InvalidOperationException("This schedule overlaps an existing entry.");
        if (string.IsNullOrEmpty(entry.Id)) entry.Id = Guid.NewGuid().ToString();
        await store.SaveAsync("schedule", entry.Id, entry);
    });
    public Task DeleteScheduleAsync(string id) => MutateAsync(() => store.DeleteAsync("schedule", id));
    // Explicit calendar placement is independent of accept/skip history. Users can reuse
    // an activity at another free time, including after removing a previous calendar entry.
    public Task ScheduleActivityAsync(string activityId, DateTime start) => MutateAsync(async () =>
    {
        var state = await ReadAsync();
        var activity = FindActivity(state, activityId);
        var entry = await CreatePlacementAsync(state, activity, start, start.AddMinutes(activity.DurationMinutes));
        var decision = CreateDecision(activity.Id, entry.Start, entry.End, true);
        await store.SaveBatchAsync([new("schedule", entry.Id, entry), new("decision", decision.Id, decision)]);
    });
    public Task DecideAsync(Recommendation recommendation, bool accept) => MutateAsync(async () =>
    {
        var state = await ReadAsync();
        var activity = FindActivity(state, recommendation.ActivityId);
        if (IsSuggestionExcluded(state, activity, recommendation.Start.Date))
            throw new InvalidOperationException("This suggestion is no longer available. You can still use Place in calendar to choose another free time.");
        var changes = new List<CloudRecord>();
        if (accept)
        {
            var entry = await CreatePlacementAsync(state, activity, recommendation.Start, recommendation.End);
            changes.Add(new("schedule", entry.Id, entry));
        }
        var decision = CreateDecision(activity.Id, recommendation.Start, recommendation.End, accept);
        changes.Add(new("decision", decision.Id, decision));
        await store.SaveBatchAsync(changes);
    });
    private static Activity FindActivity(State state, string id) => state.Activities.SingleOrDefault(a => a.Id == id && a.IsActive)
        ?? throw new InvalidOperationException("Activity no longer exists. Refresh the planner.");
    private static bool IsSuggestionExcluded(State state, Activity activity, DateTime day) =>
        state.Decisions.Any(d => d.ActivityId == activity.Id && d.Kind == DecisionKind.Rejected && d.Start.Date == day.Date) ||
        state.Schedules.Any(s => s.ActivityId == activity.Id &&
            (activity.ActivityType == "OneTime" || (s.Start < day.Date.AddDays(1) && s.End > day.Date)));
    private async Task<ScheduleEntry> CreatePlacementAsync(State state, Activity activity, DateTime start, DateTime expectedEnd)
    {
        ValidateTitle(activity, activity.Title);
        var end = start.AddMinutes(activity.DurationMinutes);
        var windows = await WindowsAsync(start.Date);
        if (end != expectedEnd || !windows.Any(w => start >= w.Start && end <= w.End))
            throw new InvalidOperationException("The activity or availability changed. Refresh the planner.");
        if (state.Schedules.Any(s => PlanningEngine.Overlaps(s.Start, s.End, start, end)))
            throw new InvalidOperationException("This time is now occupied. Choose another free time.");
        return new() { Id = Guid.NewGuid().ToString(), ActivityId = activity.Id, Title = activity.Title,
            Start = start, End = end, Source = "Suggestion" };
    }
    private static RecommendationDecision CreateDecision(string activityId, DateTime start, DateTime end, bool accept) =>
        new() { Id = Guid.NewGuid().ToString(), ActivityId = activityId, Start = start, End = end,
            Kind = accept ? DecisionKind.Accepted : DecisionKind.Rejected };
    public Task BoostPrioritiesAsync(IEnumerable<string> activityIds) => MutateAsync(async () =>
    {
        var ids = activityIds.ToHashSet();
        var activities = (await store.LoadAsync<Activity>("activity")).Where(a => a.IsActive && ids.Contains(a.Id)).ToList();
        foreach (var activity in activities) activity.Priority = Math.Min(5, activity.Priority + 1);
        await store.SaveBatchAsync(activities.Select(a => new CloudRecord("activity", a.Id, a)));
    });
    public Task SaveAvailabilityAsync(DateTime day, AvailabilityRule rule) => MutateAsync(async () =>
    {
        Validator.ValidateObject(rule, new ValidationContext(rule), true);
        if (string.CompareOrdinal(rule.EndTime, rule.StartTime) <= 0)
            throw new InvalidOperationException("Availability end time must follow its start time.");
        await store.SaveAsync("availability", day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            new CloudAvailability(day.Date, rule.StartTime, rule.EndTime));
    });
    public Task SaveWeeklyAvailabilityAsync(WeeklyAvailability weekly) => MutateAsync(async () =>
    {
        Validator.ValidateObject(weekly, new ValidationContext(weekly), true);
        // Both groups update in one transaction and never overwrite date-specific record IDs.
        await store.SaveBatchAsync([
            new("availability", "weekly-weekdays", new CloudAvailability(null, FormatTime(weekly.WeekdayStart), FormatTime(weekly.WeekdayEnd), "weekdays")),
            new("availability", "weekly-weekends", new CloudAvailability(null, FormatTime(weekly.WeekendStart), FormatTime(weekly.WeekendEnd), "weekends"))
        ]);
    });
    public Task ResetDailyAvailabilityAsync(DateTime day) => MutateAsync(() =>
        store.DeleteAsync("availability", day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
    private static void ValidateTitle(object model, string title)
    {
        Validator.ValidateObject(model, new ValidationContext(model), true);
        if (string.IsNullOrWhiteSpace(title)) throw new InvalidOperationException("Enter a title.");
    }
    private async Task MutateAsync(Func<Task> action)
    {
        await writes.WaitAsync();
        try { using var session = store.BeginOperation(); await action(); } finally { writes.Release(); }
    }
}
public sealed record CloudAvailability(DateTime? Day, string StartTime, string EndTime, string? Group = null);
