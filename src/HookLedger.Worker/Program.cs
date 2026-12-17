using HookLedger.Worker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<LedgerWorker>();

var host = builder.Build();
host.Run();
