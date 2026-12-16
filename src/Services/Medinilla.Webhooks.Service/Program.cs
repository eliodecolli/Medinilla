using Medinilla.Services.Webhooks;

var builder = Host.CreateApplicationBuilder(args);

HostComposition.Configure(builder.Services, builder.Configuration);

var host = builder.Build();
await host.RunAsync();
