using System.Net;
using Google.Protobuf;
using System.Text;
using Medinilla.Core;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Audit;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Ocpp16.Commands.Ocpp16;
using Medinilla.Core.Ocpp16.DataAccess.Relational;
using Medinilla.Core.Ocpp16.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp16.Services;
using Medinilla.Core.Services;
using Medinilla.Gateway;
using Medinilla.RealTime;
using Medinilla.Services.Monolith;
using Medinilla.Transport.Redis;
using Medinilla.Transport.Redis.Comms;
using Medinilla.Transport.Redis.Core;
using Medinilla.Transport.Redis.Credentials;
using Medinilla.Transport.Redis.Gateway;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ChargerCredentialRecord = Medinilla.Core.Abstractions.Security.ChargerCredentialRecord;
using ProtoCredentialRecord = Medinilla.Transport.Redis.Comms.ChargerCredentialRecord;

namespace Medinilla.Services.Tests;

public class KeyRotationDeploymentShould
{
    private const string ChargerId = "station-1";
    private static readonly byte[] OldKey = Encoding.UTF8.GetBytes("0123456789abcdef");
    private static readonly byte[] NewKey = Encoding.UTF8.GetBytes("fedcba9876543210");
    private static readonly byte[] OtherKey = Encoding.UTF8.GetBytes("aaaaaaaaaaaaaaaa");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartStoresPendingAndUpdatesTheCacheBeforeSendingAndBothKeysWork(bool split)
    {
        await using var fixture = Fixture.Create(split);
        await fixture.ProvisionAsync();

        await fixture.StartRotationAsync(NewKey, "msg-1");

        var record = await fixture.LookupSourceAsync();
        Assert.Equal(2, record.Version);
        Assert.Equal(1, record.KeyVersion);
        Assert.Equal(2, record.PendingKeyVersion);
        Assert.True(ChargerCredentialHasher.Verify(record, OldKey));
        Assert.True(ChargerCredentialHasher.VerifyPending(record, NewKey));

        Assert.True((await fixture.AuthenticateAsync(OldKey)).IsAllowed);
        Assert.True(ChargerCredentialHasher.VerifyPending(
            await fixture.LookupSourceAsync(),
            NewKey));
        Assert.True((await fixture.AuthenticateAsync(NewKey)).IsAllowed);
        Assert.False((await fixture.AuthenticateAsync(OldKey)).IsAllowed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcceptedPromotesPendingKeyAndStopsTheOldKey(bool split)
    {
        await using var fixture = Fixture.Create(split);
        await fixture.ProvisionAsync();
        await fixture.StartRotationAsync(NewKey, "msg-1");

        await fixture.ReplyAsync("msg-1", "Accepted");

        var accepted = await fixture.AuthenticateAsync(NewKey);
        Assert.True(accepted.IsAllowed);
        Assert.Equal(2, accepted.CredentialVersion);
        Assert.False((await fixture.AuthenticateAsync(OldKey)).IsAllowed);
        var record = await fixture.LookupSourceAsync();
        Assert.Equal(2, record.KeyVersion);
        Assert.Null(record.PendingKeyVersion);
    }

    [Theory]
    [InlineData(false, "Rejected")]
    [InlineData(false, "NotSupported")]
    [InlineData(true, "Rejected")]
    [InlineData(true, "NotSupported")]
    public async Task RejectedAndNotSupportedRemovePendingKey(bool split, string status)
    {
        await using var fixture = Fixture.Create(split);
        await fixture.ProvisionAsync();
        await fixture.StartRotationAsync(NewKey, "msg-1");

        await fixture.ReplyAsync("msg-1", status);

        var record = await fixture.LookupSourceAsync();
        Assert.Null(record.PendingKeyVersion);
        Assert.True(ChargerCredentialHasher.Verify(record, OldKey));
        Assert.True((await fixture.AuthenticateAsync(OldKey)).IsAllowed);
        Assert.False((await fixture.AuthenticateAsync(NewKey)).IsAllowed);
    }

    [Theory]
    [InlineData(false, "RebootRequired")]
    [InlineData(false, "Unknown")]
    [InlineData(false, "Error")]
    [InlineData(false, "NoReply")]
    [InlineData(true, "RebootRequired")]
    [InlineData(true, "Unknown")]
    [InlineData(true, "Error")]
    [InlineData(true, "NoReply")]
    public async Task RebootRequiredUnknownErrorAndNoReplyKeepBothKeys(bool split, string outcome)
    {
        await using var fixture = Fixture.Create(split);
        await fixture.ProvisionAsync();
        await fixture.StartRotationAsync(NewKey, "msg-1");

        switch (outcome)
        {
            case "RebootRequired":
                await fixture.ReplyAsync("msg-1", "RebootRequired");
                break;
            case "Unknown":
                await fixture.ReplyAsync("msg-1", "SomethingNew");
                break;
            case "Error":
                await fixture.ErrorReplyAsync("msg-1", "GenericError", "Cannot set key");
                break;
            case "NoReply":
                break;
        }

        var record = await fixture.LookupSourceAsync();
        Assert.Equal(2, record.PendingKeyVersion);
        Assert.True((await fixture.AuthenticateAsync(OldKey)).IsAllowed);
        Assert.True((await fixture.AuthenticateAsync(NewKey)).IsAllowed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoginWithPendingKeyPromotesItToCurrent(bool split)
    {
        await using var fixture = Fixture.Create(split);
        await fixture.ProvisionAsync();
        await fixture.StartRotationAsync(NewKey, "msg-1");

        var login = await fixture.AuthenticateAsync(NewKey);

        Assert.True(login.IsAllowed);
        Assert.Equal(2, login.CredentialVersion);
        var record = await fixture.LookupSourceAsync();
        Assert.Equal(2, record.KeyVersion);
        Assert.Null(record.PendingKeyVersion);
        Assert.False((await fixture.AuthenticateAsync(OldKey)).IsAllowed);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SetPasswordAndRevokeRemovePendingKey(bool split, bool revoke)
    {
        await using var fixture = Fixture.Create(split);
        await fixture.ProvisionAsync();
        await fixture.StartRotationAsync(NewKey, "msg-1");

        if (revoke)
        {
            await fixture.WithCoreAsync(sp =>
                sp.GetRequiredService<IChargerProvisioningService>().RevokeCredentialAsync(ChargerId));
        }
        else
        {
            await fixture.WithCoreAsync(sp =>
                sp.GetRequiredService<IChargerProvisioningService>().SetPasswordAsync(ChargerId, OtherKey));
        }

        var record = await fixture.LookupSourceAsync();
        Assert.Null(record.PendingKeyVersion);
        if (revoke)
        {
            Assert.True(record.Revoked);
            Assert.False((await fixture.AuthenticateAsync(OldKey)).IsAllowed);
        }
        else
        {
            Assert.True(ChargerCredentialHasher.Verify(record, OtherKey));
            Assert.True((await fixture.AuthenticateAsync(OtherKey)).IsAllowed);
            Assert.False((await fixture.AuthenticateAsync(NewKey)).IsAllowed);
            Assert.False((await fixture.AuthenticateAsync(OldKey)).IsAllowed);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefuseSecondRotationUnlessReplacePendingIsSet(bool split)
    {
        await using var fixture = Fixture.Create(split);
        await fixture.ProvisionAsync();
        await fixture.StartRotationAsync(NewKey, "msg-1");

        await Assert.ThrowsAsync<ProvisioningConflictException>(
            () => fixture.StartRotationAsync(OtherKey, "msg-2", replacePending: false));
        var unchanged = await fixture.LookupSourceAsync();
        Assert.True(ChargerCredentialHasher.VerifyPending(unchanged, NewKey));

        await fixture.StartRotationAsync(OtherKey, "msg-2", replacePending: true);

        var replaced = await fixture.LookupSourceAsync();
        Assert.Equal(3, replaced.Version);
        Assert.Equal(3, replaced.PendingKeyVersion);
        Assert.True(ChargerCredentialHasher.VerifyPending(replaced, OtherKey));
        Assert.False(ChargerCredentialHasher.VerifyPending(replaced, NewKey));
        Assert.True((await fixture.AuthenticateAsync(OldKey)).IsAllowed);
        Assert.True((await fixture.AuthenticateAsync(OtherKey)).IsAllowed);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LostReplyFollowedByALoginWithEitherKey(bool split, bool loginWithPendingKey)
    {
        await using var fixture = Fixture.Create(split);
        await fixture.ProvisionAsync();
        await fixture.StartRotationAsync(NewKey, "msg-1");

        if (loginWithPendingKey)
        {
            Assert.True((await fixture.AuthenticateAsync(NewKey)).IsAllowed);
            Assert.False((await fixture.AuthenticateAsync(OldKey)).IsAllowed);
            var record = await fixture.LookupSourceAsync();
            Assert.Equal(2, record.KeyVersion);
            Assert.Null(record.PendingKeyVersion);
        }
        else
        {
            Assert.True((await fixture.AuthenticateAsync(OldKey)).IsAllowed);
            var record = await fixture.LookupSourceAsync();
            Assert.Equal(1, record.KeyVersion);
            Assert.Equal(2, record.PendingKeyVersion);
            Assert.True((await fixture.AuthenticateAsync(NewKey)).IsAllowed);
            Assert.False((await fixture.AuthenticateAsync(OldKey)).IsAllowed);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateReplyToAnEarlierRotationChangesNothing(bool split)
    {
        await using var fixture = Fixture.Create(split);
        await fixture.ProvisionAsync();
        await fixture.StartRotationAsync(NewKey, "msg-1");
        await fixture.StartRotationAsync(OtherKey, "msg-2", replacePending: true);

        await fixture.ReplyAsync("msg-1", "Accepted");
        await fixture.ReplyAsync("msg-1", "Rejected");

        var record = await fixture.LookupSourceAsync();
        Assert.Equal(1, record.KeyVersion);
        Assert.Equal(3, record.PendingKeyVersion);
        Assert.True(ChargerCredentialHasher.VerifyPending(record, OtherKey));
        Assert.False(ChargerCredentialHasher.VerifyPending(record, NewKey));
        Assert.True((await fixture.AuthenticateAsync(OldKey)).IsAllowed);
        Assert.True((await fixture.AuthenticateAsync(OtherKey)).IsAllowed);
        Assert.False((await fixture.AuthenticateAsync(NewKey)).IsAllowed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RotatedKeyNeverAppearsInLogsOrStoredText(bool split)
    {
        await using var fixture = Fixture.Create(split);
        await fixture.ProvisionAsync();
        var hex = Convert.ToHexString(NewKey);
        var base64 = Convert.ToBase64String(NewKey);

        await fixture.StartRotationAsync(NewKey, "msg-1");
        await fixture.ReplyAsync("msg-1", "RebootRequired");
        await fixture.ErrorReplyAsync("msg-1", "GenericError", $"key={hex}");
        await fixture.ReplyAsync("msg-1", "Accepted");
        Assert.True((await fixture.AuthenticateAsync(NewKey)).IsAllowed);

        Assert.All(
            fixture.Logs,
            line =>
            {
                Assert.DoesNotContain(hex, line, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(base64, line, StringComparison.Ordinal);
            });
        var stored = await fixture.StoredStringsAsync();
        Assert.All(
            stored,
            text =>
            {
                Assert.DoesNotContain(hex, text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(base64, text, StringComparison.Ordinal);
            });
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private const string RoutingKey = "medinilla.ws.test.response";
        private readonly ListLoggerProvider _logs = new();
        private readonly RecordingConnections _connections = new();
        private readonly FakeCache _cache = new();
        private readonly FakeBroadcaster _broadcaster = new();
        private readonly CredentialRequestTracker _tracker = new();
        private readonly RedisTransportOptions _options = new()
        {
            WorkQueue = "medinilla.test.work",
        };
        private readonly FakePublisher _publisher = new();
        private readonly IInstanceIdentifier _instance = new FixedInstanceIdentifier(RoutingKey);
        private readonly ServiceProvider _coreProvider;
        private readonly ServiceProvider _gatewayProvider;

        private Fixture(bool split)
        {
            var databaseName = Guid.NewGuid().ToString();
            _publisher.OnPublish = OnPublishedAsync;

            var coreServices = new ServiceCollection();
            coreServices.AddLogging(logging =>
            {
                logging.SetMinimumLevel(LogLevel.Trace);
                logging.AddProvider(_logs);
            });
            coreServices.AddMedinillaCore(o =>
                o.ConfigureDbContext = b => b.UseInMemoryDatabase(databaseName));
            coreServices.AddScoped<IEntityModelContributor, Ocpp16EntityModelContributor>();
            coreServices.RemoveAll<MedinillaOcppDbContext>();
            coreServices.AddScoped<MedinillaOcppDbContext>(sp => new TestDbContext(
                sp.GetRequiredService<DbContextOptions<MedinillaOcppDbContext>>(),
                sp.GetServices<IEntityModelContributor>().ToList()));

            if (!split)
            {
                coreServices.AddSingleton<IChargerConnections>(_connections);
                coreServices.AddOcppWebSocketGateway(o => o.AllowInsecureTransport = true);
                coreServices.Replace(
                    ServiceDescriptor.Scoped<IChargerCredentialNotifier, GatewayChargerCredentialNotifier>());
                _coreProvider = coreServices.BuildServiceProvider(
                    new ServiceProviderOptions { ValidateScopes = true });
                _gatewayProvider = _coreProvider;
                return;
            }

            coreServices.Replace(ServiceDescriptor.Scoped<IChargerCredentialNotifier>(sp =>
                new RedisChargerCredentialNotifier(
                    _cache,
                    _broadcaster)));
            _coreProvider = coreServices.BuildServiceProvider(
                new ServiceProviderOptions { ValidateScopes = true });

            var gatewayServices = new ServiceCollection();
            gatewayServices.AddLogging(logging =>
            {
                logging.SetMinimumLevel(LogLevel.Trace);
                logging.AddProvider(_logs);
            });
            gatewayServices.AddSingleton<IChargerConnections>(new RecordingConnections());
            gatewayServices.AddOcppWebSocketGateway(o => o.AllowInsecureTransport = true);
            gatewayServices.Replace(ServiceDescriptor.Scoped<IChargerCredentialSource>(sp =>
                new RedisChargerCredentialSource(
                    _cache,
                    _publisher,
                    _instance,
                    _tracker,
                    _options,
                    TimeProvider.System,
                    NullLogger<RedisChargerCredentialSource>.Instance)));
            gatewayServices.Replace(ServiceDescriptor.Scoped<IChargerCredentialLoginReporter>(sp =>
                new RedisChargerCredentialLoginReporter(
                    _publisher,
                    _instance,
                    _options)));
            _gatewayProvider = gatewayServices.BuildServiceProvider(
                new ServiceProviderOptions { ValidateScopes = true });
        }

        public IReadOnlyList<string> Logs => _logs.Entries;

        public static Fixture Create(bool split) => new(split);

        public async Task ProvisionAsync()
        {
            await WithCoreAsync(async sp =>
            {
                var provisioning = sp.GetRequiredService<IChargerProvisioningService>();
                var accountId = await provisioning.CreateAccountAsync("Account");
                await provisioning.CreateChargerAsync(accountId, ChargerId, OldKey);
            });
        }

        public Task<ChargerKeyRotationStartResult> StartRotationAsync(
            byte[] key,
            string messageId,
            bool replacePending = false) =>
            WithCoreAsync(sp => sp.GetRequiredService<IChargerCredentialRotationService>()
                .StartRotationAsync(ChargerId, key, messageId, replacePending));

        public Task ReplyAsync(string messageId, string status) =>
            WithCoreAsync(async sp =>
            {
                var command = CreateCommand(sp);
                await command.HandleResponse(
                    ChargerId,
                    new OcppCallResult(messageId, $$"""{"status":"{{status}}"}"""));
            });

        public Task ErrorReplyAsync(string messageId, string code, string description) =>
            WithCoreAsync(async sp =>
            {
                var command = CreateCommand(sp);
                await command.HandleError(
                    ChargerId,
                    new OcppCallError(messageId, code, description));
            });

        public async Task<ChargerAuthenticationResult> AuthenticateAsync(byte[] key)
        {
            var context = new DefaultHttpContext();
            context.Request.Scheme = "https";
            context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.10");
            context.Request.Headers.Authorization = BasicHeader(ChargerId, key);
            var authenticator = _gatewayProvider.GetRequiredService<IChargerAuthenticator>();
            return await authenticator.AuthenticateAsync(ChargerId, context, CancellationToken.None);
        }

        public async Task<ChargerCredentialRecord> LookupSourceAsync()
        {
            using var scope = _gatewayProvider.CreateScope();
            var source = scope.ServiceProvider.GetRequiredService<IChargerCredentialSource>();
            var result = await source.GetAsync(ChargerId, refresh: false, CancellationToken.None);
            Assert.Equal(ChargerCredentialLookupStatus.Found, result.Status);
            return result.Record!;
        }

        public async Task<IReadOnlyList<string>> StoredStringsAsync()
        {
            using var scope = _coreProvider.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<MedinillaOcppDbContext>();
            var texts = new List<string>();
            var pending = await context.Set<PendingConfigurationChange>().AsNoTracking().ToListAsync();
            texts.AddRange(pending.SelectMany(change => new[] { change.MessageId, change.Key, change.Value }));
            var stored = await context.Set<StoredConfigurationKey>().AsNoTracking().ToListAsync();
            texts.AddRange(stored.SelectMany(key => new[] { key.Key, key.Value ?? string.Empty }));
            var executions = await context.Set<CommandExecution>().AsNoTracking().ToListAsync();
            texts.AddRange(executions.SelectMany(execution =>
                new[] { execution.MessageId, execution.ActionName, execution.ErrorMessage ?? string.Empty }));
            var credential = await context.Set<ChargerCredential>().AsNoTracking().SingleAsync();
            texts.AddRange(new[]
            {
                Convert.ToBase64String(credential.Salt),
                Convert.ToBase64String(credential.Hash),
                Convert.ToBase64String(credential.PendingSalt ?? []),
                Convert.ToBase64String(credential.PendingHash ?? []),
                credential.PendingMessageId ?? string.Empty,
            });
            return texts;
        }

        public async Task WithCoreAsync(Func<IServiceProvider, Task> action)
        {
            using var scope = _coreProvider.CreateScope();
            await action(scope.ServiceProvider);
        }

        public async Task<T> WithCoreAsync<T>(Func<IServiceProvider, Task<T>> action)
        {
            using var scope = _coreProvider.CreateScope();
            return await action(scope.ServiceProvider);
        }

        private static ChangeConfigurationCommand CreateCommand(IServiceProvider sp)
        {
            var context = sp.GetRequiredService<MedinillaOcppDbContext>();
            var store = new Ocpp16ConfigurationStore(
                NullLogger<Ocpp16ConfigurationStore>.Instance,
                context,
                new ConflictRetry(context),
                TimeProvider.System);
            return new ChangeConfigurationCommand(
                NullLogger<ChangeConfigurationCommand>.Instance,
                store,
                sp.GetRequiredService<IChargerCredentialRotationService>());
        }

        private async Task OnPublishedAsync(string channel, byte[] payload)
        {
            if (channel == _options.WorkQueue)
            {
                var request = QueuedMessageRequest.Parser.ParseFrom(payload);
                if (request.KeyLoginReport is not null)
                {
                    using var scope = _coreProvider.CreateScope();
                    await scope.ServiceProvider
                        .GetRequiredService<IChargerCredentialRotationService>()
                        .PromotePendingKeyAsync(
                            request.ClientIdentifier,
                            request.KeyLoginReport.KeyVersion);
                    return;
                }

                if (request.CredentialRequest is not null)
                {
                    using var scope = _coreProvider.CreateScope();
                    var source = scope.ServiceProvider.GetRequiredService<IChargerCredentialSource>();
                    var handler = new RedisCredentialRequestHandler(
                        source,
                        _cache,
                        _publisher,
                        NullLogger<RedisCredentialRequestHandler>.Instance);
                    await handler.HandleAsync(request);
                }
                return;
            }

            var response = QueuedMessageResponse.Parser.ParseFrom(payload);
            if (response.CredentialReply is not null)
            {
                _tracker.Complete(response.CredentialReply);
            }
        }

        private static string BasicHeader(string identity, byte[] key)
        {
            var prefix = Encoding.UTF8.GetBytes(identity + ":");
            var bytes = new byte[prefix.Length + key.Length];
            prefix.CopyTo(bytes, 0);
            key.CopyTo(bytes, prefix.Length);
            return "Basic " + Convert.ToBase64String(bytes);
        }

        public async ValueTask DisposeAsync()
        {
            if (!ReferenceEquals(_gatewayProvider, _coreProvider))
            {
                await _gatewayProvider.DisposeAsync();
            }
            await _coreProvider.DisposeAsync();
            _publisher.Dispose();
        }
    }

    private sealed class FakeCache : IChargerCredentialCacheReader, IChargerCredentialCacheWriter
    {
        private readonly Lock _lock = new();
        private int _version;
        private byte[]? _payload;

        public Task<ChargerCredentialRecord?> GetAsync(string chargerId, CancellationToken ct = default)
        {
            lock (_lock)
            {
                if (_payload is null)
                {
                    return Task.FromResult<ChargerCredentialRecord?>(null);
                }
                var proto = ProtoCredentialRecord.Parser.ParseFrom(_payload);
                return Task.FromResult<ChargerCredentialRecord?>(proto.ToDomain());
            }
        }

        public Task WriteAsync(
            string chargerId,
            ChargerCredentialRecord record,
            CancellationToken ct = default)
        {
            lock (_lock)
            {
                if (_payload is not null && _version > record.Version)
                {
                    return Task.CompletedTask;
                }
                _version = record.Version;
                _payload = record.ToProto().ToByteArray();
                return Task.CompletedTask;
            }
        }
    }

    private sealed class FakeBroadcaster : ICredentialDisconnectBroadcaster
    {
        public List<(string ChargerId, bool Revoked, int KeyVersion)> Calls { get; } = [];

        public Task PublishAsync(
            string chargerId,
            bool revoked,
            int keyVersion,
            CancellationToken ct = default)
        {
            Calls.Add((chargerId, revoked, keyVersion));
            return Task.CompletedTask;
        }
    }

    private sealed class FakePublisher : IMessagePublisher
    {
        public Func<string, byte[], Task>? OnPublish { get; set; }

        public async Task PublishAsync(string channel, byte[] payload, CancellationToken ct = default)
        {
            if (OnPublish is not null)
            {
                await OnPublish(channel, payload);
            }
        }

        public void Dispose()
        {
        }
    }

    private sealed class RecordingConnections : IChargerConnections
    {
        public List<(string ChargerId, string Reason, int? KeepKeyVersion)> CloseCalls { get; } = [];

        public Task<bool> SendAsync(
            string chargerId,
            string connectionId,
            byte[] frame,
            CancellationToken ct = default) => Task.FromResult(false);

        public Task CloseAsync(string chargerId, string reason, CancellationToken ct = default)
        {
            CloseCalls.Add((chargerId, reason, null));
            return Task.CompletedTask;
        }

        public Task CloseAsync(
            string chargerId,
            string reason,
            int? keepCredentialKeyVersion,
            CancellationToken ct = default)
        {
            CloseCalls.Add((chargerId, reason, keepCredentialKeyVersion));
            return Task.CompletedTask;
        }
    }

    private sealed class FixedInstanceIdentifier(string routingKey) : IInstanceIdentifier
    {
        public string InstanceId { get; } = "test";
        public string RoutingKey { get; } = routingKey;
    }

    private sealed class ListLoggerProvider : ILoggerProvider
    {
        private readonly Lock _lock = new();
        private readonly List<string> _entries = [];

        public IReadOnlyList<string> Entries
        {
            get { lock (_lock) return _entries.ToList(); }
        }

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose()
        {
        }

        private void Add(string entry)
        {
            lock (_lock) _entries.Add(entry);
        }

        private sealed class Logger(ListLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                owner.Add(formatter(state, exception));
            }
        }
    }

    private sealed class TestDbContext(
        DbContextOptions<MedinillaOcppDbContext> options,
        IEnumerable<IEntityModelContributor> contributors)
        : MedinillaOcppDbContext(options, contributors)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<Medinilla.Core.DataAccess.Relational.Models.Authorization.AuthorizationDetails>()
                .Ignore(details => details.AuthBlob);
        }
    }
}
