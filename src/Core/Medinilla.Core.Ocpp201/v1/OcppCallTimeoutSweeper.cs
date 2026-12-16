using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.DataTypes.Core;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp201.v1;

public class OcppCallTimeoutSweeper(
    IOcppCallSequencer sequencer,
    ICommandExecutionService executionService,
    BaseOcppRoutingTable outboundTable,
    ILogger<OcppCallTimeoutSweeper> logger) : IOcppCallTimeoutSweeper
{
    public async Task SweepAsync(CancellationToken ct = default)
    {
        await SweepDirectionAsync(CallDirection.Inbound, ct);
        await SweepDirectionAsync(CallDirection.Outbound, ct);

        await foreach (var chargerId in sequencer.ScanStrandedOutboundAsync(ct))
        {
            await sequencer.SignalReadyAsync(chargerId, ct);
        }
    }

    private async Task SweepDirectionAsync(CallDirection direction, CancellationToken ct)
    {
        await foreach (var (chargerId, call, age) in sequencer.ScanActiveAsync(direction, ct))
        {
            if (age <= OcppSequencing.CallDeadline)
            {
                continue;
            }

            if (!await sequencer.ReleaseAsync(direction, chargerId, call, ct))
            {
                continue;
            }

            if (direction != CallDirection.Outbound)
            {
                continue;
            }

            logger.LogWarning(
                "Outbound CALL {MessageId} to {Charger} timed out after {Age}.",
                call.MessageId,
                chargerId,
                age);

            var action = await outboundTable.TryGetValue(call.MessageId) ?? string.Empty;
            await outboundTable.Remove(call.MessageId);
            await executionService.SetExecutionResult(
                chargerId,
                new ExecutionResult(call.MessageId, action, true, "Timed out"));
        }
    }
}
