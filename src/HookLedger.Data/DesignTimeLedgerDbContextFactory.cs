using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace HookLedger.Data;

/// <summary>Used only by "dotnet ef" to build migrations. It never connects to a database.</summary>
public sealed class DesignTimeLedgerDbContextFactory : IDesignTimeDbContextFactory<LedgerDbContext>
{
    public LedgerDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<LedgerDbContext>()
            .UseNpgsql("Host=localhost;Database=hookledger;Username=postgres")
            .Options;

        return new LedgerDbContext(options);
    }
}
