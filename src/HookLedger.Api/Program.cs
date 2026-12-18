using HookLedger.Api;
using HookLedger.Data;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();
builder.Services.Configure<WebhookOptions>(builder.Configuration.GetSection(WebhookOptions.SectionName));
builder.Services.AddLedger(builder.Configuration);

var app = builder.Build();

app.UseExceptionHandler();

// In Azure, a Container Apps job runs this same image with --migrate-only before traffic needs the
// new schema. MigrateOnStartup is a local convenience for docker compose and the tests.
var migrateOnly = args.Contains("--migrate-only", StringComparer.Ordinal);
if (migrateOnly || app.Configuration.GetValue<bool>("Ledger:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<LedgerDbContext>().Database.MigrateAsync();

    if (migrateOnly)
    {
        // Exit code 0 tells the Container Apps job (and the pipeline) the schema is ready.
        return;
    }
}

// Liveness only. It never touches the database, so Azure SQL's free tier can auto-pause.
app.MapHealthChecks("/healthz");

app.MapGet("/", () => Results.Ok(new { service = "HookLedger", status = "block 6: running on Azure Container Apps" }));

app.MapWebhookEndpoints();
app.MapAdminEndpoints();

await app.RunAsync();

// Lets the integration tests start the app with WebApplicationFactory<Program>.
public partial class Program;
