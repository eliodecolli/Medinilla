using Medinilla.Adapters.Grpc;
using Medinilla.Gateway;
using Medinilla.Services.Monolith;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, lc) => lc.ReadFrom.Configuration(ctx.Configuration));

builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenAnyIP(5033, listenOptions =>
    {
        listenOptions.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1;
    });
    options.ListenAnyIP(5005, listenOptions =>
    {
        listenOptions.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http2;
    });
});

HostComposition.Configure(builder.Services, builder.Configuration, builder.Environment);

var app = builder.Build();

app.UseOcppGatewayForwardedHeaders();
app.UseWebSockets();
app.MapOcppWebSocketGateway();
app.MapGrpcAdapter();

await app.RunAsync();
