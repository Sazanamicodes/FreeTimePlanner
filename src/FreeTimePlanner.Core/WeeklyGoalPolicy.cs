namespace FreeTimePlanner.Core;
public static class WeeklyGoalPolicy
{
    public static DateTime WeekStart(DateTime day) => day.Date.AddDays(-((int)day.DayOfWeek + 6) % 7);
    public static double PlannedHours(IEnumerable<ScheduleEntry> entries, IEnumerable<string> activityIds, DateTime day)
    {
        var ids = activityIds.ToHashSet();
        var start = WeekStart(day); var end = start.AddDays(7);
        return entries.Where(e => e.ActivityId is not null && ids.Contains(e.ActivityId) && e.End > e.Start && e.Start < end && e.End > start)
            .Sum(e => ((e.End < end ? e.End : end) - (e.Start > start ? e.Start : start)).TotalHours);
    }
    public static int Multiplier(double targetHours, double plannedHours)
        => 1 + (int)Math.Min(4, Math.Ceiling(Math.Max(0, targetHours - plannedHours)));
}
