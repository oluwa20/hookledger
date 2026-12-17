using HookLedger.Api;
using HookLedger.Data;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.Configure<WebhookOptions>(builder.Configuration.GetSection(WebhookOptions.SectionName));
builder.Services.AddLedger(builder.Configuration.GetConnectionString("Ledger"));

var app = builder.Build();

app.UseExceptionHandler();

// Local convenience only. In Azure, migrations run as a separate Container Apps job (block 7).
if (app.Configuration.GetValue<bool>("Ledger:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<LedgerDbContext>().Database.MigrateAsync();
}

// Liveness only. It never touches the database, so Azure SQL's free tier can auto-pause.
app.MapHealthChecks("/healthz");

app.MapGet("/", () => Results.Ok(new { service = "HookLedger", status = "block 2: webhook intake" }));

app.MapWebhookEndpoints();

await app.RunAsync();

// Lets the integration tests start the app with WebApplicationFactory<Program>.
public partial class Program;
