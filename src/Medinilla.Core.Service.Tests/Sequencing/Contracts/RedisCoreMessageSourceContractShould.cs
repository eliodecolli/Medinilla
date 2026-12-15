using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.Core.Service.Communication;
using Medinilla.Core.Service.Interfaces;
using Medinilla.Core.Service.Sequencing;
using Medinilla.Core.Service.Types;
using Medinilla.RealTime;
using Medinilla.RealTime.Redis;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;

namespace Medinilla.Core.Service.Tests.Sequencing.Contracts;

// Real Redis only. Every inherited test returns early when MEDINILLA_REDIS_TEST_URI is unset.
[Collection("RedisReadyList")]
public class RedisCoreMessageSourceContractShould : CoreMessageSourceContract
{
    private static readonly string? RedisUri = Environment.GetEnvironmentVariable("MEDINILLA_REDIS_TEST_URI");

    private readonly ConnectionMultiplexer? _commandMux;
    private readonly ConnectionMultiplexer? _receiveMux;
    private readonly IDatabase? _db;
    private readonly IServer? _server;

    public RedisCoreMessageSourceContractShould()
    {
        if (string.IsNullOrWhiteSpace(RedisUri))
        {
            return;
        }

        _commandMux = ConnectionMultiplexer.Connect(RedisUri!);
        _receiveMux = ConnectionMultiplexer.Connect(RedisUri!);
        _db = _commandMux.GetDatabase();
        _server = _commandMux.GetServer(_commandMux.GetEndPoints()[0]);
    }

    protected override Task<IMessagePublisher?> CreatePublisherAsync()
        => Task.FromResult<IMessagePublisher?>(
            _commandMux is null ? null : new RedisSender(_commandMux));

    protected override Task<IOutboundCallQueue?> CreateQueueAsync()
        => Task.FromResult<IOutboundCallQueue?>(
            _db is null || _server is null
                ? null
                : new RedisOutboundCallQueue(
                    _db, _server, NullLogger<RedisOutboundCallQueue>.Instance));

    internal override Task<ICoreMessageSource?> CreateSourceAsync(string ingressChannel)
    {
        if (_receiveMux is null)
        {
            return Task.FromResult<ICoreMessageSource?>(null);
        }

        var settingsFile = Path.Combine(
            Path.GetTempPath(), $"medinilla-contract-settings-{Guid.NewGuid():N}.json");
        File.WriteAllText(settingsFile, $$"""
        {
          "RequestQueue": "{{ingressChannel}}"
        }
        """);

        try
        {
            var settings = CommunicationSettings.FromSettingsFile(settingsFile);
            ICoreMessageSource source = new RedisCoreMessageSource(
                new RedisReceiver(_receiveMux, NullLogger<IReceiver>.Instance),
                settings);
            return Task.FromResult<ICoreMessageSource?>(source);
        }
        finally
        {
            if (File.Exists(settingsFile)) File.Delete(settingsFile);
        }
    }

    protected override async Task PutBackForeignReadySignalAsync(string chargerId)
    {
        if (_db is null)
        {
            return;
        }

        await _db.ListRightPushAsync(RedisOcppKeys.ReadyQueue, chargerId);
    }

    protected override async Task CleanupAsync(
        IReadOnlyCollection<string> ingressChannels,
        IReadOnlyCollection<string> chargerIds)
    {
        if (_db is null)
        {
            return;
        }

        foreach (var channel in ingressChannels)
        {
            await _db.KeyDeleteAsync(channel);
        }

        foreach (var chargerId in chargerIds)
        {
            await _db.KeyDeleteAsync(RedisOcppKeys.OutboundQueue(chargerId));
            await _db.ListRemoveAsync(RedisOcppKeys.ReadyQueue, chargerId, 0);
        }
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        _commandMux?.Dispose();
        _receiveMux?.Dispose();
    }
}
