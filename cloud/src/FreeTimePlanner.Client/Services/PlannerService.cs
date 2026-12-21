using System.ComponentModel.DataAnnotations;
using System.Globalization;
using FreeTimePlanner.Core;
namespace FreeTimePlanner.Client.Services;

public sealed record PlannerSnapshot(IReadOnlyList<ScheduleEntry> Schedules, IReadOnlyList<Activity> Activities,
    IReadOnlyList<TimeSlot> FreeTime, IReadOnlyList<Recommendation> Recommendations)
{
    public IReadOnlyList<TimeSlot> Availability { get; init; } = [];
    public IReadOnlyList<Activity> EligibleActivities { get; init; } = [];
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
    private async Task<IReadOnlyList<TimeSlot>> WindowsAsync(DateTime day)
    {
        var rules = await store.LoadAsync<CloudAvailability>("availability");
        var rule = rules.FirstOrDefault(r => r.Day.Date == day.Date);
        var from = rule?.StartTime ?? "09:00";
        var until = rule?.EndTime ?? "23:00";
        return [new(day.Date.Add(TimeOnly.ParseExact(from, "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan()),
            day.Date.Add(TimeOnly.ParseExact(until, "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan()))];
    }
    public async Task<PlannerSnapshot> LoadAsync(DateTime day)
    {
        day = day.Date;
        var state = await ReadAsync();
        var schedules = state.Schedules.Where(s => s.Start < day.AddDays(1) && s.End > day).OrderBy(s => s.Start).ToList();
        var activities = state.Activities.Where(a => a.IsActive).OrderByDescending(a => a.Priority).ThenBy(a => a.Title).ToList();
        var excluded = state.Decisions.Where(d =>
            (d.Start.Date == day && d.Kind is DecisionKind.Accepted or DecisionKind.Rejected) ||
            (d.Kind == DecisionKind.Accepted && activities.Any(a => a.Id == d.ActivityId && a.ActivityType == "OneTime")))
            .Select(d => d.ActivityId).ToHashSet();
        var windows = await WindowsAsync(day);
        var free = windows.SelectMany(w => PlanningEngine.FindFreeTime(w.Start, w.End, schedules)).ToList();
        return new(schedules, activities, free, PlanningEngine.Recommend(free, activities, excluded))
        { Availability = windows, EligibleActivities = activities.Where(a => !excluded.Contains(a.Id)).ToList() };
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
    public async Task ScheduleActivityAsync(string activityId, DateTime start)
    {
        var activity = (await store.LoadAsync<Activity>("activity")).SingleOrDefault(a => a.Id == activityId && a.IsActive)
            ?? throw new InvalidOperationException("Activity no longer exists. Refresh the planner.");
        await DecideAsync(new(activity.Id, activity.Title, start, start.AddMinutes(activity.DurationMinutes), activity.Priority, activity.Interest), true);
    }
    public Task DecideAsync(Recommendation recommendation, bool accept) => MutateAsync(async () =>
    {
        var state = await ReadAsync();
        var activity = state.Activities.SingleOrDefault(a => a.Id == recommendation.ActivityId && a.IsActive)
            ?? throw new InvalidOperationException("Activity no longer exists. Refresh the planner.");
        var day = recommendation.Start.Date;
        if (state.Decisions.Any(d => d.ActivityId == activity.Id &&
            ((d.Start.Date == day && d.Kind is DecisionKind.Accepted or DecisionKind.Rejected) ||
             (activity.ActivityType == "OneTime" && d.Kind == DecisionKind.Accepted))))
            throw new InvalidOperationException("This activity already has a decision. Refresh the planner.");
        var changes = new List<CloudRecord>();
        if (accept)
        {
            var end = recommendation.Start.AddMinutes(activity.DurationMinutes);
            var windows = await WindowsAsync(day);
            if (end != recommendation.End || !windows.Any(w => recommendation.Start >= w.Start && end <= w.End))
                throw new InvalidOperationException("The activity or availability changed. Refresh the planner.");
            if (state.Schedules.Any(s => PlanningEngine.Overlaps(s.Start, s.End, recommendation.Start, end)))
                throw new InvalidOperationException("This time is now occupied. Refresh the planner.");
            var entry = new ScheduleEntry { Id = Guid.NewGuid().ToString(), ActivityId = activity.Id, Title = activity.Title,
                Start = recommendation.Start, End = end, Source = "Suggestion" };
            changes.Add(new("schedule", entry.Id, entry));
        }
        var decision = new RecommendationDecision { Id = Guid.NewGuid().ToString(), ActivityId = activity.Id,
            Start = recommendation.Start, End = recommendation.End, Kind = accept ? DecisionKind.Accepted : DecisionKind.Rejected };
        changes.Add(new("decision", decision.Id, decision));
        await store.SaveBatchAsync(changes);
    });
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
    private static void ValidateTitle(object model, string title)
    {
        Validator.ValidateObject(model, new ValidationContext(model), true);
        if (string.IsNullOrWhiteSpace(title)) throw new InvalidOperationException("Enter a title.");
    }
    private async Task MutateAsync(Func<Task> action)
    {
        await writes.WaitAsync();
        try { await action(); } finally { writes.Release(); }
    }
}
public sealed record CloudAvailability(DateTime Day, string StartTime, string EndTime);
