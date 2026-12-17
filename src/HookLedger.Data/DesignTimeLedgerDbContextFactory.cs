using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace HookLedger.Data;

/// <summary>Used only by "dotnet ef" to build migrations. It never connects to a database.</summary>
public sealed class DesignTimeLedgerDbContextFactory : IDesignTimeDbContextFactory<LedgerDbContext>
{
    public LedgerDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<LedgerDbContext>()
            .UseSqlServer("Server=localhost;Database=HookLedger;Integrated Security=true;TrustServerCertificate=True")
            .Options;

        return new LedgerDbContext(options);
    }
}
