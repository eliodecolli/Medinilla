using Medinilla.Adapters.Grpc;
using Medinilla.Logging;
using Medinilla.Services.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;

var builder = WebApplication.CreateBuilder(args);

var cfgBuilder = new ConfigurationBuilder();
using var stream = typeof(Program).Assembly.GetManifestResourceStream("Medinilla.Core.Service.settings.json");

cfgBuilder.AddJsonStream(stream);
var config = cfgBuilder.Build();

// Insert first so appsettings, environment variables and command line override embedded defaults.
builder.Configuration.Sources.Insert(0, new ChainedConfigurationSource { Configuration = config });

builder.Services.AddMedinillaLogging(
    builder.Configuration,
    builder.Environment,
    "Medinilla.Core.Service");

HostComposition.Configure(builder.Services, builder.Configuration, builder.Environment);

var app = builder.Build();

app.MapGrpcAdapter();

await app.RunAsync();
