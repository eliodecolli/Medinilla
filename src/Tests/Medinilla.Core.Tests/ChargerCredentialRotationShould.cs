using System.Text;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Medinilla.Core.Tests;

public class ChargerCredentialRotationShould
{
    private const string ChargerId = "station-1";
    private const string MessageId = "msg-rotation-1";
    private static readonly byte[] OldKey = Encoding.UTF8.GetBytes("0123456789abcdef");
    private static readonly byte[] NewKey = Encoding.UTF8.GetBytes("fedcba9876543210");
    private static readonly byte[] OtherKey = Encoding.UTF8.GetBytes("aaaaaaaaaaaaaaaa");
    private static readonly byte[] RotatedKey = Encoding.UTF8.GetBytes("bbbbbbbbbbbbbbbb");

    [Fact]
    public async Task StartStoresPendingAndRaisesVersionBeforeNotifyingWithoutDisconnecting()
    {
        var options = Options();
        using var context = new TestDbContext(options);
        var notifier = new RecordingNotifier();
        var service = CreateService(context, notifier);
        await SeedAsync(service);
        notifier.Calls.Clear();

        var result = await service.StartRotationAsync(ChargerId, NewKey, MessageId, replacePending: false);

        Assert.Equal(2, result.Version);
        Assert.Equal(1, result.KeyVersion);
        Assert.True(result.Propagated);
        var call = Assert.Single(notifier.Calls);
        Assert.False(call.Disconnect);
        Assert.Equal(2, call.Record.Version);
        Assert.Equal(1, call.Record.KeyVersion);
        Assert.Equal(2, call.Record.PendingKeyVersion);
        await AssertRowAsync(options, row =>
        {
            Assert.Equal(2, row.Version);
            Assert.Equal(1, row.KeyVersion);
            Assert.Equal(2, row.PendingKeyVersion);
            Assert.Equal(MessageId, row.PendingMessageId);
            var record = ToRecord(row);
            Assert.True(ChargerCredentialHasher.Verify(record, OldKey));
            Assert.True(ChargerCredentialHasher.VerifyPending(record, NewKey));
            Assert.False(ChargerCredentialHasher.Verify(record, NewKey));
        });
    }

    [Fact]
    public async Task RefuseASecondRotationUnlessReplacePendingIsSet()
    {
        var options = Options();
        using var context = new TestDbContext(options);
        var notifier = new RecordingNotifier();
        var service = CreateService(context, notifier);
        await SeedAsync(service);
        await service.StartRotationAsync(ChargerId, NewKey, MessageId, replacePending: false);
        notifier.Calls.Clear();

        await Assert.ThrowsAsync<ProvisioningConflictException>(
            () => service.StartRotationAsync(ChargerId, OtherKey, "msg-2", replacePending: false));

        Assert.Empty(notifier.Calls);
        await AssertRowAsync(options, row =>
        {
            Assert.Equal(2, row.Version);
            Assert.True(ChargerCredentialHasher.VerifyPending(ToRecord(row), NewKey));
        });

        var replaced = await service.StartRotationAsync(ChargerId, OtherKey, "msg-2", replacePending: true);

        Assert.Equal(3, replaced.Version);
        var call = Assert.Single(notifier.Calls);
        Assert.False(call.Disconnect);
        Assert.Equal(3, call.Record.PendingKeyVersion);
        await AssertRowAsync(options, row =>
        {
            Assert.Equal(3, row.Version);
            Assert.Equal(1, row.KeyVersion);
            Assert.Equal(3, row.PendingKeyVersion);
            Assert.Equal("msg-2", row.PendingMessageId);
            Assert.True(ChargerCredentialHasher.VerifyPending(ToRecord(row), OtherKey));
            Assert.False(ChargerCredentialHasher.VerifyPending(ToRecord(row), NewKey));
        });
    }

    [Fact]
    public async Task AcceptPromotesThePendingKeyAndIgnoresALateReply()
    {
        var options = Options();
        using var context = new TestDbContext(options);
        var notifier = new RecordingNotifier();
        var service = CreateService(context, notifier);
        await SeedAsync(service);
        await service.StartRotationAsync(ChargerId, NewKey, MessageId, replacePending: false);
        notifier.Calls.Clear();

        var wrong = await service.AcceptRotationAsync(ChargerId, "msg-other");
        Assert.False(wrong);
        Assert.Empty(notifier.Calls);

        var accepted = await service.AcceptRotationAsync(ChargerId, MessageId);
        Assert.True(accepted);
        var call = Assert.Single(notifier.Calls);
        Assert.True(call.Disconnect);
        Assert.Equal(3, call.Record.Version);
        Assert.Equal(2, call.Record.KeyVersion);
        Assert.Null(call.Record.PendingKeyVersion);
        await AssertRowAsync(options, row =>
        {
            Assert.Equal(3, row.Version);
            Assert.Equal(2, row.KeyVersion);
            Assert.Null(row.PendingKeyVersion);
            Assert.Null(row.PendingMessageId);
            var record = ToRecord(row);
            Assert.True(ChargerCredentialHasher.Verify(record, NewKey));
            Assert.False(ChargerCredentialHasher.Verify(record, OldKey));
        });

        notifier.Calls.Clear();
        var late = await service.RejectRotationAsync(ChargerId, MessageId);
        Assert.False(late);
        Assert.Empty(notifier.Calls);
        await AssertRowAsync(options, row =>
        {
            Assert.Equal(3, row.Version);
            Assert.Equal(2, row.KeyVersion);
            Assert.True(ChargerCredentialHasher.Verify(ToRecord(row), NewKey));
        });
    }

    [Fact]
    public async Task RejectRemovesThePendingKeyWithoutClosingConnections()
    {
        var options = Options();
        using var context = new TestDbContext(options);
        var notifier = new RecordingNotifier();
        var service = CreateService(context, notifier);
        await SeedAsync(service);
        await service.StartRotationAsync(ChargerId, NewKey, MessageId, replacePending: false);
        notifier.Calls.Clear();

        var rejected = await service.RejectRotationAsync(ChargerId, MessageId);

        Assert.True(rejected);
        var call = Assert.Single(notifier.Calls);
        Assert.False(call.Disconnect);
        Assert.Equal(3, call.Record.Version);
        Assert.Equal(1, call.Record.KeyVersion);
        Assert.Null(call.Record.PendingKeyVersion);
        await AssertRowAsync(options, row =>
        {
            Assert.Equal(3, row.Version);
            Assert.Null(row.PendingKeyVersion);
            Assert.True(ChargerCredentialHasher.Verify(ToRecord(row), OldKey));
            Assert.False(ChargerCredentialHasher.VerifyPending(ToRecord(row), NewKey));
        });
    }

    [Fact]
    public async Task CancelOnSendFailureRemovesOnlyThePendingKeyOfThatMessage()
    {
        var options = Options();
        using var context = new TestDbContext(options);
        var notifier = new RecordingNotifier();
        var service = CreateService(context, notifier);
        await SeedAsync(service);
        await service.StartRotationAsync(ChargerId, NewKey, MessageId, replacePending: false);
        notifier.Calls.Clear();

        Assert.False(await service.CancelPendingRotationAsync(ChargerId, "msg-other"));
        Assert.Empty(notifier.Calls);
        await AssertRowAsync(options, row => Assert.Equal(MessageId, row.PendingMessageId));

        Assert.True(await service.CancelPendingRotationAsync(ChargerId, MessageId));
        Assert.False(Assert.Single(notifier.Calls).Disconnect);
        await AssertRowAsync(options, row =>
        {
            Assert.Equal(3, row.Version);
            Assert.Null(row.PendingKeyVersion);
            Assert.Null(row.PendingMessageId);
        });
    }

    [Fact]
    public async Task PromoteOnLoginOnlyWhenThePendingKeyVersionMatches()
    {
        var options = Options();
        using var context = new TestDbContext(options);
        var notifier = new RecordingNotifier();
        var service = CreateService(context, notifier);
        await SeedAsync(service);
        await service.StartRotationAsync(ChargerId, NewKey, MessageId, replacePending: false);
        notifier.Calls.Clear();

        Assert.False(await service.PromotePendingKeyAsync(ChargerId, 1));
        Assert.Empty(notifier.Calls);

        Assert.True(await service.PromotePendingKeyAsync(ChargerId, 2));
        var call = Assert.Single(notifier.Calls);
        Assert.True(call.Disconnect);
        Assert.Equal(3, call.Record.Version);
        Assert.Equal(2, call.Record.KeyVersion);
        Assert.Null(call.Record.PendingKeyVersion);
        await AssertRowAsync(options, row =>
        {
            Assert.Equal(3, row.Version);
            Assert.Equal(2, row.KeyVersion);
            Assert.True(ChargerCredentialHasher.Verify(ToRecord(row), NewKey));
            Assert.False(ChargerCredentialHasher.Verify(ToRecord(row), OldKey));
        });

        notifier.Calls.Clear();
        Assert.False(await service.PromotePendingKeyAsync(ChargerId, 2));
        Assert.Empty(notifier.Calls);
        await AssertRowAsync(options, row => Assert.Equal(3, row.Version));
    }

    [Fact]
    public async Task SetPasswordClearsThePendingKeyAndSetsTheNewKeyVersion()
    {
        var options = Options();
        using var context = new TestDbContext(options);
        var notifier = new RecordingNotifier();
        var service = CreateService(context, notifier);
        await SeedAsync(service);
        await service.StartRotationAsync(ChargerId, NewKey, MessageId, replacePending: false);
        notifier.Calls.Clear();

        var result = await service.SetPasswordAsync(ChargerId, OtherKey);

        Assert.Equal(3, result.Version);
        var call = Assert.Single(notifier.Calls);
        Assert.True(call.Disconnect);
        Assert.Equal(3, call.Record.KeyVersion);
        Assert.Null(call.Record.PendingKeyVersion);
        await AssertRowAsync(options, row =>
        {
            Assert.Equal(3, row.Version);
            Assert.Equal(3, row.KeyVersion);
            Assert.Null(row.PendingKeyVersion);
            Assert.Null(row.PendingMessageId);
            var record = ToRecord(row);
            Assert.True(ChargerCredentialHasher.Verify(record, OtherKey));
            Assert.False(ChargerCredentialHasher.Verify(record, OldKey));
            Assert.False(ChargerCredentialHasher.VerifyPending(record, NewKey));
        });
    }

    [Fact]
    public async Task RevokeClearsThePendingKey()
    {
        var options = Options();
        using var context = new TestDbContext(options);
        var notifier = new RecordingNotifier();
        var service = CreateService(context, notifier);
        await SeedAsync(service);
        await service.StartRotationAsync(ChargerId, NewKey, MessageId, replacePending: false);
        notifier.Calls.Clear();

        var result = await service.RevokeCredentialAsync(ChargerId);

        Assert.Equal(3, result.Version);
        var call = Assert.Single(notifier.Calls);
        Assert.True(call.Disconnect);
        Assert.True(call.Record.Revoked);
        Assert.Null(call.Record.PendingKeyVersion);
        await AssertRowAsync(options, row =>
        {
            Assert.Equal(3, row.Version);
            Assert.True(row.Revoked);
            Assert.Null(row.PendingKeyVersion);
            Assert.Null(row.PendingMessageId);
            Assert.Null(row.PendingSalt);
            Assert.Null(row.PendingHash);
            Assert.Null(row.PendingIterations);
        });
    }

    [Fact]
    public async Task RetryPasswordChangeOnFreshDataAndClearThePendingRotation()
    {
        var options = Options();
        using (var setup = new TestDbContext(options))
        {
            var service = CreateService(setup, new RecordingNotifier());
            await SeedAsync(service);
        }

        var notifier = new RecordingNotifier();
        using var context = new ConflictOnceDbContext(options, async () =>
        {
            await using var other = new TestDbContext(options);
            var service = CreateService(other, new RecordingNotifier());
            await service.StartRotationAsync(ChargerId, NewKey, MessageId, replacePending: false);
        });
        var racing = CreateService(context, notifier);

        var result = await racing.SetPasswordAsync(ChargerId, OtherKey);

        Assert.Equal(3, result.Version);
        Assert.Equal(2, context.SaveAttempts);
        var call = Assert.Single(notifier.Calls);
        Assert.Equal(3, call.Record.Version);
        Assert.Equal(3, call.Record.KeyVersion);
        Assert.Null(call.Record.PendingKeyVersion);
        await AssertRowAsync(options, row =>
        {
            Assert.Equal(3, row.Version);
            Assert.Null(row.PendingKeyVersion);
            Assert.Equal(3, row.KeyVersion);
            Assert.True(ChargerCredentialHasher.Verify(ToRecord(row), OtherKey));
        });
    }

    [Fact]
    public async Task AcceptRetriesOnFreshDataAndLosesToAPasswordChange()
    {
        var options = Options();
        using (var setup = new TestDbContext(options))
        {
            var service = CreateService(setup, new RecordingNotifier());
            await SeedAsync(service);
            await service.StartRotationAsync(ChargerId, NewKey, MessageId, replacePending: false);
        }

        var notifier = new RecordingNotifier();
        using var context = new ConflictOnceDbContext(options, async () =>
        {
            await using var other = new TestDbContext(options);
            var service = CreateService(other, new RecordingNotifier());
            await service.SetPasswordAsync(ChargerId, OtherKey);
        });
        var racing = CreateService(context, notifier);

        var accepted = await racing.AcceptRotationAsync(ChargerId, MessageId);

        Assert.False(accepted);
        Assert.Empty(notifier.Calls);
        await AssertRowAsync(options, row =>
        {
            Assert.Equal(3, row.Version);
            Assert.Null(row.PendingKeyVersion);
            Assert.Equal(3, row.KeyVersion);
            Assert.True(ChargerCredentialHasher.Verify(ToRecord(row), OtherKey));
        });
    }

    [Fact]
    public async Task StoreOnlyHashesOfTheNewKey()
    {
        var options = Options();
        using var context = new TestDbContext(options);
        var logger = new ListLogger<ChargerProvisioningService>();
        var service = new ChargerProvisioningService(context, new RecordingNotifier(), logger);
        await SeedAsync(service);
        var hex = Convert.ToHexString(NewKey);
        var lowerHex = hex.ToLowerInvariant();

        await service.StartRotationAsync(ChargerId, NewKey, MessageId, replacePending: false);

        await AssertRowAsync(options, row =>
        {
            Assert.False(row.PendingHash!.SequenceEqual(NewKey));
            Assert.NotEqual(Convert.ToHexString(NewKey), Convert.ToHexString(row.PendingHash!));
            Assert.NotEqual(lowerHex, Encoding.UTF8.GetString(row.PendingHash!));
            Assert.Equal(MessageId, row.PendingMessageId);
        });
        Assert.All(
            logger.Entries,
            entry =>
            {
                Assert.DoesNotContain(hex, entry.Message, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(Convert.ToBase64String(NewKey), entry.Message, StringComparison.Ordinal);
            });
    }

    private static async Task SeedAsync(ChargerProvisioningService service)
    {
        var accountId = await service.CreateAccountAsync("Account");
        await service.CreateChargerAsync(accountId, ChargerId, OldKey);
    }

    private static ChargerCredentialRecord ToRecord(ChargerCredential row) =>
        new(
            row.Version,
            row.Revoked,
            row.Salt,
            row.Hash,
            row.Iterations,
            row.KeyVersion > 0 ? row.KeyVersion : row.Version,
            row.PendingKeyVersion,
            row.PendingSalt,
            row.PendingHash,
            row.PendingIterations);

    private static async Task AssertRowAsync(
        DbContextOptions<MedinillaOcppDbContext> options,
        Action<ChargerCredential> assert)
    {
        await using var context = new TestDbContext(options);
        assert(await context.Set<ChargerCredential>().SingleAsync());
    }

    private static ChargerProvisioningService CreateService(
        MedinillaOcppDbContext context,
        IChargerCredentialNotifier notifier) =>
        new(context, notifier, NullLogger<ChargerProvisioningService>.Instance);

    private static DbContextOptions<MedinillaOcppDbContext> Options() =>
        new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

    private sealed record Notification(
        string ChargerId,
        ChargerCredentialRecord Record,
        bool Disconnect);

    private sealed class RecordingNotifier : IChargerCredentialNotifier
    {
        public List<Notification> Calls { get; } = [];

        public Task ChangedAsync(
            string chargerId,
            ChargerCredentialRecord record,
            bool disconnect,
            CancellationToken ct = default)
        {
            Calls.Add(new Notification(chargerId, record, disconnect));
            return Task.CompletedTask;
        }
    }

    private sealed class ListLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
    {
        public List<(Microsoft.Extensions.Logging.LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel,
            Microsoft.Extensions.Logging.EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private class TestDbContext(DbContextOptions<MedinillaOcppDbContext> options)
        : MedinillaOcppDbContext(options, [])
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<AuthorizationDetails>().Ignore(details => details.AuthBlob);
        }
    }

    private sealed class ConflictOnceDbContext(
        DbContextOptions<MedinillaOcppDbContext> options,
        Func<Task> onConflict) : TestDbContext(options)
    {
        public int SaveAttempts { get; private set; }

        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveAttempts++;
            if (SaveAttempts == 1)
            {
                await onConflict();
                throw new DbUpdateConcurrencyException("Simulated concurrency conflict");
            }

            return await base.SaveChangesAsync(cancellationToken);
        }
    }
}
