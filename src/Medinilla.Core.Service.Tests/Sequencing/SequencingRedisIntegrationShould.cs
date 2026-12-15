using Google.Protobuf;
using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.Core.Service.Sequencing;
using Medinilla.Core.SharedContracts.Comms;
using Medinilla.Core.v1;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;

namespace Medinilla.Core.Service.Tests.Sequencing;

// Real Redis only. Every test returns early when MEDINILLA_REDIS_TEST_URI is unset.
[Collection("RedisReadyList")]
public class SequencingRedisIntegrationShould
{
    private static readonly string? RedisUri = Environment.GetEnvironmentVariable("MEDINILLA_REDIS_TEST_URI");

    private static ConnectionMultiplexer? Connect()
        => string.IsNullOrWhiteSpace(RedisUri) ? null : ConnectionMultiplexer.Connect(RedisUri!);

    private static string NewChargerId() => $"it-{Guid.NewGuid():N}";

    private static OcppCallSequencer CreateSequencer(ConnectionMultiplexer mux)
    {
        var db = mux.GetDatabase();
        var server = mux.GetServer(mux.GetEndPoints()[0]);

        return new OcppCallSequencer(
            new RedisCallStateStore(db, server),
            new RedisOutboundCallQueue(db, server, NullLogger<RedisOutboundCallQueue>.Instance));
    }

    private static OutboundCall Call(string messageId, byte value)
        => new(messageId, "Reset", [value]);

    private static byte[] Serialize(OutboundCall call)
        => new QueuedOutboundCall
        {
            MessageId = call.MessageId,
            Action = call.Action,
            Payload = ByteString.CopyFrom(call.Payload),
        }.ToByteArray();

    private static async Task CleanupAsync(IDatabase db, params string[] chargers)
    {
        foreach (var charger in chargers)
        {
            await db.KeyDeleteAsync(RedisOcppKeys.OutboundQueue(charger));
            await db.KeyDeleteAsync(RedisOcppKeys.ActiveKey(CallDirection.Inbound, charger));
            await db.KeyDeleteAsync(RedisOcppKeys.ActiveKey(CallDirection.Outbound, charger));
            await db.ListRemoveAsync(RedisOcppKeys.ReadyQueue, charger, 0);
        }
    }

    [Fact]
    public async Task OnlyOneCompetingClaimerWinsForACharger()
    {
        using var mux = Connect();
        if (mux is null) return;

        var charger = NewChargerId();
        var db = mux.GetDatabase();

        try
        {
            var first = CreateSequencer(mux);
            var second = CreateSequencer(mux);

            await first.EnqueueOutboundAsync(charger, Call("m-1", 1));
            await second.EnqueueOutboundAsync(charger, Call("m-2", 2));

            var claimed = await first.TryClaimNextOutboundAsync(charger, "conn-a");
            var blocked = await second.TryClaimNextOutboundAsync(charger, "conn-b");

            Assert.NotNull(claimed);
            Assert.Equal("m-1", claimed!.MessageId);
            Assert.Null(blocked);

            Assert.True(await first.ReleaseAsync(CallDirection.Outbound, charger, new ActiveCall("m-1", "conn-a")));

            var next = await second.TryClaimNextOutboundAsync(charger, "conn-b");
            Assert.NotNull(next);
            Assert.Equal("m-2", next!.MessageId);

            Assert.True(await second.ReleaseAsync(CallDirection.Outbound, charger, new ActiveCall("m-2", "conn-b")));
        }
        finally
        {
            await CleanupAsync(db, charger);
        }
    }

    [Fact]
    public async Task ABlockedChargerDoesNotBlockAnotherCharger()
    {
        using var mux = Connect();
        if (mux is null) return;

        var blockedCharger = NewChargerId();
        var otherCharger = NewChargerId();
        var db = mux.GetDatabase();

        try
        {
            var sequencer = CreateSequencer(mux);

            await sequencer.EnqueueOutboundAsync(blockedCharger, Call("a-1", 1));
            await sequencer.EnqueueOutboundAsync(blockedCharger, Call("a-2", 2));
            await sequencer.EnqueueOutboundAsync(otherCharger, Call("b-1", 3));

            var held = await sequencer.TryClaimNextOutboundAsync(blockedCharger, "conn-a1");
            Assert.NotNull(held);

            Assert.Null(await sequencer.TryClaimNextOutboundAsync(blockedCharger, "conn-a2"));

            var other = await sequencer.TryClaimNextOutboundAsync(otherCharger, "conn-b");
            Assert.NotNull(other);
            Assert.Equal("b-1", other!.MessageId);
        }
        finally
        {
            await CleanupAsync(db, blockedCharger, otherCharger);
        }
    }

    [Fact]
    public async Task AnEmptyListClaimReleasesThePlaceholder()
    {
        using var mux = Connect();
        if (mux is null) return;

        var charger = NewChargerId();
        var db = mux.GetDatabase();

        try
        {
            var sequencer = CreateSequencer(mux);

            // A stale ready ID with nothing queued: the claim must clear itself.
            await sequencer.SignalReadyAsync(charger);

            Assert.Null(await sequencer.TryClaimNextOutboundAsync(charger, "conn-a"));
            Assert.Null(await sequencer.GetActiveAsync(CallDirection.Outbound, charger));

            await sequencer.EnqueueOutboundAsync(charger, Call("m-1", 1));
            var claimed = await sequencer.TryClaimNextOutboundAsync(charger, "conn-a");

            Assert.NotNull(claimed);
            Assert.Equal("m-1", claimed!.MessageId);
        }
        finally
        {
            await CleanupAsync(db, charger);
        }
    }

    [Fact]
    public async Task ReleaseReSignalsAChargerWhoseListStillHasWork()
    {
        using var mux = Connect();
        if (mux is null) return;

        var charger = NewChargerId();
        var db = mux.GetDatabase();

        try
        {
            var sequencer = CreateSequencer(mux);

            await sequencer.EnqueueOutboundAsync(charger, Call("m-1", 1));
            var claimed = await sequencer.TryClaimNextOutboundAsync(charger, "conn-a");
            Assert.NotNull(claimed);

            // A call enqueued without a surviving ready signal, as after a crash.
            await db.ListRightPushAsync(RedisOcppKeys.OutboundQueue(charger), Serialize(Call("m-2", 2)));
            await db.ListRemoveAsync(RedisOcppKeys.ReadyQueue, charger, 0);

            Assert.True(await sequencer.ReleaseAsync(CallDirection.Outbound, charger, new ActiveCall("m-1", "conn-a")));

            var ready = await db.ListRangeAsync(RedisOcppKeys.ReadyQueue);
            Assert.Contains(charger, ready.Select(entry => entry.ToString()));

            var next = await sequencer.TryClaimNextOutboundAsync(charger, "conn-b");
            Assert.NotNull(next);
            Assert.Equal("m-2", next!.MessageId);
        }
        finally
        {
            await CleanupAsync(db, charger);
        }
    }

    [Fact]
    public async Task ScanFindsOurActiveAndStrandedKeys()
    {
        using var mux = Connect();
        if (mux is null) return;

        var activeCharger = NewChargerId();
        var strandedCharger = NewChargerId();
        var db = mux.GetDatabase();

        try
        {
            var sequencer = CreateSequencer(mux);

            await sequencer.EnqueueOutboundAsync(activeCharger, Call("m-1", 1));
            Assert.NotNull(await sequencer.TryClaimNextOutboundAsync(activeCharger, "conn-a"));

            var active = new List<(string ChargerId, ActiveCall Call, TimeSpan Age)>();
            await foreach (var result in sequencer.ScanActiveAsync(CallDirection.Outbound))
            {
                if (result.ChargerId == activeCharger)
                {
                    active.Add(result);
                }
            }

            var scannedActive = Assert.Single(active);
            Assert.Equal(new ActiveCall("m-1", "conn-a"), scannedActive.Call);
            Assert.True(scannedActive.Age >= TimeSpan.Zero);

            // A queued call with no active key, as left after a crash.
            await db.ListRightPushAsync(RedisOcppKeys.OutboundQueue(strandedCharger), Serialize(Call("s-1", 9)));

            var stranded = new List<string>();
            await foreach (var charger in sequencer.ScanStrandedOutboundAsync())
            {
                if (charger == strandedCharger || charger == activeCharger)
                {
                    stranded.Add(charger);
                }
            }

            Assert.Equal([strandedCharger], stranded);
        }
        finally
        {
            await CleanupAsync(db, activeCharger, strandedCharger);
        }
    }

    [Fact]
    public async Task CompareAndClearIgnoresMismatchedMessageOrConnection()
    {
        using var mux = Connect();
        if (mux is null) return;

        var charger = NewChargerId();
        var db = mux.GetDatabase();

        try
        {
            var sequencer = CreateSequencer(mux);

            await sequencer.EnqueueOutboundAsync(charger, Call("m-1", 1));
            var claimed = await sequencer.TryClaimNextOutboundAsync(charger, "conn-a");
            Assert.NotNull(claimed);

            Assert.False(await sequencer.ReleaseAsync(
                CallDirection.Outbound, charger, new ActiveCall("not-the-id", "conn-a")));
            Assert.False(await sequencer.ReleaseAsync(
                CallDirection.Outbound, charger, new ActiveCall("m-1", "other-conn")));

            Assert.Equal(new ActiveCall("m-1", "conn-a"),
                await sequencer.GetActiveAsync(CallDirection.Outbound, charger));

            Assert.True(await sequencer.ReleaseAsync(
                CallDirection.Outbound, charger, new ActiveCall("m-1", "conn-a")));
            Assert.Null(await sequencer.GetActiveAsync(CallDirection.Outbound, charger));

            // A late second release must not clear newer work.
            Assert.False(await sequencer.ReleaseAsync(
                CallDirection.Outbound, charger, new ActiveCall("m-1", "conn-a")));
        }
        finally
        {
            await CleanupAsync(db, charger);
        }
    }
}
