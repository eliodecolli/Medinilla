using Medinilla.Core.Abstractions.Exceptions;
using Medinilla.Core.Abstractions.WAMP;

namespace Medinilla.Core.Abstractions.Tests;

public class OcppCallRequestShould
{
    [Theory]
    [InlineData("{]")]
    [InlineData("null")]
    [InlineData("{\"other\":1}")]
    public void WrapPayloadDeserializationFailuresInADedicatedException(string payload)
    {
        var request = new OcppCallRequest("msg-1", "Action", payload);

        Assert.Throws<InvalidOcppPayloadException>(() => request.As<RequiredPayload>());
    }

    public sealed class RequiredPayload
    {
        public required string Value { get; init; }
    }
}
