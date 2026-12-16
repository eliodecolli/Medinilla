using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts;

public sealed class RequestStopTransactionResponse
{
    public RequestStartStopStatusEnum Status { get; set; }

    public StatusInfo? StatusInfo { get; set; }
}