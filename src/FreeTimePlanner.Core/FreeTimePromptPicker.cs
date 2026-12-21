namespace FreeTimePlanner.Core;

// Placeholder policy for the popup; independent of the ranked recommendation engine.
public static class FreeTimePromptPicker
{
    private static int Weight(Activity activity) => Math.Clamp(activity.Priority, 1, 5) + Math.Clamp(activity.Interest, 1, 5);

    public static Recommendation? Pick(DateTime now, IEnumerable<TimeSlot> slots, IEnumerable<Activity> activities, Func<int, int> chooseIndex, IReadOnlyDictionary<string, int>? goalMultipliers = null)
    {
        // Start at the next whole minute, never in the past.
        var start = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerMinute, now.Kind);
        if (start < now) start = start.AddMinutes(1);
        var slot = slots.FirstOrDefault(s => s.Start <= now && now < s.End);
        if (slot is null) return null;
        var candidates = activities.Where(a => a.IsActive && a.DurationMinutes > 0 && a.DurationMinutes <= (slot.End - start).TotalMinutes).ToList();
        if (candidates.Count == 0) return null;
        // Priority and interest have equal influence; boosting priority still increases the chance.
        int EffectiveWeight(Activity a) => Weight(a) * Math.Clamp(goalMultipliers?.GetValueOrDefault(a.Id, 1) ?? 1, 1, 5);
        var ticket = chooseIndex(candidates.Sum(EffectiveWeight));
        foreach (var activity in candidates)
        {
            ticket -= EffectiveWeight(activity);
            if (ticket < 0) return new(activity.Id, activity.Title, start, start.AddMinutes(activity.DurationMinutes), activity.Priority, activity.Interest);
        }
        throw new ArgumentOutOfRangeException(nameof(chooseIndex));
    }
}
