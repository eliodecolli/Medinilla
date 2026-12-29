using System.Text.Json;

namespace Medinilla.Core.Ocpp201.Logic.Authorization;

public sealed class ExpirationCheckBlob
{
    public bool Flag { get; set; }
}

public sealed class EvseDetailsBlob
{
    public int EvseId { get; set; }

    public bool Allowed { get; set; }
}

public sealed class EvseCheckBlob
{
    public IEnumerable<EvseDetailsBlob> Evses { get; set; }
}

public sealed class LocationCheckBlob
{
    public IEnumerable<string> BlockedLocations { get; set; }
}

public sealed class DateRangeCheckBlob
{
    public DateTime Start { get; set; }

    public DateTime End { get; set; }
}

public sealed class CreditCheckBlob
{
    public bool Flag { get; set; }
}

public sealed class AuthDetailsBlob
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public ExpirationCheckBlob? ExpiryCheck { get; set; }

    public EvseCheckBlob? EvseCheck { get; set; }

    public LocationCheckBlob? LocationCheck { get; set; }

    public CreditCheckBlob? CreditCheck { get; set; }

    public DateRangeCheckBlob? DateRangeCheck { get; set; }

    public static AuthDetailsBlob? Read(JsonDocument? document) =>
        document is null ? null : JsonSerializer.Deserialize<AuthDetailsBlob>(document.RootElement, SerializerOptions);
}
