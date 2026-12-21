using System.ComponentModel.DataAnnotations;
namespace FreeTimePlanner.Core;
public enum GoalTerm { ShortTerm, LongTerm }
public sealed class PlannerGoal
{
    public string Id { get; set; } = "";
    [Required, StringLength(120)] public string Title { get; set; } = "";
    [StringLength(1000)] public string Description { get; set; } = "";
    public GoalTerm Term { get; set; }
    public DateTime? TargetDate { get; set; }
    [Range(0.5, 168)] public double? WeeklyHours { get; set; }
    [Range(0, 100)] public int Progress { get; set; }
}
