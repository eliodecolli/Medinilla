using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Ocpp16.Commands.Ocpp16;
using Medinilla.Core.Routing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Medinilla.Core.Ocpp16.Tests;

public class ChargerCommandsShould
{
    private const string ClientIdentifier = "station-1";

    public static TheoryData<string, string, bool> ReplyStatuses => new()
    {
        { OcppActionNames.RemoteStartTransaction, "Accepted", false },
        { OcppActionNames.RemoteStartTransaction, "Rejected", true },
        { OcppActionNames.RemoteStopTransaction, "Accepted", false },
        { OcppActionNames.RemoteStopTransaction, "Rejected", true },
        { OcppActionNames.Reset, "Accepted", false },
        { OcppActionNames.Reset, "Rejected", true },
    };

    [Theory]
    [MemberData(nameof(ReplyStatuses))]
    public async Task RecordEveryReplyStatus(string action, string status, bool failed)
    {
        var command = CommandFor(action);

        var outcome = await command.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg-1", $"{{\"status\":\"{status}\"}}"));

        Assert.Equal(action, command.Action);
        Assert.Equal(failed, outcome.Failed);
        Assert.Equal(status, outcome.Info);
    }

    private static IOcppChargerCommand CommandFor(string action) => action switch
    {
        OcppActionNames.RemoteStartTransaction => new RemoteStartTransactionCommand(
            NullLogger<RemoteStartTransactionCommand>.Instance),
        OcppActionNames.RemoteStopTransaction => new RemoteStopTransactionCommand(
            NullLogger<RemoteStopTransactionCommand>.Instance),
        OcppActionNames.Reset => new ResetCommand(NullLogger<ResetCommand>.Instance),
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };
}
