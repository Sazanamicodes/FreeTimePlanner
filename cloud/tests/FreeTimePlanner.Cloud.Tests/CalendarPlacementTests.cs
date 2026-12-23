using FreeTimePlanner.Client.Services;
using FreeTimePlanner.Core;
using Xunit;
namespace FreeTimePlanner.Cloud.Tests;

public sealed class CalendarPlacementTests
{
    private readonly MemoryRecords store = new();
    private PlannerService Planner => new(store, new(store));
    private static readonly DateTime Day = new(2030, 5, 14);
    private async Task<Activity> Activity(string title, string type = "OneTime")
    {
        var activity = new Activity { Title = title, ActivityType = type, DurationMinutes = 30 };
        await Planner.SaveActivityAsync(activity);
        return activity;
    }
    [Fact] public async Task DifferentActivitiesCanFillTheSameFreeTimeWindow()
    {
        var gym = await Activity("Gym"); var read = await Activity("Read"); var study = await Activity("Study", "Repeatable");
        await Planner.ScheduleActivityAsync(gym.Id, Day.AddHours(18));
        await Planner.ScheduleActivityAsync(read.Id, Day.AddHours(18.5));
        await Planner.ScheduleActivityAsync(study.Id, Day.AddHours(19));
        Assert.Equal(new[] { "Gym", "Read", "Study" }, (await Planner.LoadAsync(Day)).Schedules.Select(s => s.Title));
    }
    [Fact] public async Task RepeatableActivityCanBeManuallyPlacedTwiceInOneDay()
    {
        var study = await Activity("Study", "Repeatable");
        await Planner.ScheduleActivityAsync(study.Id, Day.AddHours(18));
        await Planner.ScheduleActivityAsync(study.Id, Day.AddHours(19));
        Assert.Equal(2, (await Planner.LoadAsync(Day)).Schedules.Count);
        Assert.Empty((await Planner.LoadAsync(Day)).EligibleActivities);
    }
    [Fact] public async Task SkippingASuggestionDoesNotBlockExplicitPlacement()
    {
        var read = await Activity("Read");
        await Planner.DecideAsync(new(read.Id, read.Title, Day.AddHours(18), Day.AddHours(18.5), 3, 3), false);
        Assert.Empty((await Planner.LoadAsync(Day)).EligibleActivities);
        await Planner.ScheduleActivityAsync(read.Id, Day.AddHours(19));
        Assert.Equal(Day.AddHours(19), Assert.Single((await Planner.LoadAsync(Day)).Schedules).Start);
    }
    [Fact] public async Task DeletingAnEntryAllowsManualPlacementAndSuggestionsAgain()
    {
        var gym = await Activity("Gym");
        await Planner.ScheduleActivityAsync(gym.Id, Day.AddHours(18));
        var entry = Assert.Single((await Planner.LoadAsync(Day)).Schedules);
        await Planner.DeleteScheduleAsync(entry.Id);
        Assert.Single((await Planner.LoadAsync(Day)).EligibleActivities);
        await Planner.ScheduleActivityAsync(gym.Id, Day.AddHours(20));
        Assert.Equal(Day.AddHours(20), Assert.Single((await Planner.LoadAsync(Day)).Schedules).Start);
    }
    [Fact] public async Task OldAcceptedHistoryWithoutACalendarEntryDoesNotBlockAnActivity()
    {
        var read = await Activity("Read");
        await store.SaveAsync("decision", "old", new RecommendationDecision { Id = "old", ActivityId = read.Id,
            Start = Day.AddDays(-1).AddHours(18), End = Day.AddDays(-1).AddHours(18.5), Kind = DecisionKind.Accepted });
        Assert.Single((await Planner.LoadAsync(Day)).EligibleActivities);
        await Planner.ScheduleActivityAsync(read.Id, Day.AddHours(18));
        Assert.Single((await Planner.LoadAsync(Day)).Schedules);
    }
    [Fact] public async Task RepeatedManualPlacementStillRejectsAnOverlapWithoutPartialWrites()
    {
        var study = await Activity("Study", "Repeatable");
        await Planner.ScheduleActivityAsync(study.Id, Day.AddHours(18));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Planner.ScheduleActivityAsync(study.Id, Day.AddHours(18.25)));
        Assert.Single((await Planner.LoadAsync(Day)).Schedules);
        Assert.Single(await store.LoadAsync<RecommendationDecision>("decision"));
    }
    [Fact] public async Task AcceptingTheSameStaleSuggestionTwiceIsStillRejected()
    {
        var read = await Activity("Read", "Repeatable");
        var suggestion = new Recommendation(read.Id, read.Title, Day.AddHours(18), Day.AddHours(18.5), 3, 3);
        await Planner.DecideAsync(suggestion, true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Planner.DecideAsync(suggestion, true));
        Assert.Single((await Planner.LoadAsync(Day)).Schedules);
    }
    [Fact] public async Task MovingAnEntryUsesItsCurrentDateForSuggestionEligibility()
    {
        var study = await Activity("Study", "Repeatable");
        await Planner.ScheduleActivityAsync(study.Id, Day.AddHours(18));
        var entry = Assert.Single((await Planner.LoadAsync(Day)).Schedules);
        entry.Start = Day.AddDays(1).AddHours(18); entry.End = entry.Start.AddMinutes(30);
        await Planner.SaveScheduleAsync(entry);
        Assert.Single((await Planner.LoadAsync(Day)).EligibleActivities);
        Assert.Empty((await Planner.LoadAsync(Day.AddDays(1))).EligibleActivities);
    }
}
