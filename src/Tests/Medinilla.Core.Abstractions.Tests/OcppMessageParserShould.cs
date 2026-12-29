using Medinilla.Core.Abstractions;

namespace Medinilla.Core.Abstractions.Tests;

public class OcppMessageParserShould
{
    [Fact]
    public void PreservePayloadWithSpecialCharacters()
    {
        const string payload = """{"text":"brace } and quote \" and café"}""";
        var parser = ParseFrame($"[2,\"msg-1\",\"Authorize\",{payload}]");

        var call = parser.ParseCall();

        Assert.Equal("msg-1", call.MessageId);
        Assert.Equal("Authorize", call.Action);
        Assert.Equal(payload, call.Payload);
    }

    [Fact]
    public void ParseCallWithArrayPayload()
    {
        var parser = ParseFrame("[2,\"msg-1\",\"Authorize\",[1,{\"a\":\"}\"}]]");

        var call = parser.ParseCall();

        Assert.Equal("[1,{\"a\":\"}\"}]", call.Payload);
    }

    [Fact]
    public void ParseCallErrorWithNullDetails()
    {
        var parser = ParseFrame("[4,\"msg-1\",\"GenericError\",\"description\",null]");

        var error = parser.ParseError();

        Assert.Equal("msg-1", error.MessageId);
        Assert.Equal("GenericError", error.ErrorCode);
        Assert.Equal("description", error.ErrorDescription);
        Assert.Equal("null", error.ErrorDetails);
    }

    private static OcppMessageParser ParseFrame(string frame)
    {
        var parser = new OcppMessageParser();
        parser.LoadRaw(frame);
        return parser;
    }
}
