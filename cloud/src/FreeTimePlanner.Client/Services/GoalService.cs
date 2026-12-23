using System.ComponentModel.DataAnnotations;
using FreeTimePlanner.Core;
namespace FreeTimePlanner.Client.Services;

public sealed record GoalDocument(PlannerGoal Goal, IReadOnlyList<string> ActivityIds);
public sealed record GoalOverview(PlannerGoal Goal, IReadOnlyList<string> ActivityIds, double PlannedHours = 0);
public sealed class GoalService(ICloudRecords store)
{
    public async Task<IReadOnlyList<GoalOverview>> LoadAsync(DateTime? weekDate = null)
    {
        var goals = await store.LoadAsync<GoalDocument>("goal");
        var entries = await store.LoadAsync<ScheduleEntry>("schedule");
        return goals.OrderBy(x => x.Goal.Term).ThenBy(x => x.Goal.TargetDate).ThenBy(x => x.Goal.Title)
            .Select(g => new GoalOverview(g.Goal, g.ActivityIds, WeeklyGoalPolicy.PlannedHours(entries, g.ActivityIds, weekDate ?? DateTime.Today))).ToList();
    }
    public async Task<IReadOnlyDictionary<string, int>> GetActivityMultipliersAsync(DateTime day)
    {
        var result = new Dictionary<string, int>();
        foreach (var item in await LoadAsync(day))
        {
            if (item.Goal.Term != GoalTerm.ShortTerm || item.Goal.WeeklyHours is not { } target) continue;
            var multiplier = WeeklyGoalPolicy.Multiplier(target, item.PlannedHours);
            foreach (var id in item.ActivityIds) result[id] = Math.Max(result.GetValueOrDefault(id, 1), multiplier);
        }
        return result;
    }
    public async Task SaveAsync(PlannerGoal goal, IEnumerable<string> activityIds)
    {
        using var session = store.BeginOperation();
        Validator.ValidateObject(goal, new ValidationContext(goal), true);
        if (string.IsNullOrWhiteSpace(goal.Title) || !Enum.IsDefined(goal.Term)) throw new InvalidOperationException("Enter a goal title and choose a valid term.");
        if (goal.Term == GoalTerm.ShortTerm && goal.WeeklyHours is null) throw new InvalidOperationException("Choose a weekly hours target for this short-term goal.");
        var ids = activityIds.Distinct().ToArray();
        var activities = await store.LoadAsync<Activity>("activity");
        if (ids.Any(id => !activities.Any(a => a.Id == id))) throw new InvalidOperationException("A linked activity no longer exists. Reload and try again.");
        if (string.IsNullOrEmpty(goal.Id)) goal.Id = Guid.NewGuid().ToString();
        goal.Title = goal.Title.Trim();
        goal.WeeklyHours = goal.Term == GoalTerm.ShortTerm ? goal.WeeklyHours : null;
        goal.TargetDate = goal.TargetDate?.Date;
        // Goal and links are one cloud record, so saving them is atomic.
        await store.SaveAsync("goal", goal.Id, new GoalDocument(goal, ids));
    }
    public Task DeleteAsync(string id) => store.DeleteAsync("goal", id);
}
