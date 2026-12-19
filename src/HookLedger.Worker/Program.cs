using HookLedger.Data;
using HookLedger.Worker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddLedger(builder.Configuration);
builder.Services.AddHookLedgerTelemetry(builder.Configuration, serviceName: "hookledger-worker");
builder.Services.AddHostedService<LedgerWorker>();

var host = builder.Build();
await host.RunAsync();
