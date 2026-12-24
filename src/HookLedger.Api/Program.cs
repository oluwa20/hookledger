using HookLedger.Api;
using HookLedger.Data;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks()
    .AddCheck<ConfigReadyCheck>("config", tags: [ConfigReadyCheck.Tag]);
builder.Services.Configure<WebhookOptions>(builder.Configuration.GetSection(WebhookOptions.SectionName));
builder.Services.AddLedger(builder.Configuration);
builder.Services.AddScoped<WebhookIntake>();
builder.Services.AddHookLedgerTelemetry(
    builder.Configuration,
    serviceName: "hookledger-api",
    tracing => tracing.AddAspNetCoreInstrumentation(o =>
        o.Filter = context => !context.Request.Path.StartsWithSegments("/healthz") && !context.Request.Path.StartsWithSegments("/readyz")));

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

// Liveness runs no checks; readiness checks config only. Neither touches the database,
// so the database sees no load from probes. Probe requests are left out of the traces.
app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/readyz", new HealthCheckOptions { Predicate = check => check.Tags.Contains(ConfigReadyCheck.Tag) });

app.MapGet("/", () => Results.Ok(new { service = "HookLedger", status = "running" }));

app.MapWebhookEndpoints();
app.MapAdminEndpoints();

await app.RunAsync();

// Lets the integration tests start the app with WebApplicationFactory<Program>.
public partial class Program;
