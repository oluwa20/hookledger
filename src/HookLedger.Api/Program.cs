using System.Threading.RateLimiting;
using HookLedger.Api;
using HookLedger.Data;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddApiDocs();
builder.Services.AddHealthChecks()
    .AddCheck<ConfigReadyCheck>("config", tags: [ConfigReadyCheck.Tag]);
builder.Services.Configure<WebhookOptions>(builder.Configuration.GetSection(WebhookOptions.SectionName));
builder.Services.AddLedger(builder.Configuration);
builder.Services.AddScoped<WebhookIntake>();
builder.Services.Configure<DemoOptions>(builder.Configuration.GetSection(DemoOptions.SectionName));

// Container Apps ingress is the only proxy in front of the app and appends the caller's address,
// so the last X-Forwarded-For entry is the visitor. The demo's per-visitor limits key on it.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

builder.Services.AddRateLimiter(limiter =>
{
    limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    limiter.AddPolicy(DemoEndpoints.WritePolicy, context => PerVisitor(context, o => o.WritesPerMinute));
    limiter.AddPolicy(DemoEndpoints.ReadPolicy, context => PerVisitor(context, o => o.ReadsPerMinute));
    limiter.OnRejected = async (rejected, cancellationToken) =>
    {
        rejected.HttpContext.Response.Headers.RetryAfter = "60";
        await Results.Problem(
                title: "Slow down a little",
                detail: "That's a lot of tries in a minute. Wait a moment and go again.",
                statusCode: StatusCodes.Status429TooManyRequests)
            .ExecuteAsync(rejected.HttpContext)
            .ConfigureAwait(false);
    };
});
builder.Services.AddHookLedgerTelemetry(
    builder.Configuration,
    serviceName: "hookledger-api",
    tracing => tracing.AddAspNetCoreInstrumentation(o =>
        o.Filter = context => !context.Request.Path.StartsWithSegments("/healthz") && !context.Request.Path.StartsWithSegments("/readyz")));

var app = builder.Build();

app.UseExceptionHandler();
app.UseForwardedHeaders();
app.Use(SecurityHeaders.AddAsync);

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

// The public demo page (wwwroot) is the front door; the JSON endpoints stay as they were.
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    // Browsers keep a copy but ask if it's still current, so a deploy never mixes old styles with a new page.
    OnPrepareResponse = file => file.Context.Response.Headers.CacheControl = "no-cache",
});
app.UseRateLimiter();

// Swagger UI at /swagger, over the OpenAPI document at /openapi/v1.json.
app.UseApiDocs();

app.MapWebhookEndpoints();
app.MapAdminEndpoints();
app.MapDemoEndpoints();

await app.RunAsync();

static RateLimitPartition<string> PerVisitor(HttpContext context, Func<DemoOptions, int> perMinute) =>
    RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = perMinute(context.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<DemoOptions>>().Value),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        });

// Lets the integration tests start the app with WebApplicationFactory<Program>.
public partial class Program;
