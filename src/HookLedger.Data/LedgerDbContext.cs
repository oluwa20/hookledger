using Microsoft.EntityFrameworkCore;

namespace HookLedger.Data;

public class LedgerDbContext(DbContextOptions<LedgerDbContext> options) : DbContext(options)
{
    public DbSet<ReceivedWebhook> ReceivedWebhooks => Set<ReceivedWebhook>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        var webhook = modelBuilder.Entity<ReceivedWebhook>();

        webhook.Property(w => w.Provider).HasConversion<string>().HasMaxLength(32);
        webhook.Property(w => w.ProviderEventId).HasMaxLength(255);
        webhook.Property(w => w.EventType).HasMaxLength(128);
        webhook.Property(w => w.CustomerRef).HasMaxLength(255);

        // The database, not the app, is the final guard against duplicates:
        // two retries racing each other can both pass an existence check, but only one insert wins.
        webhook.HasIndex(w => new { w.Provider, w.ProviderEventId }).IsUnique();

        webhook.HasIndex(w => new { w.CustomerRef, w.OccurredAt });
    }
}
