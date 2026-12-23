using System.Text.Json;
using FreeTimePlanner.Client.Services;
using FreeTimePlanner.Core;
using Xunit;
namespace FreeTimePlanner.Cloud.Tests;

public sealed class CloudPlannerTests
{
    private readonly MemoryRecords store = new();
    private PlannerService Planner => new(store, new(store));
    private static readonly DateTime Day = new(2030, 5, 14);
    private static Activity Reading(string type = "Repeatable") => new() { Title = "Read", ActivityType = type };
    [Fact] public async Task AddingActivityDoesNotScheduleIt()
    {
        await Planner.SaveActivityAsync(Reading());
        var snapshot = await Planner.LoadAsync(Day);
        Assert.Single(snapshot.Activities); Assert.Empty(snapshot.Schedules);
    }
    [Fact] public async Task AvailabilityIsIndependentForEachDate()
    {
        await Planner.SaveAvailabilityAsync(Day, new() { DayOfWeek = 2, StartTime = "18:00", EndTime = "22:00" });
        Assert.Equal(Day.AddHours(18), (await Planner.LoadAsync(Day)).Availability[0].Start);
        Assert.Equal(Day.AddDays(1).AddHours(18), (await Planner.LoadAsync(Day.AddDays(1))).Availability[0].Start);
        Assert.Equal(Day.AddDays(-1).AddHours(18), (await Planner.LoadAsync(Day.AddDays(-1))).Availability[0].Start);
    }
    [Fact] public async Task ScheduleConflictsAreRejectedAndTouchingEventsAllowed()
    {
        await Planner.SaveScheduleAsync(new() { Title = "First", Start = Day.AddHours(10), End = Day.AddHours(11) });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Planner.SaveScheduleAsync(new() { Title = "Conflict", Start = Day.AddHours(10.5), End = Day.AddHours(12) }));
        await Planner.SaveScheduleAsync(new() { Title = "Second", Start = Day.AddHours(11), End = Day.AddHours(12) });
        Assert.Equal(2, (await Planner.LoadAsync(Day)).Schedules.Count);
    }
    [Fact] public async Task CalendarEventCanMoveToAnotherDate()
    {
        var entry = new ScheduleEntry { Title = "Work", Start = Day.AddHours(10), End = Day.AddHours(11) };
        await Planner.SaveScheduleAsync(entry);
        entry.Start = Day.AddDays(1).AddHours(18); entry.End = entry.Start.AddHours(1);
        await Planner.SaveScheduleAsync(entry);
        Assert.Empty((await Planner.LoadAsync(Day)).Schedules);
        Assert.Equal(entry.Start, Assert.Single((await Planner.LoadAsync(Day.AddDays(1))).Schedules).Start);
    }
    [Fact] public async Task AcceptSavesScheduleAndDecisionInOneBatch()
    {
        var activity = Reading(); await Planner.SaveActivityAsync(activity);
        await Planner.DecideAsync(new(activity.Id, activity.Title, Day.AddHours(18), Day.AddHours(18.5), 3, 3), true);
        Assert.Equal(new[] { "schedule", "decision" }, store.LastBatch.Select(r => r.Kind));
        Assert.Single((await Planner.LoadAsync(Day)).Schedules);
        Assert.Empty((await Planner.LoadAsync(Day)).EligibleActivities);
        Assert.Single((await Planner.LoadAsync(Day.AddDays(1))).EligibleActivities);
    }
    [Fact] public async Task SkipDoesNotScheduleAndOnlyExcludesSelectedDay()
    {
        var activity = Reading(); await Planner.SaveActivityAsync(activity);
        await Planner.DecideAsync(new(activity.Id, activity.Title, Day.AddHours(18), Day.AddHours(18.5), 3, 3), false);
        Assert.Empty((await Planner.LoadAsync(Day)).Schedules);
        Assert.Empty((await Planner.LoadAsync(Day)).EligibleActivities);
        Assert.Single((await Planner.LoadAsync(Day.AddDays(1))).EligibleActivities);
    }
    [Fact] public async Task OneTimeAcceptanceExcludesFutureSuggestionsButAllowsExplicitPlacement()
    {
        var activity = Reading("OneTime"); await Planner.SaveActivityAsync(activity);
        await Planner.ScheduleActivityAsync(activity.Id, Day.AddHours(18));
        Assert.Empty((await Planner.LoadAsync(Day.AddDays(1))).EligibleActivities);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Planner.DecideAsync(new(activity.Id, activity.Title,
            Day.AddDays(1).AddHours(18), Day.AddDays(1).AddHours(18.5), 3, 3), true));
        await Planner.ScheduleActivityAsync(activity.Id, Day.AddDays(1).AddHours(18));
        Assert.Single((await Planner.LoadAsync(Day.AddDays(1))).Schedules);
    }
    [Fact] public async Task MaybeLaterIncreasesPriorityOnceAndCapsAtFive()
    {
        var activity = Reading(); activity.Priority = 4; await Planner.SaveActivityAsync(activity);
        await Planner.BoostPrioritiesAsync([activity.Id, activity.Id]);
        Assert.Equal(5, Assert.Single((await Planner.LoadAsync(Day)).Activities).Priority);
        await Planner.BoostPrioritiesAsync([activity.Id]);
        Assert.Equal(5, Assert.Single((await Planner.LoadAsync(Day)).Activities).Priority);
    }
    [Fact] public async Task GoalLinksAndWeeklyTargetAffectWeight()
    {
        var activity = Reading(); await Planner.SaveActivityAsync(activity);
        var goals = new GoalService(store);
        var goal = new PlannerGoal { Title = "Read more", Term = GoalTerm.ShortTerm, WeeklyHours = 3 };
        await goals.SaveAsync(goal, [activity.Id]);
        Assert.Equal(4, (await goals.GetActivityMultipliersAsync(Day))[activity.Id]);
        await Planner.SaveScheduleAsync(new() { Title = "Read", ActivityId = activity.Id, Start = Day.AddHours(18), End = Day.AddHours(20) });
        Assert.Equal(2, (await goals.GetActivityMultipliersAsync(Day))[activity.Id]);
        await goals.DeleteAsync(goal.Id);
        Assert.Single((await Planner.LoadAsync(Day)).Activities);
    }
    [Fact] public async Task ManualSuggestionsNeverUsePassedTime()
    {
        await Planner.SaveActivityAsync(Reading());
        var now = Day.AddHours(20).AddSeconds(12);
        Assert.All(await Planner.GetSuggestionOptionsAsync(Day, now), r => Assert.True(r.Start >= now));
        Assert.Empty(await Planner.GetSuggestionOptionsAsync(Day.AddDays(-1), now));
        Assert.Equal(Day.AddDays(1).AddHours(18), (await Planner.LoadAsync(Day.AddDays(1))).FreeTime[0].Start);
    }
    [Fact] public async Task StaleSuggestionCannotFitChangedAvailability()
    {
        var activity = Reading(); await Planner.SaveActivityAsync(activity);
        await Planner.SaveAvailabilityAsync(Day, new() { DayOfWeek = 2, StartTime = "20:00", EndTime = "21:00" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Planner.ScheduleActivityAsync(activity.Id, Day.AddHours(18)));
        Assert.Empty((await Planner.LoadAsync(Day)).Schedules);
    }
    [Fact] public async Task ArchivedActivityRemainsLinkedButIsNotSuggested()
    {
        var activity = Reading(); await Planner.SaveActivityAsync(activity);
        var goals = new GoalService(store);
        await goals.SaveAsync(new() { Title = "A goal", Term = GoalTerm.LongTerm }, [activity.Id]);
        await Planner.DeleteActivityAsync(activity.Id);
        Assert.Empty((await Planner.LoadAsync(Day)).Activities);
        Assert.Equal(activity.Id, Assert.Single(await goals.LoadAsync(Day)).ActivityIds[0]);
    }
}

public sealed class MemoryRecords : ICloudRecords
{
    private readonly Dictionary<(string, string), string> records = [];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public CloudRecord[] LastBatch { get; private set; } = [];
    public Task<IReadOnlyList<T>> LoadAsync<T>(string kind) => Task.FromResult<IReadOnlyList<T>>(
        records.Where(r => r.Key.Item1 == kind).Select(r => JsonSerializer.Deserialize<T>(r.Value, Json)!).ToList());
    public Task SaveAsync<T>(string kind, string id, T value) { records[(kind, id)] = JsonSerializer.Serialize(value, Json); return Task.CompletedTask; }
    public Task SaveBatchAsync(IEnumerable<CloudRecord> rows)
    {
        LastBatch = rows.ToArray();
        foreach (var row in LastBatch) records[(row.Kind, row.Id)] = JsonSerializer.Serialize(row.Payload, row.Payload.GetType(), Json);
        return Task.CompletedTask;
    }
    public Task DeleteAsync(string kind, string id) { records.Remove((kind, id)); return Task.CompletedTask; }
}

