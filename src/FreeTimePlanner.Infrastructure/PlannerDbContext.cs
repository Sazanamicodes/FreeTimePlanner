using FreeTimePlanner.Core;
using Microsoft.EntityFrameworkCore;
namespace FreeTimePlanner.Infrastructure;
// Maps onto the supplied schema; omitted columns retain their database defaults.
public sealed class PlannerDbContext(DbContextOptions<PlannerDbContext> options) : DbContext(options)
{
    public DbSet<ScheduleEntry> Schedules => Set<ScheduleEntry>();
    public DbSet<Activity> Activities => Set<Activity>();
    public DbSet<RecommendationDecision> Decisions => Set<RecommendationDecision>();
    public DbSet<AvailabilityRule> AvailabilityRules => Set<AvailabilityRule>();
    public DbSet<DatedAvailability> DateAvailability => Set<DatedAvailability>();
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<DatedAvailability>().ToTable("DateAvailability");
        model.Entity<DatedAvailability>().HasKey(x => new { x.UserId, x.Day });
        var availability = model.Entity<AvailabilityRule>();
        availability.ToTable("AvailabilityRules");
        availability.HasKey(x => x.Id);
        availability.Property(x => x.Id).HasColumnName("RuleId");
        var schedule = model.Entity<ScheduleEntry>();
        schedule.ToTable("Schedules");
        schedule.HasKey(x => x.Id);
        schedule.Property(x => x.Id).HasColumnName("ScheduleId");
        schedule.Property(x => x.Start).HasColumnName("StartAt");
        schedule.Property(x => x.End).HasColumnName("EndAt");
        var activity = model.Entity<Activity>();
        activity.ToTable("Activities");
        activity.HasKey(x => x.Id);
        activity.Property(x => x.Id).HasColumnName("ActivityId");
        activity.Property(x => x.Interest).HasColumnName("InterestLevel");
        var decision = model.Entity<RecommendationDecision>();
        decision.ToTable("Suggestions");
        decision.HasKey(x => x.Id);
        decision.Property(x => x.Id).HasColumnName("SuggestionId");
        decision.Property(x => x.Start).HasColumnName("SuggestedStartAt");
        decision.Property(x => x.End).HasColumnName("SuggestedEndAt");
        decision.Property(x => x.Kind).HasColumnName("Status").HasConversion<string>();
    }
}
