using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts;

public sealed class RequestStopTransactionRequest
{
    public string TransactionId { get; set; }
}