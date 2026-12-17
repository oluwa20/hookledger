using HookLedger.Domain;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();

var app = builder.Build();

app.UseExceptionHandler();

// Liveness only. It never touches the database, so Azure SQL's free tier can auto-pause.
app.MapHealthChecks("/healthz");

app.MapGet("/", () => Results.Ok(new { service = "HookLedger", status = "block 1 skeleton" }));

// Placeholder: signature checks, dedupe and storage arrive in block 2.
app.MapPost("/webhooks/{provider}", (string provider) =>
    Enum.TryParse<PaymentProvider>(provider, ignoreCase: true, out _)
        ? Results.Problem(
            title: "Not implemented yet",
            detail: "Webhook intake is built in block 2.",
            statusCode: StatusCodes.Status501NotImplemented)
        : Results.Problem(
            title: "Unknown provider",
            detail: $"'{provider}' is not a supported payment provider.",
            statusCode: StatusCodes.Status404NotFound));

app.Run();

// Lets the integration tests start the app with WebApplicationFactory<Program>.
public partial class Program;
