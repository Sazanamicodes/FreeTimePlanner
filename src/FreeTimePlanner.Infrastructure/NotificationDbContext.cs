using Microsoft.EntityFrameworkCore;
namespace FreeTimePlanner.Infrastructure;

// Separate notification database; the supplied planner schema remains unchanged.
public sealed class NotificationDbContext(DbContextOptions<NotificationDbContext> options) : DbContext(options)
{
    public DbSet<NotificationDevice> Devices => Set<NotificationDevice>();
    public DbSet<NotificationReceipt> Receipts => Set<NotificationReceipt>();
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<NotificationDevice>().HasIndex(x => x.Endpoint).IsUnique();
        model.Entity<NotificationReceipt>().HasKey(x => new { x.DeviceId, x.EventKey });
        model.Entity<NotificationReceipt>().HasOne<NotificationDevice>().WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }
}
public sealed class NotificationDevice
{
    public string Id { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public string P256dh { get; set; } = "";
    public string Auth { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool Reminders { get; set; } = true;
    public bool Suggestions { get; set; } = true;
    public DateTime NextSuggestionUtc { get; set; }
}
public sealed class NotificationReceipt
{
    public string DeviceId { get; set; } = "";
    public string EventKey { get; set; } = "";
    public DateTime SentUtc { get; set; }
}
