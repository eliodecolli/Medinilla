using System.Text.Json;

namespace Medinilla.Sequencing;

internal enum OcppJMessageKind
{
    Call = 2,
    CallResult = 3,
    CallError = 4,
}

internal readonly record struct OcppJFrameHeader(OcppJMessageKind Kind, string Id);

internal static class OcppJFrame
{
    public static bool TryReadHeader(byte[] frame, out OcppJFrameHeader header)
    {
        header = default;

        try
        {
            using var document = JsonDocument.Parse(frame);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 2)
            {
                return false;
            }

            var typeElement = root[0];
            if (typeElement.ValueKind != JsonValueKind.Number || !typeElement.TryGetInt32(out var type))
            {
                return false;
            }

            if (type is not ((int)OcppJMessageKind.Call
                or (int)OcppJMessageKind.CallResult
                or (int)OcppJMessageKind.CallError))
            {
                return false;
            }

            var idElement = root[1];
            if (idElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var id = idElement.GetString();
            if (id is null)
            {
                return false;
            }

            header = new OcppJFrameHeader((OcppJMessageKind)type, id);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static byte[] BuildCallError(string id, string description)
    {
        return JsonSerializer.SerializeToUtf8Bytes(new object?[]
        {
            4,
            id,
            "GenericError",
            description,
            new Dictionary<string, object?>(),
        });
    }
}
