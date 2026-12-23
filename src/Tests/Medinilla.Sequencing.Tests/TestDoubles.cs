using System.Text;
using System.Text.Json;

namespace Medinilla.Sequencing.Tests;

internal sealed class FakeTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan by) => _utcNow = _utcNow.Add(by);
}

internal static class TestFrames
{
    public static byte[] Call(string id, string action = "Action")
        => Encoding.UTF8.GetBytes($"[2,\"{id}\",\"{action}\",{{}}]");

    public static byte[] Result(string id)
        => Encoding.UTF8.GetBytes($"[3,\"{id}\",{{}}]");

    public static byte[] Error(string id)
        => Encoding.UTF8.GetBytes($"[4,\"{id}\",\"InternalError\",\"oops\",{{}}]");

    public static string Text(byte[] frame) => Encoding.UTF8.GetString(frame);

    public static string ExpectedError(string id, string description)
        => Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes(new object?[]
        {
            4,
            id,
            "GenericError",
            description,
            new Dictionary<string, object?>(),
        }));

    public static int MessageType(byte[] frame)
    {
        using var document = JsonDocument.Parse(frame);
        return document.RootElement[0].GetInt32();
    }

    public static string MessageId(byte[] frame)
    {
        using var document = JsonDocument.Parse(frame);
        return document.RootElement[1].GetString()!;
    }
}
