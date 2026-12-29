using Medinilla.Gateway;
using Medinilla.Logging;
using Medinilla.Services.Gateway;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMedinillaLogging(
    builder.Configuration,
    builder.Environment,
    "Medinilla.WebApi");

builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenAnyIP(5033, listenOptions =>
    {
        listenOptions.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1;
    });
});

HostComposition.Configure(builder.Services, builder.Configuration, builder.Environment);

var app = builder.Build();

app.UseOcppGatewayForwardedHeaders();
app.UseWebSockets();
app.MapOcppWebSocketGateway();

app.Run();
