namespace Medinilla.Core.DataAccess.Relational;

public static class TimestampPrecision
{
    public static DateTime TruncateToMicroseconds(DateTime timestamp)
    {
        var utc = timestamp.Kind == DateTimeKind.Utc ? timestamp : timestamp.ToUniversalTime();
        return new DateTime(
            utc.Ticks - utc.Ticks % TimeSpan.TicksPerMicrosecond,
            DateTimeKind.Utc);
    }
}
