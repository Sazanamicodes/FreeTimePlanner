using FreeTimePlanner.Core;
using FreeTimePlanner.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace FreeTimePlanner.Tests;
public class PlanningTests
{
    private static readonly DateTime Day = new(2026, 10, 27);
    private static DateTime At(int hour) => Day.AddHours(hour);
    [Fact] public void Elapsed_free_time_disappears_and_current_slot_shrinks()
    {
        var now = Day.AddHours(20).AddMinutes(23).AddSeconds(15);
        var result = PlanningEngine.RemainingFreeTime([
            new(At(18), At(20)), new(At(20), At(21)), new(At(22), At(23))], now);
        Assert.Equal(new[] { new TimeSlot(Day.AddHours(20).AddMinutes(24), At(21)), new TimeSlot(At(22), At(23)) }, result);
    }
    [Fact] public void Free_time_at_end_boundary_is_removed()
        => Assert.Empty(PlanningEngine.RemainingFreeTime([new(At(18), At(20))], At(20)));
    [Fact] public void Past_days_have_no_remaining_free_time_and_future_days_are_unchanged()
    {
        var now = At(20);
        var tomorrow = new TimeSlot(At(9).AddDays(1), At(23).AddDays(1));
        Assert.Equal(tomorrow, Assert.Single(PlanningEngine.RemainingFreeTime([new(At(9).AddDays(-1), At(23).AddDays(-1)), tomorrow], now)));
    }
    [Fact] public void Remaining_free_time_is_recalculated_as_clock_advances()
    {
        TimeSlot[] slots = [new(At(18), At(20))];
        Assert.Equal(60, Assert.Single(PlanningEngine.RemainingFreeTime(slots, At(19))).Minutes);
        Assert.Equal(30, Assert.Single(PlanningEngine.RemainingFreeTime(slots, At(19).AddMinutes(30))).Minutes);
        Assert.Empty(PlanningEngine.RemainingFreeTime(slots, At(20)));
        Assert.Equal(At(18), slots[0].Start);
    }
    [Fact] public void Reminder_window_includes_upcoming_events_but_not_past_events()
    {
        var now = At(18);
        Assert.True(NotificationPolicy.ReminderIsDue(new() { Start = now.AddMinutes(5), End = now.AddHours(1) }, now));
        Assert.True(NotificationPolicy.ReminderIsDue(new() { Start = now, End = now.AddHours(1) }, now));
        Assert.False(NotificationPolicy.ReminderIsDue(new() { Start = now.AddMinutes(-1), End = now.AddHours(1) }, now));
        Assert.False(NotificationPolicy.ReminderIsDue(new() { Start = now.AddMinutes(6), End = now.AddHours(1) }, now));
    }
    [Fact] public void Reminder_identity_changes_when_an_event_is_rescheduled()
    {
        var entry = new ScheduleEntry { Id = "coding", Start = At(18) };
        var first = NotificationPolicy.ReminderKey(entry);
        Assert.Equal(first, NotificationPolicy.ReminderKey(entry));
        entry.Start = At(19);
        Assert.NotEqual(first, NotificationPolicy.ReminderKey(entry));
        Assert.False(NotificationPolicy.SuggestionHours(At(23)));
        Assert.False(NotificationPolicy.SuggestionHours(At(7)));
        Assert.True(NotificationPolicy.SuggestionHours(At(18)));
    }
    [Fact] public void Push_endpoints_only_allow_known_https_push_providers()
    {
        Assert.True(NotificationPolicy.IsAllowedPushEndpoint("https://fcm.googleapis.com/fcm/send/test"));
        Assert.True(NotificationPolicy.IsAllowedPushEndpoint("https://web.push.apple.com/Qtest"));
        Assert.True(NotificationPolicy.IsAllowedPushEndpoint("https://updates.push.services.mozilla.com/wpush/v2/test"));
        Assert.False(NotificationPolicy.IsAllowedPushEndpoint("http://fcm.googleapis.com/test"));
        Assert.False(NotificationPolicy.IsAllowedPushEndpoint("https://fcm.googleapis.com.evil.example/test"));
        Assert.False(NotificationPolicy.IsAllowedPushEndpoint("https://localhost/private"));
        Assert.False(NotificationPolicy.IsAllowedPushEndpoint("https://127.0.0.1/private"));
        Assert.False(NotificationPolicy.IsAllowedPushEndpoint("https://fcm.googleapis.com:8443/test"));
        Assert.False(NotificationPolicy.IsAllowedPushEndpoint("https://user@fcm.googleapis.com/test"));
    }
    [Fact] public void Only_today_is_trimmed_by_the_clock()
    {
        var now = At(20);
        TimeSlot[] yesterday = [new(At(9).AddDays(-1), At(23).AddDays(-1))];
        TimeSlot[] today = [new(At(9), At(23))];
        TimeSlot[] tomorrow = [new(At(9).AddDays(1), At(23).AddDays(1))];
        Assert.Equal(yesterday, PlanningEngine.FreeTimeForDay(yesterday, Day.AddDays(-1), now));
        Assert.Equal(tomorrow, PlanningEngine.FreeTimeForDay(tomorrow, Day.AddDays(1), now));
        Assert.Equal(At(20), Assert.Single(PlanningEngine.FreeTimeForDay(today, Day, now)).Start);
    }
    [Fact] public void Adjacent_events_do_not_conflict() => Assert.False(PlanningEngine.Overlaps(At(9), At(10), At(10), At(11)));
    [Fact] public void Partial_overlap_conflicts() => Assert.True(PlanningEngine.Overlaps(At(9), At(11), At(10), At(12)));
    [Fact] public void Contained_event_conflicts() => Assert.True(PlanningEngine.Overlaps(At(9), At(12), At(10), At(11)));
    [Fact] public void Availability_merges_busy_periods_and_clips_boundaries()
    {
        var slots = PlanningEngine.FindFreeTime(At(9), At(23), [
            new() { Start = At(8), End = At(10) }, new() { Start = At(9), End = At(11) },
            new() { Start = At(10), End = At(10).AddMinutes(30) }, new() { Start = At(20), End = At(23).AddHours(2) }]);
        Assert.Equal(new TimeSlot(At(11), At(20)), Assert.Single(slots));
    }
    [Fact] public void Empty_day_is_entirely_free() => Assert.Equal(new TimeSlot(At(9), At(23)), Assert.Single(PlanningEngine.FindFreeTime(At(9), At(23), [])));
    [Fact] public void Fully_busy_day_has_no_slots() => Assert.Empty(PlanningEngine.FindFreeTime(At(9), At(23), [new() { Start = At(8), End = At(23).AddHours(1) }]));
    [Fact] public void Invalid_window_is_rejected() => Assert.Throws<ArgumentException>(() => PlanningEngine.FindFreeTime(At(10), At(9), []));
    [Fact] public void Recommendations_rank_priority_then_interest_and_fit_exactly()
    {
        var results = PlanningEngine.Recommend([new(At(9), At(10))], [
            new() { Id = "a", DurationMinutes = 30, Priority = 4, Interest = 3 },
            new() { Id = "b", DurationMinutes = 30, Priority = 5, Interest = 1 },
            new() { Id = "c", DurationMinutes = 30, Priority = 4, Interest = 5 }], []);
        Assert.Equal(new[] { "b", "c" }, results.Select(x => x.ActivityId));
        Assert.Equal(At(10), results.Last().End);
        Assert.Equal(results[0].End, results[1].Start);
    }
    [Fact] public void Rejected_activities_and_oversized_activities_are_excluded()
    {
        Assert.Empty(PlanningEngine.Recommend([new(At(9), At(10))], [
            new() { Id = "a", DurationMinutes = 61 }, new() { Id = "b", DurationMinutes = 30 }], ["b"]));
    }
    [Fact] public void Activity_is_not_repeated_across_slots()
    {
        Assert.Single(PlanningEngine.Recommend([new(At(9), At(10)), new(At(11), At(12))], [new() { Id = "a", DurationMinutes = 30 }], []));
    }
}
public class PromptTests
{
    [Fact] public void Popup_only_picks_an_activity_that_fits_free_time_now()
    {
        var now = new DateTime(2026, 11, 19, 18, 0, 20);
        var slot = new TimeSlot(now.Date.AddHours(18), now.Date.AddHours(19));
        Activity[] activities = [new() { Id = "long", DurationMinutes = 60 }, new() { Id = "read", Title = "Read", DurationMinutes = 30 }];
        var prompt = FreeTimePromptPicker.Pick(now, [slot], activities, _ => 0);
        Assert.NotNull(prompt);
        Assert.Equal("read", prompt.ActivityId);
        Assert.Equal(now.Date.AddHours(18).AddMinutes(1), prompt.Start);
        Assert.Null(FreeTimePromptPicker.Pick(now.AddHours(-1), [slot], activities, _ => 0));
        Assert.Null(FreeTimePromptPicker.Pick(slot.End, [slot], activities, _ => 0));
        Assert.Null(FreeTimePromptPicker.Pick(now, [slot], [], _ => 0));
    }
    [Fact] public void Higher_priority_has_more_possible_random_draws()
    {
        var now = new DateTime(2026, 12, 2, 18, 0, 0);
        Activity[] activities = [new() { Id = "low", Priority = 1, DurationMinutes = 30 }, new() { Id = "high", Priority = 4, DurationMinutes = 30 }];
        var results = Enumerable.Range(0, 5).Select(ticket => FreeTimePromptPicker.Pick(now, [new(now, now.AddHours(1))], activities, _ => ticket)!.ActivityId).ToArray();
        Assert.Equal(1, results.Count(x => x == "low"));
        Assert.Equal(4, results.Count(x => x == "high"));
    }
    [Fact] public void Random_picker_can_select_any_fitting_candidate()
    {
        var now = new DateTime(2026, 11, 19, 18, 0, 0);
        var result = FreeTimePromptPicker.Pick(now, [new(now, now.AddHours(1))],
            [new() { Id = "a", DurationMinutes = 30 }, new() { Id = "b", DurationMinutes = 60 }], count => count - 1);
        Assert.Equal("b", result!.ActivityId);
        Assert.Equal(now.AddHours(1), result.End);
    }
}
public class DatabaseTests
{
    private sealed class Factory(DbContextOptions<PlannerDbContext> options) : IDbContextFactory<PlannerDbContext>
    {
        public PlannerDbContext CreateDbContext() => new(options);
    }
    [Fact] public async Task Original_schema_supports_crud_acceptance_rejection_and_conflict_checks()
    {
        var path = Path.Combine(Path.GetTempPath(), $"planner-test-{Guid.NewGuid()}.db");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "template.db"), path);
        try
        {
            var options = new DbContextOptionsBuilder<PlannerDbContext>().UseSqlite($"Data Source={path};Foreign Keys=True;Pooling=False").Options;
            var factory = new Factory(options);
            await using (var db = factory.CreateDbContext())
                await db.Database.ExecuteSqlRawAsync("INSERT INTO Users (UserId, UserName) VALUES ('local-user','Test')");
            var service = new PlannerService(factory);
            var day = new DateTime(2026, 10, 27);
            var work = new ScheduleEntry { Title = "Work", Start = day.AddHours(9), End = day.AddHours(17) };
            await service.SaveScheduleAsync(work);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveScheduleAsync(new() { Title = "Conflict", Start = day.AddHours(10), End = day.AddHours(11) }));
            var activity = new Activity { Title = "Read", DurationMinutes = 30, Priority = 5 };
            await service.SaveActivityAsync(activity);
            activity.Title = "Read a book";
            await service.SaveActivityAsync(activity);
            var snapshot = await service.LoadAsync(day);
            // Adding/editing activities and generating suggestions must never create schedules or decisions.
            Assert.Equal(work.Id, Assert.Single(snapshot.Schedules).Id);
            await using (var db = factory.CreateDbContext()) Assert.Empty(await db.Decisions.ToListAsync());
            var proposal = Assert.Single(snapshot.Recommendations);
            Assert.Equal(day.AddHours(17), proposal.Start);
            Assert.Equal("Read a book", proposal.Title);
            await service.DecideAsync(proposal, true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.DecideAsync(proposal, true));
            snapshot = await service.LoadAsync(day);
            Assert.Equal(2, snapshot.Schedules.Count);
            Assert.Empty(snapshot.Recommendations);
            var other = new Activity { Title = "Piano", DurationMinutes = 30, ActivityType = "Repeatable" };
            await service.SaveActivityAsync(other);
            await service.DecideAsync(Assert.Single((await service.LoadAsync(day)).Recommendations), false);
            Assert.Empty((await service.LoadAsync(day)).Recommendations);
            Assert.Single((await service.LoadAsync(day.AddDays(1))).Recommendations);
            await service.DeleteActivityAsync(activity.Id);
            Assert.Single((await service.LoadAsync(day)).Activities);
            work.End = day.AddHours(16);
            await service.SaveScheduleAsync(work);
            await service.DeleteScheduleAsync(work.Id);
            Assert.Single((await service.LoadAsync(day)).Schedules);
        }
        finally { File.Delete(path); }
    }
    [Fact] public async Task Accepted_event_can_move_to_another_day_without_creating_a_duplicate()
    {
        var path = Path.Combine(Path.GetTempPath(), $"planner-test-{Guid.NewGuid()}.db");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "template.db"), path);
        try
        {
            var options = new DbContextOptionsBuilder<PlannerDbContext>().UseSqlite($"Data Source={path};Foreign Keys=True;Pooling=False").Options;
            var factory = new Factory(options);
            await using (var db = factory.CreateDbContext()) await db.Database.ExecuteSqlRawAsync("INSERT INTO Users (UserId,UserName) VALUES ('local-user','Test')");
            var service = new PlannerService(factory);
            var day = new DateTime(2026, 11, 5);
            await service.SaveActivityAsync(new() { Title = "Read", DurationMinutes = 30 });
            var preview = await service.LoadAsync(day);
            Assert.Empty(preview.Schedules);
            await service.DecideAsync(Assert.Single(preview.Recommendations), true);
            var entry = Assert.Single((await service.LoadAsync(day)).Schedules);
            var originalId = entry.Id;
            entry.Start = day.AddDays(1).AddHours(18);
            entry.End = entry.Start.AddMinutes(45);
            await service.SaveScheduleAsync(entry);
            Assert.Empty((await service.LoadAsync(day)).Schedules);
            var moved = Assert.Single((await service.LoadAsync(day.AddDays(1))).Schedules);
            Assert.Equal(originalId, moved.Id);
            Assert.Equal(entry.Start, moved.Start);
            Assert.Equal(entry.End, moved.End);
            Assert.Equal("Suggestion", moved.Source);
            Assert.NotNull(moved.ActivityId);
            await using var check = factory.CreateDbContext();
            Assert.Single(await check.Schedules.ToListAsync());
            Assert.Single(await check.Decisions.ToListAsync());
        }
        finally { File.Delete(path); }
    }
    [Fact] public async Task Availability_is_persisted_and_limits_recommendations_and_acceptance()
    {
        var path = Path.Combine(Path.GetTempPath(), $"planner-test-{Guid.NewGuid()}.db");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "template.db"), path);
        try
        {
            var options = new DbContextOptionsBuilder<PlannerDbContext>().UseSqlite($"Data Source={path};Foreign Keys=True;Pooling=False").Options;
            var factory = new Factory(options);
            await using (var db = factory.CreateDbContext()) await db.Database.ExecuteSqlRawAsync("INSERT INTO Users (UserId,UserName) VALUES ('local-user','Test')");
            var service = new PlannerService(factory);
            var day = new DateTime(2026, 11, 5); // Thursday, ISO weekday 4.
            await service.SaveActivityAsync(new() { Title = "Read", DurationMinutes = 30 });
            var oldRecommendation = Assert.Single((await service.LoadAsync(day)).Recommendations);
            await service.SaveAvailabilityAsync(new() { DayOfWeek = 4, StartTime = "19:00", EndTime = "21:00" });
            var snapshot = await new PlannerService(factory).LoadAsync(day);
            Assert.Equal(new TimeSlot(day.AddHours(19), day.AddHours(21)), Assert.Single(snapshot.FreeTime));
            Assert.Equal(day.AddHours(19), Assert.Single(snapshot.Recommendations).Start);
            Assert.Empty(snapshot.Schedules);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.DecideAsync(oldRecommendation, true));
            Assert.Equal(day.AddDays(7).AddHours(19), Assert.Single((await service.LoadAsync(day.AddDays(7))).FreeTime).Start);
            Assert.Equal(day.AddDays(1).AddHours(9), Assert.Single((await service.LoadAsync(day.AddDays(1))).FreeTime).Start);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAvailabilityAsync(new() { DayOfWeek = 4, StartTime = "21:00", EndTime = "19:00" }));
            await service.SaveScheduleAsync(new() { Title = "Dinner", Start = day.AddHours(19), End = day.AddHours(20) });
            Assert.Equal(new TimeSlot(day.AddHours(20), day.AddHours(21)), Assert.Single((await service.LoadAsync(day)).FreeTime));
        }
        finally { File.Delete(path); }
    }
    [Fact] public async Task Drag_placement_schedules_duration_and_rejects_invalid_or_duplicate_drops()
    {
        var path = Path.Combine(Path.GetTempPath(), $"planner-test-{Guid.NewGuid()}.db");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "template.db"), path);
        try
        {
            var options = new DbContextOptionsBuilder<PlannerDbContext>().UseSqlite($"Data Source={path};Foreign Keys=True;Pooling=False").Options;
            var factory = new Factory(options);
            await using (var db = factory.CreateDbContext()) await db.Database.ExecuteSqlRawAsync("INSERT INTO Users (UserId,UserName) VALUES ('local-user','Test')");
            var service = new PlannerService(factory);
            var day = new DateTime(2026, 11, 12);
            var activity = new Activity { Title = "Read", DurationMinutes = 45 };
            await service.SaveActivityAsync(activity);
            Assert.Empty((await service.LoadAsync(day)).Schedules);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ScheduleActivityAsync(activity.Id, day.AddHours(22).AddMinutes(30)));
            Assert.Empty((await service.LoadAsync(day)).Schedules);
            await service.SaveScheduleAsync(new() { Title = "Dinner", Start = day.AddHours(18), End = day.AddHours(19) });
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ScheduleActivityAsync(activity.Id, day.AddHours(18)));
            await service.ScheduleActivityAsync(activity.Id, day.AddHours(19));
            var placed = (await service.LoadAsync(day)).Schedules.Single(x => x.ActivityId == activity.Id);
            Assert.Equal(day.AddHours(19), placed.Start);
            Assert.Equal(day.AddHours(19).AddMinutes(45), placed.End);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ScheduleActivityAsync(activity.Id, day.AddHours(20)));
            Assert.Equal(2, (await service.LoadAsync(day)).Schedules.Count);
            await service.DeleteActivityAsync(activity.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ScheduleActivityAsync(activity.Id, day.AddDays(1).AddHours(9)));
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ScheduleActivityAsync("missing", day.AddHours(9)));
        }
        finally { File.Delete(path); }
    }
    [Fact] public async Task Manual_finder_keeps_dismissed_options_available_and_respects_explicit_skip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"planner-test-{Guid.NewGuid()}.db");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "template.db"), path);
        try
        {
            var options = new DbContextOptionsBuilder<PlannerDbContext>().UseSqlite($"Data Source={path};Foreign Keys=True;Pooling=False").Options;
            var factory = new Factory(options);
            await using (var db = factory.CreateDbContext()) await db.Database.ExecuteSqlRawAsync("INSERT INTO Users (UserId,UserName) VALUES ('local-user','Test')");
            var service = new PlannerService(factory);
            var now = new DateTime(2026, 11, 19, 18, 0, 30);
            await service.SaveActivityAsync(new() { Title = "Coding", DurationMinutes = 30 });
            var first = Assert.Single(await service.GetSuggestionOptionsAsync(now.Date, now));
            Assert.Equal(now.Date.AddHours(18).AddMinutes(1), first.Start);
            // Opening or closing the shared dialog never creates a decision.
            var again = Assert.Single(await service.GetSuggestionOptionsAsync(now.Date, now.AddMinutes(1)));
            Assert.Equal(first.ActivityId, again.ActivityId);
            await using (var db = factory.CreateDbContext()) { Assert.Empty(await db.Decisions.ToListAsync()); Assert.Empty(await db.Schedules.ToListAsync()); }
            await service.DecideAsync(again, false);
            Assert.Empty(await service.GetSuggestionOptionsAsync(now.Date, now));
            Assert.Empty(await service.GetSuggestionOptionsAsync(now.Date.AddDays(-1), now));
            Assert.Single(await service.GetSuggestionOptionsAsync(now.Date.AddDays(1), now));
        }
        finally { File.Delete(path); }
    }
    [Fact] public async Task Notification_storage_keeps_receipts_and_device_preferences_separate()
    {
        var path = Path.Combine(Path.GetTempPath(), $"notification-test-{Guid.NewGuid()}.db");
        try
        {
            var options = new DbContextOptionsBuilder<NotificationDbContext>().UseSqlite($"Data Source={path};Foreign Keys=True;Pooling=False").Options;
            await using var db = new NotificationDbContext(options);
            await db.Database.EnsureCreatedAsync();
            db.Devices.Add(new() { Id = "device", Endpoint = "https://web.push.apple.com/test", P256dh = "key", Auth = "secret", Suggestions = false });
            await db.SaveChangesAsync();
            db.Receipts.Add(new() { DeviceId = "device", EventKey = "schedule:1", SentUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
            await using var reopened = new NotificationDbContext(options);
            Assert.False((await reopened.Devices.SingleAsync()).Suggestions);
            Assert.Single(await reopened.Receipts.ToListAsync());
            reopened.Devices.Remove(await reopened.Devices.SingleAsync());
            await reopened.SaveChangesAsync();
            Assert.Empty(await reopened.Receipts.ToListAsync());
        }
        finally { File.Delete(path); }
    }
    [Fact] public async Task Date_availability_edits_do_not_change_other_dates_and_maybe_later_boosts_priority()
    {
        var path = Path.Combine(Path.GetTempPath(), $"planner-test-{Guid.NewGuid()}.db");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "template.db"), path);
        try
        {
            var options = new DbContextOptionsBuilder<PlannerDbContext>().UseSqlite($"Data Source={path};Foreign Keys=True;Pooling=False").Options;
            var factory = new Factory(options);
            await using (var db = factory.CreateDbContext()) await db.Database.ExecuteSqlRawAsync("INSERT INTO Users (UserId,UserName) VALUES ('local-user','Test')");
            var service = new PlannerService(factory);
            var day = new DateTime(2026, 12, 2);
            var yesterday = (await service.LoadAsync(day.AddDays(-1))).Availability.ToArray();
            var tomorrow = (await service.LoadAsync(day.AddDays(1))).Availability.ToArray();
            await service.SaveAvailabilityAsync(day, new() { DayOfWeek = 3, StartTime = "18:00", EndTime = "22:00" });
            Assert.Equal(new TimeSlot(day.AddHours(18), day.AddHours(22)), Assert.Single((await service.LoadAsync(day)).Availability));
            Assert.Equal(yesterday, (await service.LoadAsync(day.AddDays(-1))).Availability);
            Assert.Equal(tomorrow, (await service.LoadAsync(day.AddDays(1))).Availability);
            Assert.Equal(day.AddDays(7).AddHours(9), Assert.Single((await service.LoadAsync(day.AddDays(7))).Availability).Start);
            await service.SaveAvailabilityAsync(day.AddDays(1), new() { DayOfWeek = 4, StartTime = "10:00", EndTime = "12:00" });
            Assert.Equal(day.AddHours(18), Assert.Single((await service.LoadAsync(day)).Availability).Start);
            var activity = new Activity { Title = "Coding", DurationMinutes = 30, Priority = 3 };
            await service.SaveActivityAsync(activity);
            await service.BoostPrioritiesAsync([activity.Id, activity.Id]);
            Assert.Equal(4, Assert.Single((await service.LoadAsync(day)).Activities).Priority);
            await service.BoostPrioritiesAsync([activity.Id]);
            await service.BoostPrioritiesAsync([activity.Id]);
            Assert.Equal(5, Assert.Single((await service.LoadAsync(day)).Activities).Priority);
            await using var check = factory.CreateDbContext();
            Assert.Empty(await check.Decisions.ToListAsync());
            Assert.Empty(await check.Schedules.ToListAsync());
        }
        finally { File.Delete(path); }
    }
    [Fact] public async Task Stale_recommendation_cannot_overwrite_new_schedule()
    {
        var path = Path.Combine(Path.GetTempPath(), $"planner-test-{Guid.NewGuid()}.db");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "template.db"), path);
        try
        {
            var options = new DbContextOptionsBuilder<PlannerDbContext>().UseSqlite($"Data Source={path};Foreign Keys=True;Pooling=False").Options;
            var factory = new Factory(options);
            await using (var db = factory.CreateDbContext()) await db.Database.ExecuteSqlRawAsync("INSERT INTO Users (UserId,UserName) VALUES ('local-user','Test')");
            var service = new PlannerService(factory);
            var day = new DateTime(2026,10,27);
            await service.SaveActivityAsync(new() { Title = "Read", DurationMinutes = 30 });
            var recommendation = Assert.Single((await service.LoadAsync(day)).Recommendations);
            await service.SaveScheduleAsync(new() { Title = "New meeting", Start = recommendation.Start, End = recommendation.End });
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.DecideAsync(recommendation, true));
            Assert.Single((await service.LoadAsync(day)).Schedules);
        }
        finally { File.Delete(path); }
    }
}
