using Medinilla.Core.Ocpp16.DataTypes.Contracts;

namespace Medinilla.Core.Ocpp16.Interfaces.Services;

public interface ITransactionService
{
    Task<AuthorizeResponse> Authorize(string clientIdentifier, AuthorizeRequest request);

    Task<StartTransactionResponse> StartTransaction(string clientIdentifier, StartTransactionRequest request);

    Task<MeterValuesResponse> MeterValues(string clientIdentifier, MeterValuesRequest request);

    Task<StopTransactionResponse> StopTransaction(string clientIdentifier, StopTransactionRequest request);
}
