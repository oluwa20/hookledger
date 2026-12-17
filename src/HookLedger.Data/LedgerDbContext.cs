using Microsoft.EntityFrameworkCore;

namespace HookLedger.Data;

public class LedgerDbContext(DbContextOptions<LedgerDbContext> options) : DbContext(options)
{
    public DbSet<ReceivedWebhook> ReceivedWebhooks => Set<ReceivedWebhook>();

    public DbSet<Payment> Payments => Set<Payment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        var webhook = modelBuilder.Entity<ReceivedWebhook>();

        webhook.Property(w => w.Provider).HasConversion<string>().HasMaxLength(32);
        webhook.Property(w => w.ProviderEventId).HasMaxLength(255);
        webhook.Property(w => w.EventType).HasMaxLength(128);
        webhook.Property(w => w.CustomerRef).HasMaxLength(255);
        webhook.Property(w => w.Status).HasConversion<string>().HasMaxLength(16);
        webhook.Property(w => w.PaymentRef).HasMaxLength(255);
        webhook.Property(w => w.LastError).HasMaxLength(1024);

        // The database, not the app, is the final guard against duplicates:
        // two retries racing each other can both pass an existence check, but only one insert wins.
        webhook.HasIndex(w => new { w.Provider, w.ProviderEventId }).IsUnique();

        webhook.HasIndex(w => new { w.CustomerRef, w.OccurredAt });

        // The sweep looks for work by status and due time; parked events are found by their payment.
        webhook.HasIndex(w => new { w.Status, w.NextAttemptAt });
        webhook.HasIndex(w => new { w.Provider, w.PaymentRef, w.Status });

        var payment = modelBuilder.Entity<Payment>();

        payment.Property(p => p.Provider).HasConversion<string>().HasMaxLength(32);
        payment.Property(p => p.PaymentRef).HasMaxLength(255);
        payment.Property(p => p.Status).HasConversion<string>().HasMaxLength(32);
        payment.Property(p => p.Currency).HasMaxLength(8);
        payment.Property(p => p.CustomerRef).HasMaxLength(255);
        payment.Property(p => p.Version).IsConcurrencyToken();
        payment.HasIndex(p => new { p.Provider, p.PaymentRef }).IsUnique();
    }
}
