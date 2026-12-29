using Medinilla.Core.Abstractions.WAMP;
using System.Text;
using System.Text.Json;

namespace Medinilla.Core.Abstractions.Tests;

public class OcppMessageFramesShould
{
    [Fact]
    public void SerializeCallRequestWithEscapedHeaderAndPayload()
    {
        const string payload = """{"text":"} \" café"}""";
        var request = new OcppCallRequest("msg\"1\n", "Action \"x\"", payload);

        using var document = JsonDocument.Parse(request.Serialize());
        var root = document.RootElement;

        Assert.Equal(2, root[0].GetInt32());
        Assert.Equal("msg\"1\n", root[1].GetString());
        Assert.Equal("Action \"x\"", root[2].GetString());
        Assert.Equal(payload, root[3].GetRawText());
    }

    [Fact]
    public void SerializeCallRequestWithMissingPayloadAsEmptyObject()
    {
        var request = new OcppCallRequest("msg-1", "Heartbeat", null!);

        using var document = JsonDocument.Parse(request.Serialize());

        Assert.Equal("{}", document.RootElement[3].GetRawText());
    }

    [Fact]
    public void SerializeCallResultWithMissingPayloadAsEmptyObject()
    {
        var result = new OcppCallResult("msg-1", null);

        using var document = JsonDocument.Parse(Encoding.UTF8.GetString(result.ToByteArray()));
        var root = document.RootElement;

        Assert.Equal(3, root[0].GetInt32());
        Assert.Equal("msg-1", root[1].GetString());
        Assert.Equal("{}", root[2].GetRawText());
    }

    [Fact]
    public void SerializeCallErrorWithEscapedDescriptionAndDetails()
    {
        const string details = """{"reason":"} \" café"}""";
        var error = new OcppCallError("msg-1", "GenericError", "He said \"no\"\nline 2", details);

        using var document = JsonDocument.Parse(Encoding.UTF8.GetString(error.ToByteArray()));
        var root = document.RootElement;

        Assert.Equal(4, root[0].GetInt32());
        Assert.Equal("msg-1", root[1].GetString());
        Assert.Equal("GenericError", root[2].GetString());
        Assert.Equal("He said \"no\"\nline 2", root[3].GetString());
        Assert.Equal(details, root[4].GetRawText());
    }

    [Fact]
    public void SerializeCallErrorWithMissingDetailsAsEmptyObject()
    {
        var error = new OcppCallError("msg-1", "GenericError", "failed");

        using var document = JsonDocument.Parse(Encoding.UTF8.GetString(error.ToByteArray()));

        Assert.Equal("{}", document.RootElement[4].GetRawText());
    }
}
