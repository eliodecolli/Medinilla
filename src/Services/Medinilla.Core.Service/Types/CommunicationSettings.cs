using System.Text.Json;

namespace Medinilla.Core.Service.Types;

public sealed class CommunicationSettings
{
    public string IngressChannel { get; private set; }

    private CommunicationSettings(string ingressChannel)
    {
        IngressChannel = ingressChannel;
    }

    public static CommunicationSettings FromSettingsFile(string settingsFile)
    {
        using var fs = new FileStream(settingsFile, FileMode.Open, FileAccess.Read);
        var jsonDocument = JsonDocument.Parse(fs);

        var root = jsonDocument.RootElement;

        // Keep reading the legacy RequestQueue key so existing settings files keep working.
        var ingressChannel = root.GetProperty("RequestQueue").GetString()
            ?? throw new JsonException("RequestQueue is required in settings file");

        return new CommunicationSettings(ingressChannel);
    }
}
