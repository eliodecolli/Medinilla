using System.Net;
using Grpc.Net.Client;
using Medinilla.Adapters.Grpc;
using Medinilla.Adapters.Grpc.Contracts.Provisioning;
using Medinilla.Adapters.Grpc.Contracts.Query;
using Medinilla.Adapters.Grpc.Contracts.Service;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp16.DataAccess.Relational.Models;
using Medinilla.Gateway;
using Medinilla.Services.Monolith;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Medinilla.Simulator.Tests.Fixture;

internal sealed class SimulatorHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly WebhookCaptureServer _webhooks;
    private readonly GrpcChannel _grpcChannel;
    private readonly string _databaseName;
    private readonly string _webSocketAddress;
    private string? _accountId;

    private SimulatorHost(
        WebApplication app,
        WebhookCaptureServer webhooks,
        string databaseName,
        string webSocketAddress,
        string grpcAddress)
    {
        _app = app;
        _webhooks = webhooks;
        _databaseName = databaseName;
        _webSocketAddress = webSocketAddress;

        _grpcChannel = GrpcChannel.ForAddress(grpcAddress);
        OcppClient = new OcppService.OcppServiceClient(_grpcChannel);
        Ocpp16Client = new Ocpp16Service.Ocpp16ServiceClient(_grpcChannel);
        QueryClient = new QueryService.QueryServiceClient(_grpcChannel);
        ProvisioningClient = new ProvisioningService.ProvisioningServiceClient(_grpcChannel);
    }

    public OcppService.OcppServiceClient OcppClient { get; }

    public Ocpp16Service.Ocpp16ServiceClient Ocpp16Client { get; }

    public QueryService.QueryServiceClient QueryClient { get; }

    public ProvisioningService.ProvisioningServiceClient ProvisioningClient { get; }

    public WebhookCaptureServer Webhooks => _webhooks;

    public Uri WebSocketUri(string chargerId) =>
        new($"ws://{new Uri(_webSocketAddress).Authority}/ws/{Uri.EscapeDataString(chargerId)}");

    public static async Task<SimulatorHost> StartAsync(
        bool allowAnonymous = false,
        string? autoRegisterAccountName = null)
    {
        var webhooks = await WebhookCaptureServer.StartAsync();
        try
        {
            var databaseName = $"simulator-{Guid.NewGuid():N}";
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:MedinillaCore"] = "Host=unused",
                ["ASPNETCORE_ENVIRONMENT"] = "Development",
                ["Gateway:AllowInsecureTransport"] = "true",
                ["Ocpp:Sequencing:InboundQueueLimit"] = "10",
                ["Ocpp:Sequencing:CallTimeout"] = "00:00:20",
                ["Ocpp:Sequencing:SweepInterval"] = "00:00:01",
                ["Webhooks:IdleReadDelayMilliseconds"] = "10",
                ["Webhooks:ErrorBackoffSeconds"] = "1",
                ["Webhooks:HttpTimeoutSeconds"] = "5",
                ["Webhooks:ReadBatchSize"] = "50",
                ["Webhooks:MaxConcurrency"] = "4",
                ["Webhooks:Secrets:SimulatorTests"] = "simulator-test-secret",
                ["Webhooks:Subscriptions:0:Id"] = "simulator-tests",
                ["Webhooks:Subscriptions:0:Url"] = webhooks.Url,
                ["Webhooks:Subscriptions:0:Enabled"] = "true",
                ["Webhooks:Subscriptions:0:SigningSecretRef"] = "SimulatorTests",
                ["Webhooks:Subscriptions:0:EventTypes:0"] = "connector.status",
                ["Webhooks:Subscriptions:0:EventTypes:1"] = "transaction.started",
                ["Webhooks:Subscriptions:0:EventTypes:2"] = "transaction.ended",
                ["Webhooks:Subscriptions:0:EventTypes:3"] = "charger.bootup",
                ["Webhooks:Subscriptions:0:EventTypes:4"] = "charger.registration.completed",
            });

            if (allowAnonymous)
            {
                builder.Configuration["Gateway:AllowAnonymous"] = "true";
            }
            if (autoRegisterAccountName is not null)
            {
                builder.Configuration["Provisioning:AutoRegisterAccountName"] = autoRegisterAccountName;
            }

            builder.WebHost.ConfigureKestrel(options =>
            {
                options.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http1);
                options.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http2);
            });

            HostComposition.Configure(builder.Services, builder.Configuration);
            ReplaceDbContext(builder.Services, databaseName);

            var app = builder.Build();
            app.UseOcppGatewayForwardedHeaders();
            app.UseWebSockets();
            app.MapOcppWebSocketGateway();
            app.MapGrpcAdapter();

            await app.StartAsync();

            var addresses = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses.ToList();
            if (addresses.Count != 2)
            {
                throw new InvalidOperationException($"Expected two Kestrel addresses, got {addresses.Count}.");
            }

            return new SimulatorHost(app, webhooks, databaseName, addresses[0], addresses[1]);
        }
        catch
        {
            await webhooks.DisposeAsync();
            throw;
        }
    }

    public async Task<CreateChargerResponse> ProvisionChargerAsync(string chargerId, string password)
    {
        _accountId ??= (await ProvisioningClient.CreateAccountAsync(new CreateAccountRequest
        {
            Name = "simulator",
        })).AccountId;

        return await ProvisioningClient.CreateChargerAsync(new CreateChargerRequest
        {
            AccountId = _accountId,
            ClientIdentifier = chargerId,
            PasswordText = password,
        });
    }

    public async Task<Guid> GetAuthorizationUserIdAsync(string chargerId)
    {
        await using var context = new TestDbContext(CreateOptions(_databaseName));
        return await context.Set<ChargingStation>()
            .Where(station => station.ClientIdentifier == chargerId)
            .SelectMany(station => station.AuthorizationUsers)
            .Select(user => user.Id)
            .SingleAsync();
    }

    public async Task<IReadOnlyList<Transaction>> GetTransactionsAsync(string chargerId)
    {
        await using var context = new TestDbContext(CreateOptions(_databaseName));
        var stationId = await GetStationIdAsync(context, chargerId);
        return await context.Set<Transaction>()
            .AsNoTracking()
            .Where(transaction => transaction.ChargingStationId == stationId)
            .OrderBy(transaction => transaction.Number)
            .ToListAsync();
    }

    public async Task<IReadOnlyList<TransactionSample>> GetSamplesAsync(string chargerId)
    {
        await using var context = new TestDbContext(CreateOptions(_databaseName));
        var stationId = await GetStationIdAsync(context, chargerId);
        return await context.Set<TransactionSample>()
            .AsNoTracking()
            .Where(sample => sample.ChargingStationId == stationId)
            .OrderBy(sample => sample.Timestamp)
            .ToListAsync();
    }

    public async Task<IReadOnlyList<Ocpp16Transaction>> GetOcpp16TransactionsAsync(string chargerId)
    {
        await using var context = new TestDbContext(CreateOptions(_databaseName));
        var stationId = await GetStationIdAsync(context, chargerId);
        return await context.Set<Ocpp16Transaction>()
            .AsNoTracking()
            .Where(transaction => transaction.ChargingStationId == stationId)
            .OrderBy(transaction => transaction.Number)
            .ToListAsync();
    }

    public async Task<IReadOnlyList<Ocpp16TransactionSample>> GetOcpp16SamplesAsync(string chargerId)
    {
        await using var context = new TestDbContext(CreateOptions(_databaseName));
        var stationId = await GetStationIdAsync(context, chargerId);
        return await context.Set<Ocpp16TransactionSample>()
            .AsNoTracking()
            .Where(sample => sample.ChargingStationId == stationId)
            .OrderBy(sample => sample.Timestamp)
            .ToListAsync();
    }

    public async Task<IReadOnlyList<StoredConfigurationKey>> GetStoredConfigurationAsync(string chargerId)
    {
        await using var context = new TestDbContext(CreateOptions(_databaseName));
        var stationId = await GetStationIdAsync(context, chargerId);
        return await context.Set<StoredConfigurationKey>()
            .AsNoTracking()
            .Where(key => key.ChargingStationId == stationId)
            .OrderBy(key => key.Key)
            .ToListAsync();
    }

    public async Task<IReadOnlyList<PendingConfigurationChange>> GetPendingConfigurationChangesAsync(
        string chargerId)
    {
        await using var context = new TestDbContext(CreateOptions(_databaseName));
        var stationId = await GetStationIdAsync(context, chargerId);
        return await context.Set<PendingConfigurationChange>()
            .AsNoTracking()
            .Where(change => change.ChargingStationId == stationId)
            .ToListAsync();
    }

    public async Task<ChargerCredential> GetCredentialAsync(string chargerId)
    {
        await using var context = new TestDbContext(CreateOptions(_databaseName));
        var stationId = await GetStationIdAsync(context, chargerId);
        return await context.Set<ChargerCredential>()
            .AsNoTracking()
            .SingleAsync(credential => credential.ChargingStationId == stationId);
    }

    private static Task<Guid> GetStationIdAsync(MedinillaOcppDbContext context, string chargerId) =>
        context.Set<ChargingStation>()
            .Where(station => station.ClientIdentifier == chargerId)
            .Select(station => station.Id)
            .SingleAsync();

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _grpcChannel.Dispose();
        await _webhooks.DisposeAsync();
    }

    private static void ReplaceDbContext(IServiceCollection services, string databaseName)
    {
        var existing = services
            .Where(descriptor =>
                descriptor.ServiceType == typeof(DbContextOptions) ||
                descriptor.ServiceType == typeof(MedinillaOcppDbContext) ||
                (descriptor.ServiceType.IsGenericType &&
                 descriptor.ServiceType.GetGenericArguments().Contains(typeof(MedinillaOcppDbContext))))
            .ToList();

        foreach (var descriptor in existing)
        {
            services.Remove(descriptor);
        }

        services.AddScoped<MedinillaOcppDbContext>(_ => new TestDbContext(CreateOptions(databaseName)));
    }

    private static DbContextOptions<MedinillaOcppDbContext> CreateOptions(string databaseName) =>
        new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseLazyLoadingProxies()
            .UseInMemoryDatabase(databaseName)
            .Options;
}
