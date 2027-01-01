using Medinilla.Core.DataAccess.Relational;

namespace Medinilla.Core.Ocpp16.Services;

internal static class Ocpp16ValueConversions
{
    public static DateTime ToUtcTimestamp(DateTime value) =>
        TimestampPrecision.TruncateToMicroseconds(ToUtc(value));

    public static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    public static bool TryMapEnum<T>(string? value, out T result) where T : struct, Enum
    {
        result = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var compact = value.Trim().Replace(".", string.Empty).Replace("-", string.Empty);
        var name = Enum.GetNames<T>()
            .FirstOrDefault(candidate => string.Equals(candidate, compact, StringComparison.OrdinalIgnoreCase));
        if (name is null)
        {
            return false;
        }

        result = Enum.Parse<T>(name);
        return true;
    }
}
