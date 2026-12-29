using Medinilla.Core.Abstractions.Exceptions;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Ocpp16.Actions.Ocpp16;

namespace Medinilla.Core.Ocpp16.Tests;

public class DataTransferActionShould
{
    [Fact]
    public async Task ReplyUnknownVendorIdWithoutData()
    {
        var call = new OcppCallRequest(
            "message-1",
            OcppActionNames.DataTransfer,
            """{"vendorId":"acme","messageId":"m-1","data":"payload"}""");

        var result = await new DataTransferAction().Execute(call, "station-1");

        Assert.Null(result.Error);
        Assert.NotNull(result.Result);
        ResponseSchemaAssertions.AssertMatches("DataTransferResponse", result.Result.Payload);
        Assert.Equal("{\"status\":\"UnknownVendorId\"}", result.Result.Payload);
    }

    [Fact]
    public async Task ThrowTheDedicatedPayloadExceptionWhenVendorIdIsMissing()
    {
        var call = new OcppCallRequest(
            "message-1",
            OcppActionNames.DataTransfer,
            """{"messageId":"m-1","data":"payload"}""");

        await Assert.ThrowsAsync<InvalidOcppPayloadException>(
            () => new DataTransferAction().Execute(call, "station-1"));
    }
}
