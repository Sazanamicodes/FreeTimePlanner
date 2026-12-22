using System.ComponentModel.DataAnnotations;
using FreeTimePlanner.Client.Services;
using FreeTimePlanner.Core;
using Xunit;
namespace FreeTimePlanner.Cloud.Tests;

public sealed class WeeklyAvailabilityTests
{
    private readonly MemoryRecords store = new();
    private PlannerService Planner => new(store, new(store));
    private static readonly DateTime Tuesday = new(2030, 5, 14);
    private static readonly DateTime Saturday = new(2030, 5, 18);
    private static WeeklyAvailability CustomWeekly() => new()
    {
        WeekdayStart = new(19, 0), WeekdayEnd = new(22, 0), WeekendStart = new(10, 0), WeekendEnd = new(20, 0)
    };
    private static AvailabilityRule Daily(string start, string end) => new() { DayOfWeek = 2, StartTime = start, EndTime = end };

    [Fact] public async Task NewDefaultsDistinguishWeekdaysAndWeekends()
    {
        for (var offset = -1; offset <= 3; offset++)
        {
            var day = Tuesday.AddDays(offset);
            var snapshot = await Planner.LoadAsync(day);
            Assert.Equal(day.AddHours(18), Assert.Single(snapshot.Availability).Start);
            Assert.Equal(day.AddHours(23), snapshot.Availability[0].End);
            Assert.False(snapshot.HasDailyAvailabilityOverride);
        }
        foreach (var day in new[] { Saturday, Saturday.AddDays(1) })
            Assert.Equal(day.AddHours(9), Assert.Single((await Planner.LoadAsync(day)).Availability).Start);
    }
    [Fact] public async Task WeeklyChangesAreAtomicAndPersistAcrossServiceInstances()
    {
        await Planner.SaveWeeklyAvailabilityAsync(CustomWeekly());
        Assert.Equal(2, store.LastBatch.Length);
        Assert.All(store.LastBatch, r => Assert.Equal("availability", r.Kind));
        Assert.Equal(Tuesday.AddHours(19), Assert.Single((await Planner.LoadAsync(Tuesday)).Availability).Start);
        Assert.Equal(Saturday.AddHours(10), Assert.Single((await Planner.LoadAsync(Saturday)).Availability).Start);
        Assert.Equal(Saturday.AddDays(1).AddHours(20), Assert.Single((await Planner.LoadAsync(Saturday.AddDays(1))).Availability).End);
    }
    [Fact] public async Task DailyOverrideTakesPriorityAndSurvivesWeeklyChanges()
    {
        await Planner.SaveAvailabilityAsync(Tuesday, Daily("12:00", "16:00"));
        await Planner.SaveWeeklyAvailabilityAsync(CustomWeekly());
        var daily = await Planner.LoadAsync(Tuesday);
        Assert.True(daily.HasDailyAvailabilityOverride);
        Assert.Equal(Tuesday.AddHours(12), Assert.Single(daily.Availability).Start);
        Assert.Equal(Tuesday.AddHours(16), daily.Availability[0].End);
        var tomorrow = await Planner.LoadAsync(Tuesday.AddDays(1));
        Assert.False(tomorrow.HasDailyAvailabilityOverride);
        Assert.Equal(Tuesday.AddDays(1).AddHours(19), Assert.Single(tomorrow.Availability).Start);
        Assert.Equal(new TimeOnly(19, 0), daily.WeeklyAvailability.WeekdayStart);
    }
    [Fact] public async Task ResetRemovesOnlySelectedDateOverride()
    {
        await Planner.SaveWeeklyAvailabilityAsync(CustomWeekly());
        await Planner.SaveAvailabilityAsync(Tuesday, Daily("12:00", "16:00"));
        await Planner.SaveAvailabilityAsync(Tuesday.AddDays(1), Daily("17:00", "20:00"));
        await Planner.ResetDailyAvailabilityAsync(Tuesday);
        Assert.False((await Planner.LoadAsync(Tuesday)).HasDailyAvailabilityOverride);
        Assert.Equal(Tuesday.AddHours(19), Assert.Single((await Planner.LoadAsync(Tuesday)).Availability).Start);
        Assert.True((await Planner.LoadAsync(Tuesday.AddDays(1))).HasDailyAvailabilityOverride);
        Assert.Equal(Tuesday.AddDays(1).AddHours(17), Assert.Single((await Planner.LoadAsync(Tuesday.AddDays(1))).Availability).Start);
    }
    [Fact] public async Task OldDateOnlyRecordsRemainCompatible()
    {
        await store.SaveAsync("availability", Tuesday.ToString("yyyy-MM-dd"), new { Day = Tuesday, StartTime = "11:00", EndTime = "15:00" });
        await Planner.SaveWeeklyAvailabilityAsync(CustomWeekly());
        var snapshot = await Planner.LoadAsync(Tuesday);
        Assert.True(snapshot.HasDailyAvailabilityOverride);
        Assert.Equal(Tuesday.AddHours(11), Assert.Single(snapshot.Availability).Start);
    }
    [Fact] public async Task SuggestionsAndAcceptanceUseTheEffectiveRange()
    {
        var activity = new Activity { Title = "Code", ActivityType = "Repeatable", DurationMinutes = 30 };
        await Planner.SaveActivityAsync(activity);
        await Planner.SaveWeeklyAvailabilityAsync(CustomWeekly());
        var suggestions = await Planner.GetSuggestionOptionsAsync(Tuesday, Tuesday.AddHours(8));
        Assert.Equal(Tuesday.AddHours(19), Assert.Single(suggestions).Start);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Planner.ScheduleActivityAsync(activity.Id, Tuesday.AddHours(18)));
        await Planner.SaveAvailabilityAsync(Tuesday, Daily("21:00", "22:00"));
        Assert.Equal(Tuesday.AddHours(21), Assert.Single(await Planner.GetSuggestionOptionsAsync(Tuesday, Tuesday.AddHours(8))).Start);
        await Planner.ScheduleActivityAsync(activity.Id, Tuesday.AddHours(21));
        Assert.Single((await Planner.LoadAsync(Tuesday)).Schedules);
    }
    [Fact] public async Task InvalidDefaultsDoNotPartiallyUpdateStoredHours()
    {
        await Planner.SaveWeeklyAvailabilityAsync(CustomWeekly());
        var invalid = CustomWeekly(); invalid.WeekendEnd = invalid.WeekendStart;
        await Assert.ThrowsAsync<ValidationException>(() => Planner.SaveWeeklyAvailabilityAsync(invalid));
        Assert.Equal(Saturday.AddHours(20), Assert.Single((await Planner.LoadAsync(Saturday)).Availability).End);
        invalid = CustomWeekly(); invalid.WeekdayStart = null;
        await Assert.ThrowsAsync<ValidationException>(() => Planner.SaveWeeklyAvailabilityAsync(invalid));
        Assert.Equal(Tuesday.AddHours(19), Assert.Single((await Planner.LoadAsync(Tuesday)).Availability).Start);
    }
    [Fact] public async Task ChangingDefaultsKeepsScheduledEvents()
    {
        await Planner.SaveScheduleAsync(new() { Title = "Appointment", Start = Tuesday.AddHours(10), End = Tuesday.AddHours(11) });
        await Planner.SaveWeeklyAvailabilityAsync(CustomWeekly());
        Assert.Equal("Appointment", Assert.Single((await Planner.LoadAsync(Tuesday)).Schedules).Title);
    }
    [Fact] public async Task AutomaticPromptUsesWeeklyDefaultsAndDateOverride()
    {
        await Planner.SaveActivityAsync(new() { Title = "Code", DurationMinutes = 30 });
        await Planner.SaveWeeklyAvailabilityAsync(CustomWeekly());
        Assert.Null(await Planner.GetFreeTimePromptAsync(Tuesday.AddHours(18)));
        Assert.NotNull(await Planner.GetFreeTimePromptAsync(Tuesday.AddHours(19)));
        await Planner.SaveAvailabilityAsync(Tuesday, Daily("21:00", "22:00"));
        Assert.Null(await Planner.GetFreeTimePromptAsync(Tuesday.AddHours(19)));
        Assert.NotNull(await Planner.GetFreeTimePromptAsync(Tuesday.AddHours(21)));
    }
}
