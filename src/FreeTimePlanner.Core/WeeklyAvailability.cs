using System.ComponentModel.DataAnnotations;
namespace FreeTimePlanner.Core;

public sealed class WeeklyAvailability : IValidatableObject
{
    [Required(ErrorMessage = "Choose a weekday start time.")]
    public TimeOnly? WeekdayStart { get; set; } = new(18, 0);
    [Required(ErrorMessage = "Choose a weekday end time.")]
    public TimeOnly? WeekdayEnd { get; set; } = new(23, 0);
    [Required(ErrorMessage = "Choose a weekend start time.")]
    public TimeOnly? WeekendStart { get; set; } = new(9, 0);
    [Required(ErrorMessage = "Choose a weekend end time.")]
    public TimeOnly? WeekendEnd { get; set; } = new(23, 0);

    public TimeSlot WindowForDate(DateTime date)
    {
        Validator.ValidateObject(this, new ValidationContext(this), true);
        var weekend = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        return new(date.Date.Add((weekend ? WeekendStart : WeekdayStart)!.Value.ToTimeSpan()),
            date.Date.Add((weekend ? WeekendEnd : WeekdayEnd)!.Value.ToTimeSpan()));
    }
    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (WeekdayStart.HasValue && WeekdayEnd.HasValue && WeekdayEnd <= WeekdayStart)
            yield return new("Weekday end time must be after its start time.", [nameof(WeekdayEnd)]);
        if (WeekendStart.HasValue && WeekendEnd.HasValue && WeekendEnd <= WeekendStart)
            yield return new("Weekend end time must be after its start time.", [nameof(WeekendEnd)]);
    }
}
