using Medinilla.Logging;
using Medinilla.Services.Webhooks;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddMedinillaLogging(
    builder.Configuration,
    builder.Environment,
    "Medinilla.Webhooks.Service");

HostComposition.Configure(builder.Services, builder.Configuration);

var host = builder.Build();
await host.RunAsync();
