using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.v1;
using Medinilla.Core.Ocpp201.DataTypes.Core;
using Microsoft.Extensions.Logging;
using Moq;

namespace Medinilla.Core.Ocpp201.Tests;

public class OcppCallTimeoutSweeperShould
{
    private const string CLIENT_ID = "TEST-CHARGER-001";
    private const string CONNECTION_ID = "connection-1";

    private readonly Mock<IOcppCallSequencer> _sequencerMock = new();
    private readonly Mock<ICommandExecutionService> _executionServiceMock = new();
    private readonly Mock<ILogger<OcppCallTimeoutSweeper>> _loggerMock = new();
    private readonly FakeRoutingTable _table = new();

    public OcppCallTimeoutSweeperShould()
    {
        _sequencerMock
            .Setup(s => s.ScanActiveAsync(It.IsAny<CallDirection>(), It.IsAny<CancellationToken>()))
            .Returns((CallDirection direction, CancellationToken ct) =>
                EmptyAsync<(string ChargerId, ActiveCall Call, TimeSpan Age)>());

        _sequencerMock
            .Setup(s => s.ScanStrandedOutboundAsync(It.IsAny<CancellationToken>()))
            .Returns(EmptyAsync<string>());

        _sequencerMock
            .Setup(s => s.ReleaseAsync(It.IsAny<CallDirection>(), It.IsAny<string>(), It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
    }

    private OcppCallTimeoutSweeper CreateSut() =>
        new(_sequencerMock.Object, _executionServiceMock.Object, _table, _loggerMock.Object);

    [Fact]
    public async Task SweepAsync_WhenOutboundCallExceedsDeadline_ReleasesSettlesAndRemovesRouting()
    {
        _sequencerMock
            .Setup(s => s.ScanActiveAsync(CallDirection.Outbound, It.IsAny<CancellationToken>()))
            .Returns(ToAsync<(string ChargerId, ActiveCall Call, TimeSpan Age)>(
                (CLIENT_ID, new ActiveCall("out-1", CONNECTION_ID), OcppSequencing.CallDeadline + TimeSpan.FromSeconds(1))));

        await _table.Add("out-1", "Reset");

        await CreateSut().SweepAsync();

        _sequencerMock.Verify(s => s.ReleaseAsync(
            CallDirection.Outbound,
            CLIENT_ID,
            new ActiveCall("out-1", CONNECTION_ID),
            It.IsAny<CancellationToken>()), Times.Once);

        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            It.Is<ExecutionResult>(r =>
                r.MessageId == "out-1" &&
                r.ActionName == "Reset" &&
                r.Error &&
                r.ErrorMessage == "Timed out")), Times.Once);

        Assert.False(await _table.Contains("out-1"));
    }

    [Fact]
    public async Task SweepAsync_WhenOutboundReleaseReturnsFalse_DoesNotSettleOrRemoveRouting()
    {
        _sequencerMock
            .Setup(s => s.ScanActiveAsync(CallDirection.Outbound, It.IsAny<CancellationToken>()))
            .Returns(ToAsync<(string ChargerId, ActiveCall Call, TimeSpan Age)>(
                (CLIENT_ID, new ActiveCall("out-1", CONNECTION_ID), OcppSequencing.CallDeadline + TimeSpan.FromSeconds(1))));
        _sequencerMock
            .Setup(s => s.ReleaseAsync(CallDirection.Outbound, CLIENT_ID, It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        await _table.Add("out-1", "Reset");

        await CreateSut().SweepAsync();

        _executionServiceMock.Verify(s => s.SetExecutionResult(
            It.IsAny<string>(), It.IsAny<ExecutionResult>()), Times.Never);
        Assert.True(await _table.Contains("out-1"));
    }

    [Fact]
    public async Task SweepAsync_WhenCallIsAtOrBelowDeadline_DoesNotRelease()
    {
        _sequencerMock
            .Setup(s => s.ScanActiveAsync(CallDirection.Outbound, It.IsAny<CancellationToken>()))
            .Returns(ToAsync<(string ChargerId, ActiveCall Call, TimeSpan Age)>(
                (CLIENT_ID, new ActiveCall("out-1", CONNECTION_ID), OcppSequencing.CallDeadline)));

        await CreateSut().SweepAsync();

        _sequencerMock.Verify(s => s.ReleaseAsync(
            It.IsAny<CallDirection>(),
            It.IsAny<string>(),
            It.IsAny<ActiveCall>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            It.IsAny<string>(), It.IsAny<ExecutionResult>()), Times.Never);
    }

    [Fact]
    public async Task SweepAsync_WhenInboundCallExceedsDeadline_ReleasesWithoutSettling()
    {
        _sequencerMock
            .Setup(s => s.ScanActiveAsync(CallDirection.Inbound, It.IsAny<CancellationToken>()))
            .Returns(ToAsync<(string ChargerId, ActiveCall Call, TimeSpan Age)>(
                (CLIENT_ID, new ActiveCall("in-1", CONNECTION_ID), OcppSequencing.CallDeadline + TimeSpan.FromSeconds(1))));

        await CreateSut().SweepAsync();

        _sequencerMock.Verify(s => s.ReleaseAsync(
            CallDirection.Inbound,
            CLIENT_ID,
            new ActiveCall("in-1", CONNECTION_ID),
            It.IsAny<CancellationToken>()), Times.Once);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            It.IsAny<string>(), It.IsAny<ExecutionResult>()), Times.Never);
    }

    [Fact]
    public async Task SweepAsync_SignalsReadyForEveryStrandedOutboundCharger()
    {
        _sequencerMock
            .Setup(s => s.ScanStrandedOutboundAsync(It.IsAny<CancellationToken>()))
            .Returns(ToAsync("charger-1", "charger-2"));

        await CreateSut().SweepAsync();

        _sequencerMock.Verify(s => s.SignalReadyAsync("charger-1", It.IsAny<CancellationToken>()), Times.Once);
        _sequencerMock.Verify(s => s.SignalReadyAsync("charger-2", It.IsAny<CancellationToken>()), Times.Once);
    }

    private static async IAsyncEnumerable<T> ToAsync<T>(params T[] items)
    {
        foreach (var item in items)
        {
            await Task.CompletedTask;
            yield return item;
        }
    }

    private static async IAsyncEnumerable<T> EmptyAsync<T>()
    {
        await Task.CompletedTask;
        yield break;
    }

    private sealed class FakeRoutingTable : BaseOcppRoutingTable
    {
        private readonly Dictionary<string, string> _entries = new();

        public override Task Add(string messageId, string value)
        {
            _entries[messageId] = value;
            return Task.CompletedTask;
        }

        public override Task Remove(string messageId)
        {
            _entries.Remove(messageId);
            return Task.CompletedTask;
        }

        public override Task<string?> TryGetValue(string messageId)
        {
            _entries.TryGetValue(messageId, out var value);
            return Task.FromResult(value);
        }

        public Task<bool> Contains(string messageId) => Task.FromResult(_entries.ContainsKey(messageId));
    }
}
